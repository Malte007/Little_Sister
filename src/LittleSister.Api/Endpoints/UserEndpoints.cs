using System.Security.Claims;
using LittleSister.Api.Live;
using LittleSister.Api.Security;
using LittleSister.Core.Security;
using LittleSister.Infrastructure.Data;
using LittleSister.Infrastructure.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace LittleSister.Api.Endpoints;

/// <summary>Benutzer verwalten und Kameras freigeben. Das dürfen nur Admins.</summary>
internal static class UserEndpoints
{
    public static void MapUserEndpoints(this RouteGroupBuilder api)
    {
        var group = api.MapGroup("/users").RequireAuthorization(Policies.Admin).WithTags("Users");
        group.MapGet("", List);
        group.MapPost("", Create);
        group.MapPut("/{id:guid}/access", UpdateAccess);
        group.MapDelete("/{id:guid}", Delete);
    }

    /// <summary>Eine Kamera für einen Betrachter. CanViewRecordings sagt, ob er auch Aufnahmen sehen darf.</summary>
    internal sealed record CameraAccessDto(Guid CameraId, bool CanViewRecordings);

    /// <summary>Eingabe für eine Kamera-Freigabe. Ohne CanViewRecordings ist nur das Live-Bild erlaubt.</summary>
    internal sealed record CameraAccessInput(Guid CameraId, bool CanViewRecordings = false);

    /// <summary>CameraAccess ist bei Admins leer, weil sie alle Kameras und Aufnahmen sehen.</summary>
    internal sealed record UserDto(
        Guid Id, string UserName, string Role, bool LockedOut, DateTimeOffset CreatedAtUtc, IReadOnlyList<CameraAccessDto> CameraAccess);

    internal sealed record CreateUserRequest(
        string UserName, string Password, string Role, IReadOnlyList<CameraAccessInput>? CameraAccess = null);

    internal sealed record UpdateAccessRequest(IReadOnlyList<CameraAccessInput>? CameraAccess);

    private static async Task<IReadOnlyList<UserDto>> List(UserManager<AppUser> users, LittleSisterDbContext db, TimeProvider time)
    {
        var all = await users.Users.OrderBy(u => u.UserName).ToListAsync();
        var access = (await db.UserCameraAccess.AsNoTracking().ToListAsync())
            .GroupBy(a => a.UserId)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<CameraAccessDto>)[.. g.OrderBy(a => a.CameraId)
                .Select(a => new CameraAccessDto(a.CameraId, a.CanViewRecordings))]);
        var result = new List<UserDto>(all.Count);
        foreach (var u in all)
        {
            var role = (await users.GetRolesAsync(u)).FirstOrDefault() ?? "";
            IReadOnlyList<CameraAccessDto> cameraAccess = role == Roles.Admin ? [] : access.GetValueOrDefault(u.Id) ?? [];
            result.Add(new UserDto(u.Id, u.UserName!, role, u.LockoutEnd > time.GetUtcNow(), u.CreatedAtUtc, cameraAccess));
        }
        return result;
    }

    private static async Task<IResult> Create(
        CreateUserRequest request, UserManager<AppUser> users, LittleSisterDbContext db, TimeProvider time)
    {
        if (!Roles.TryNormalize(request.Role, out var role))
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["role"] = ["unknown"] });
        if (string.IsNullOrWhiteSpace(request.UserName))
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["userName"] = ["required"] });

        if (role == Roles.Admin && request.CameraAccess is { Count: > 0 })
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["cameraAccess"] = ["adminHasAllCameras"] });
        var (requested, accessError) = await ValidateAccessAsync(request.CameraAccess, db);
        if (accessError is not null)
            return accessError;

        var user = new AppUser { UserName = request.UserName.Trim(), CreatedAtUtc = time.GetUtcNow() };
        var created = await users.CreateAsync(user, request.Password ?? "");
        if (!created.Succeeded)
            return created.ToValidationProblem();

        var added = await users.AddToRoleAsync(user, role);
        if (!added.Succeeded)
        {
            await users.DeleteAsync(user);
            return added.ToValidationProblem();
        }

        IReadOnlyList<CameraAccessInput> access = role == Roles.Admin ? [] : requested ?? [];
        if (access.Count > 0)
        {
            db.UserCameraAccess.AddRange(access.Select(a => new UserCameraAccess
            {
                UserId = user.Id, CameraId = a.CameraId, CanViewRecordings = a.CanViewRecordings,
            }));
            await db.SaveChangesAsync();
        }
        return Results.Created($"/api/users/{user.Id}", new UserDto(user.Id, user.UserName!, role, false, user.CreatedAtUtc,
            [.. access.OrderBy(a => a.CameraId).Select(a => new CameraAccessDto(a.CameraId, a.CanViewRecordings))]));
    }

    /// <summary>Setzt die Rechte von einem Betrachter neu: Kameras und ob er je Kamera Aufnahmen sehen darf.</summary>
    private static async Task<IResult> UpdateAccess(
        Guid id, UpdateAccessRequest request, UserManager<AppUser> users, LittleSisterDbContext db,
        CameraAccessHubSync hubSync, TimeProvider time, CancellationToken ct)
    {
        var user = await users.FindByIdAsync(id.ToString());
        if (user is null)
            return Results.NotFound();

        var role = (await users.GetRolesAsync(user)).FirstOrDefault() ?? "";
        if (role == Roles.Admin)
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["userId"] = ["adminHasAllCameras"] });
        if (request.CameraAccess is null)
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["cameraAccess"] = ["required"] });

        var (requested, accessError) = await ValidateAccessAsync(request.CameraAccess, db);
        if (accessError is not null)
            return accessError;

        var newAccess = requested!.ToDictionary(a => a.CameraId, a => a.CanViewRecordings);
        var newIds = newAccess.Keys.ToHashSet();
        var existing = await db.UserCameraAccess.Where(a => a.UserId == id).ToListAsync(ct);
        var oldIds = existing.Select(a => a.CameraId).ToHashSet();
        var removed = oldIds.Except(newIds).ToList();
        var added = newIds.Except(oldIds).ToList();

        foreach (var row in existing)
        {
            if (newAccess.Remove(row.CameraId, out var canViewRecordings))
                row.CanViewRecordings = canViewRecordings;
            else
                db.UserCameraAccess.Remove(row);
        }
        db.UserCameraAccess.AddRange(newAccess.Select(a => new UserCameraAccess
        {
            UserId = id, CameraId = a.Key, CanViewRecordings = a.Value,
        }));
        await db.SaveChangesAsync(ct);

        // Offene Oberflächen bekommen sofort die neuen Rechte. Das gilt auch für geänderte Aufnahme-Rechte.
        await hubSync.ApplyAsync(id, removed, added);
        return Results.Ok(new UserDto(user.Id, user.UserName!, role, user.LockoutEnd > time.GetUtcNow(), user.CreatedAtUtc,
            [.. requested!.OrderBy(a => a.CameraId).Select(a => new CameraAccessDto(a.CameraId, a.CanViewRecordings))]));
    }

    private static async Task<(List<CameraAccessInput>? Access, IResult? Error)> ValidateAccessAsync(
        IReadOnlyList<CameraAccessInput>? input, LittleSisterDbContext db)
    {
        if (input is null)
            return (null, null);
        if (input.GroupBy(a => a.CameraId).Any(g => g.Count() > 1))
            return (null, Results.ValidationProblem(new Dictionary<string, string[]> { ["cameraAccess"] = ["duplicateCamera"] }));

        var access = input.ToList();
        if (access.Count > 0)
        {
            var cameraIds = access.Select(a => a.CameraId).ToList();
            var existing = await db.Cameras.Where(c => cameraIds.Contains(c.Id)).Select(c => c.Id).ToListAsync();
            if (existing.Count != access.Count)
                return (null, Results.ValidationProblem(new Dictionary<string, string[]> { ["cameraAccess"] = ["unknownCamera"] }));
        }
        return (access, null);
    }

    private static async Task<IResult> Delete(
        Guid id, ClaimsPrincipal principal, UserManager<AppUser> users, LittleSisterDbContext db,
        CameraAccessHubSync hubSync, CancellationToken ct)
    {
        // Das eigene Konto zu löschen würde im Extremfall den letzten Admin entfernen
        if (users.GetUserId(principal) == id.ToString())
            return Results.Problem(statusCode: StatusCodes.Status409Conflict, title: "cannotDeleteSelf");

        var user = await users.FindByIdAsync(id.ToString());
        if (user is null)
            return Results.NotFound();

        var wasAdmin = await users.IsInRoleAsync(user, Roles.Admin);
        var cameraIds = await db.UserCameraAccess.Where(a => a.UserId == id).Select(a => a.CameraId).ToListAsync(ct);
        var deleted = await users.DeleteAsync(user);
        if (!deleted.Succeeded)
            return deleted.ToValidationProblem();

        // Ein gelöschter Benutzer darf auch über eine offene SignalR-Verbindung nichts mehr bekommen.
        await hubSync.ApplyAsync(id, cameraIds, [], revokeAdmin: wasAdmin, forgetConnections: true);
        return Results.NoContent();
    }
}

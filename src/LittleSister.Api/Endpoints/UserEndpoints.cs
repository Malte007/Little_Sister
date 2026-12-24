using System.Security.Claims;
using LittleSister.Api.Security;
using LittleSister.Core.Security;
using LittleSister.Infrastructure.Data;
using LittleSister.Infrastructure.Identity;
using LittleSister.Infrastructure.Security;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace LittleSister.Api.Endpoints;

/// <summary>Benutzerverwaltung, nur für Admins.</summary>
internal static class UserEndpoints
{
    public static void MapUserEndpoints(this RouteGroupBuilder api)
    {
        var group = api.MapGroup("/users").RequireAuthorization(Policies.Admin).WithTags("Users");
        group.MapGet("", List);
        group.MapPost("", Create);
        group.MapPut("/{id:guid}/cameras", SetCameras);
        group.MapPut("/{id:guid}/mail", SetMail);
        group.MapDelete("/{id:guid}", Delete);
    }

    /// <summary>Rechte an einer Kamera; Aufnahmen gibt es nur zusammen mit dem Live-Bild.</summary>
    internal sealed record CameraLimit(Guid CameraId, bool Live, bool Recordings);

    /// <param name="Limits">Nur Kameras mit eingeschränkten Rechten; alle übrigen sind freigegeben.</param>
    /// <param name="MailAllowed">Darf der Benutzer Mails bekommen? Abschaltbar durch den Admin.</param>
    internal sealed record UserDto(
        Guid Id, string UserName, string Role, bool LockedOut, DateTimeOffset CreatedAtUtc, IReadOnlyList<CameraLimit> Limits,
        bool MailAllowed, string? Email);

    internal sealed record MailPermission(bool Allowed);

    /// <param name="Limits">Einschränkungen für Betrachter; ohne Angabe sind alle Kameras freigegeben.</param>
    /// <param name="MailAllowed">Benachrichtigungen für Betrachter erlaubt? Ohne Angabe ja; Admins haben immer alle Rechte.</param>
    internal sealed record CreateUserRequest(
        string UserName, string Password, string Role, IReadOnlyList<CameraLimit>? Limits = null, bool MailAllowed = true);

    private static async Task<IReadOnlyList<UserDto>> List(UserManager<AppUser> users, LittleSisterDbContext db, TimeProvider time)
    {
        var limits = (await db.UserCameraLimits.AsNoTracking().ToListAsync()).ToLookup(l => l.UserId, l => new CameraLimit(l.CameraId, l.Live, false));
        var all = await users.Users.OrderBy(u => u.UserName).ToListAsync();
        var result = new List<UserDto>(all.Count);
        foreach (var u in all)
        {
            var role = (await users.GetRolesAsync(u)).FirstOrDefault() ?? "";
            result.Add(new UserDto(u.Id, u.UserName!, role, u.LockoutEnd > time.GetUtcNow(), u.CreatedAtUtc, [.. limits[u.Id]], u.MailAllowed, u.Email));
        }
        return result;
    }

    private static async Task<IResult> Create(
        CreateUserRequest request, UserManager<AppUser> users, LittleSisterDbContext db, CameraAccess access, TimeProvider time)
    {
        if (!Roles.TryNormalize(request.Role, out var role))
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["role"] = ["unknown"] });
        if (string.IsNullOrWhiteSpace(request.UserName))
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["userName"] = ["required"] });

        // Konto und Einschränkungen zusammen, damit ein neuer Benutzer nie kurz zu viel sieht
        await using var transaction = await db.Database.BeginTransactionAsync();
        var user = new AppUser { UserName = request.UserName.Trim(), CreatedAtUtc = time.GetUtcNow(), MailAllowed = request.MailAllowed || role == Roles.Admin };
        var created = await users.CreateAsync(user, request.Password ?? "");
        if (!created.Succeeded)
            return created.ToValidationProblem();

        await users.AddToRoleAsync(user, role);
        var limits = role == Roles.Admin ? [] : await SaveLimitsAsync(db, user.Id, request.Limits ?? []);
        await transaction.CommitAsync();
        await access.ReloadAsync();
        return Results.Created($"/api/users/{user.Id}", new UserDto(user.Id, user.UserName, role, false, user.CreatedAtUtc, limits, user.MailAllowed, user.Email));
    }

    /// <summary>Kamerafreigaben eines Betrachters ersetzen; nicht genannte Kameras sind freigegeben.</summary>
    private static async Task<IResult> SetCameras(
        Guid id, IReadOnlyList<CameraLimit> limits, UserManager<AppUser> users, LittleSisterDbContext db, CameraAccess access)
    {
        var user = await users.FindByIdAsync(id.ToString());
        if (user is null)
            return Results.NotFound();
        if (await users.IsInRoleAsync(user, Roles.Admin))
            return Results.Problem(statusCode: StatusCodes.Status409Conflict, title: "adminSeesAll");

        await using var transaction = await db.Database.BeginTransactionAsync();
        await db.UserCameraLimits.Where(l => l.UserId == id).ExecuteDeleteAsync();
        var saved = await SaveLimitsAsync(db, id, limits);
        await transaction.CommitAsync();
        await access.ReloadAsync();
        return Results.Ok(saved);
    }

    /// <summary>Benachrichtigungen für einen Benutzer erlauben oder abschalten.</summary>
    private static async Task<IResult> SetMail(Guid id, MailPermission request, LittleSisterDbContext db)
    {
        var user = await db.Users.FindAsync(id);
        if (user is null)
            return Results.NotFound();
        user.MailAllowed = request.Allowed;
        await db.SaveChangesAsync();
        return Results.NoContent();
    }

    /// <summary>Speichert nur echte Einschränkungen vorhandener Kameras.</summary>
    private static async Task<IReadOnlyList<CameraLimit>> SaveLimitsAsync(LittleSisterDbContext db, Guid userId, IReadOnlyList<CameraLimit> limits)
    {
        var cameras = (await db.Cameras.Select(c => c.Id).ToListAsync()).ToHashSet();
        var rows = limits.Where(l => !(l.Live && l.Recordings) && cameras.Contains(l.CameraId)).DistinctBy(l => l.CameraId)
            .Select(l => new UserCameraLimit { UserId = userId, CameraId = l.CameraId, Live = l.Live }).ToList();
        db.UserCameraLimits.AddRange(rows);
        await db.SaveChangesAsync();
        return [.. rows.Select(l => new CameraLimit(l.CameraId, l.Live, false))];
    }

    private static async Task<IResult> Delete(Guid id, ClaimsPrincipal principal, UserManager<AppUser> users)
    {
        // Das eigene Konto zu löschen würde im Extremfall den letzten Admin entfernen
        if (users.GetUserId(principal) == id.ToString())
            return Results.Problem(statusCode: StatusCodes.Status409Conflict, title: "cannotDeleteSelf");

        var user = await users.FindByIdAsync(id.ToString());
        if (user is null)
            return Results.NotFound();

        await users.DeleteAsync(user);
        return Results.NoContent();
    }
}

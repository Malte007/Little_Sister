using System.Security.Claims;
using LittleSister.Api.Security;
using LittleSister.Core.Cameras;
using LittleSister.Core.Settings;
using LittleSister.Infrastructure.Data;
using LittleSister.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;

namespace LittleSister.Api.Endpoints;

/// <summary>Anordnung der Startansicht: Gruppen, Reihenfolge, Kachelgröße, Ausblenden. Gilt für alle, nur Admins ändern.</summary>
internal static class LayoutEndpoints
{
    public static void MapLayoutEndpoints(this RouteGroupBuilder api)
    {
        var group = api.MapGroup("/layout").WithTags("Layout");
        group.MapGet("", Get).RequireAuthorization(Policies.Viewer);
        group.MapPut("", Save).RequireAuthorization(Policies.Admin);
    }

    internal sealed record GroupDto(Guid Id, string Name);

    /// <param name="Columns">0 = automatisch, sonst 2, 3 oder 4.</param>
    /// <param name="Groups">In Anzeigereihenfolge; die Kameras verweisen per <c>groupId</c> darauf.</param>
    internal sealed record LayoutDto(int Columns, IReadOnlyList<GroupDto> Groups);

    /// <param name="Id">Vorhandene Gruppe; null = neu anlegen.</param>
    internal sealed record GroupInput(Guid? Id, string Name);

    /// <param name="Group">Position in <see cref="LayoutInput.Groups"/>; null = ohne Gruppe.</param>
    /// <param name="Size">"Normal" oder "Large".</param>
    internal sealed record TileInput(Guid CameraId, int? Group, string? Size, bool Hidden);

    /// <summary>Komplette Anordnung. Nicht genannte Gruppen werden gelöscht; nicht genannte Kameras rücken ans Ende.</summary>
    /// <param name="Tiles">Kameras in Anzeigereihenfolge.</param>
    internal sealed record LayoutInput(int Columns, IReadOnlyList<GroupInput> Groups, IReadOnlyList<TileInput> Tiles);

    private static async Task<LayoutDto> Get(ClaimsPrincipal user, CameraAccess access, LittleSisterDbContext db)
    {
        // Gruppen, von denen der Benutzer keine Kamera sehen darf, auch nicht dem Namen nach zeigen
        var rights = await access.ForAsync(user);
        var hidden = (await db.Cameras.Where(c => c.GroupId != null).Select(c => new { c.Id, c.GroupId }).ToListAsync())
            .GroupBy(c => c.GroupId).Where(g => !g.Any(c => rights.CanSee(c.Id))).Select(g => g.Key).ToHashSet();
        var settings = await db.SystemSettings.AsNoTracking().FirstOrDefaultAsync(s => s.Id == SystemSettings.SingletonId);
        var groups = await db.CameraGroups.AsNoTracking().OrderBy(g => g.SortOrder).ThenBy(g => g.Name).ToListAsync();
        return new LayoutDto(settings?.HomeColumns ?? HomeColumns.Auto, [.. groups.Where(g => !hidden.Contains(g.Id)).Select(g => new GroupDto(g.Id, g.Name))]);
    }

    private static async Task<IResult> Save(LayoutInput input, ClaimsPrincipal user, CameraAccess access, LittleSisterDbContext db)
    {
        var errors = Validate(input);
        if (errors.Count > 0)
            return Results.ValidationProblem(errors);

        await using var transaction = await db.Database.BeginTransactionAsync();

        // Gruppen abgleichen: vorhandene umbenennen/sortieren, neue anlegen, fehlende löschen
        var existing = await db.CameraGroups.ToDictionaryAsync(g => g.Id);
        var groups = new List<CameraGroup>();
        for (var i = 0; i < input.Groups.Count; i++)
        {
            var g = input.Groups[i];
            if (g.Id is not { } id || !existing.Remove(id, out var group))
            {
                group = new CameraGroup();
                db.CameraGroups.Add(group);
            }
            group.Name = g.Name.Trim();
            group.SortOrder = i;
            groups.Add(group);
        }

        var cameras = await db.Cameras.ToListAsync();
        var byId = cameras.ToDictionary(c => c.Id);
        var order = 0;
        var placed = new HashSet<Guid>();
        foreach (var tile in input.Tiles)
        {
            if (!byId.TryGetValue(tile.CameraId, out var camera) || !placed.Add(camera.Id))
                continue; // Inzwischen gelöscht oder doppelt genannt
            camera.GroupId = tile.Group is { } index ? groups[index].Id : null;
            camera.SortOrder = order++;
            camera.TileSize = ParseSize(tile.Size) ?? TileSize.Normal;
            camera.HiddenOnHome = tile.Hidden;
        }
        // Während des Anordnens neu hinzugekommene Kameras ans Ende, Gruppe unverändert lassen
        foreach (var camera in cameras.Where(c => !placed.Contains(c.Id)).OrderBy(c => c.SortOrder).ThenBy(c => c.Name))
        {
            camera.SortOrder = order++;
            if (camera.GroupId is { } gid && existing.ContainsKey(gid))
                camera.GroupId = null;
        }

        db.CameraGroups.RemoveRange(existing.Values);
        var settings = await db.SystemSettings.FindAsync(SystemSettings.SingletonId);
        if (settings is not null)
            settings.HomeColumns = input.Columns;

        await db.SaveChangesAsync();
        await transaction.CommitAsync();
        return Results.Ok(await Get(user, access, db));
    }

    internal static Dictionary<string, string[]> Validate(LayoutInput input)
    {
        var errors = new Dictionary<string, string[]>();
        if (!HomeColumns.All.Contains(input.Columns))
            errors["columns"] = ["invalidColumns"];
        if (input.Groups is null || input.Tiles is null)
        {
            errors["groups"] = ["required"];
            return errors;
        }
        if (input.Groups.Count > CameraGroup.MaxGroups)
            errors["groups"] = ["tooManyGroups"];
        for (var i = 0; i < input.Groups.Count; i++)
        {
            var name = input.Groups[i].Name?.Trim() ?? "";
            if (name.Length == 0)
                errors[$"groups[{i}].name"] = ["required"];
            else if (name.Length > CameraGroup.MaxNameLength)
                errors[$"groups[{i}].name"] = [LimitError.MaxLength(CameraGroup.MaxNameLength)];
        }
        for (var i = 0; i < input.Tiles.Count; i++)
        {
            var tile = input.Tiles[i];
            if (tile.Group is { } g && (g < 0 || g >= input.Groups.Count))
                errors[$"tiles[{i}].group"] = ["unknownGroup"];
            if (tile.Size is not null && ParseSize(tile.Size) is null)
                errors[$"tiles[{i}].size"] = ["invalidSize"];
        }
        return errors;
    }

    private static TileSize? ParseSize(string? value) =>
        Enum.GetValues<TileSize>().Cast<TileSize?>().FirstOrDefault(s => s.ToString()!.Equals(value, StringComparison.OrdinalIgnoreCase));
}

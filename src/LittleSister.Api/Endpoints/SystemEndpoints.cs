using System.Reflection;
using LittleSister.Api.Security;
using LittleSister.Core.Settings;
using LittleSister.Infrastructure.Data;
using LittleSister.Infrastructure.Faults;
using Microsoft.EntityFrameworkCore;

namespace LittleSister.Api.Endpoints;

/// <summary>Allgemeine Informationen zur Installation.</summary>
internal static class SystemEndpoints
{
    public static void MapSystemEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/system/info", Info).RequireAuthorization(Policies.Viewer).WithTags("System");
        api.MapPut("/system/settings", UpdateSettings).RequireAuthorization(Policies.Admin).WithTags("System");
        // Störungen sehen nur Admins
        api.MapGet("/system/faults", Faults).RequireAuthorization(Policies.Admin).WithTags("System");
    }

    internal sealed record FaultDto(string Kind, Guid? CameraId, string? Camera, DateTimeOffset SinceUtc);

    private static IEnumerable<FaultDto> Faults(FaultMonitor monitor) =>
        monitor.Current.Select(f => new FaultDto(f.Kind.ToString(), f.CameraId, f.Camera, f.SinceUtc));

    internal sealed record SystemInfo(string Version, string Language, string TimeZoneId);

    /// <summary>Allgemeine Einstellungen, die nach der Einrichtung änderbar sind.</summary>
    /// <param name="TimeZoneId">IANA-Zeitzone, z. B. "Europe/Berlin"; bestimmt Tagesgrenzen und Uhrzeiten der Wiedergabe.</param>
    internal sealed record SettingsUpdate(string TimeZoneId);

    private static async Task<IResult> UpdateSettings(SettingsUpdate update, LittleSisterDbContext db)
    {
        // Gespeichert wird immer in UTC; die Zeitzone ändert nur die Anzeige, alte Aufnahmen bleiben gültig
        if (!TimeZoneInfo.TryFindSystemTimeZoneById(update.TimeZoneId?.Trim() ?? "", out var zone))
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["timeZoneId"] = ["unknown"] });

        var settings = await db.SystemSettings.FindAsync(SystemSettings.SingletonId);
        if (settings is null)
            return Results.Problem(statusCode: StatusCodes.Status409Conflict, title: "setupRequired");
        settings.TimeZoneId = zone.Id;
        await db.SaveChangesAsync();
        return Results.Ok(await Info(db));
    }

    private static async Task<SystemInfo> Info(LittleSisterDbContext db)
    {
        var settings = await db.SystemSettings.FindAsync(SystemSettings.SingletonId) ?? new SystemSettings();
        var version = typeof(SystemEndpoints).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unbekannt";
        return new SystemInfo(version, settings.Language, settings.TimeZoneId);
    }
}

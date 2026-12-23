using System.Text;
using LittleSister.Api.Security;
using LittleSister.Core.Settings;
using LittleSister.Infrastructure.Data;
using LittleSister.Infrastructure.Logging;

namespace LittleSister.Api.Endpoints;

/// <summary>Server-Protokoll und Debug-Schalter, nur für Admins.</summary>
internal static class LogEndpoints
{
    public static void MapLogEndpoints(this RouteGroupBuilder api)
    {
        var group = api.MapGroup("/system/log").RequireAuthorization(Policies.Admin).WithTags("System");
        group.MapGet("", Get);
        group.MapGet("/download", Download);
        group.MapPut("/debug", SetDebug);
    }

    internal sealed record LogEntryDto(long Id, DateTimeOffset Time, string Level, string Category, string Message);

    /// <param name="Debug">Ausführliches Protokoll eingeschaltet.</param>
    /// <param name="Capacity">So viele Einträge hält der Server höchstens (die ältesten fallen heraus).</param>
    internal sealed record LogDto(bool Debug, int Capacity, IReadOnlyList<LogEntryDto> Entries);

    internal sealed record DebugUpdate(bool Enabled);

    /// <summary>Einträge nach <paramref name="after"/> (0 = alle gespeicherten), älteste zuerst.</summary>
    private static LogDto Get(ServerLog log, LogLevelSwitch levelSwitch, long after = 0) =>
        new(levelSwitch.Debug ?? false, log.Capacity,
            [.. log.Since(after).Select(e => new LogEntryDto(e.Id, e.Time, e.Level.ToString(), e.Category, e.Message))]);

    /// <summary>Alle gespeicherten Einträge als Textdatei, Zeiten in der Zeitzone der Installation.</summary>
    private static async Task<IResult> Download(ServerLog log, LittleSisterDbContext db)
    {
        var settings = await db.SystemSettings.FindAsync(SystemSettings.SingletonId);
        var zone = TimeZoneInfo.TryFindSystemTimeZoneById(settings?.TimeZoneId ?? "UTC", out var z) ? z : TimeZoneInfo.Utc;

        var text = new StringBuilder();
        foreach (var e in log.Since())
        {
            var time = TimeZoneInfo.ConvertTime(e.Time, zone);
            text.Append($"{time:yyyy-MM-dd HH:mm:ss.fff zzz} [{e.Level}] {e.Category}: ").AppendLine(e.Message);
        }
        var name = $"little-sister-{TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, zone):yyyyMMdd-HHmmss}.log";
        return Results.File(Encoding.UTF8.GetBytes(text.ToString()), "text/plain; charset=utf-8", name);
    }

    /// <summary>Speichert den Debug-Schalter und wendet ihn sofort an.</summary>
    private static async Task<IResult> SetDebug(DebugUpdate update, LittleSisterDbContext db, LogLevelSwitch levelSwitch,
        ILogger<LogLevelSwitch> logger)
    {
        var settings = await db.SystemSettings.FindAsync(SystemSettings.SingletonId);
        if (settings is null)
            return Results.Problem(statusCode: StatusCodes.Status409Conflict, title: "setupRequired");
        settings.DebugLogging = update.Enabled;
        await db.SaveChangesAsync();
        levelSwitch.Set(update.Enabled);
        logger.LogInformation("Ausführliches Protokoll (Debug) {State}", update.Enabled ? "eingeschaltet" : "ausgeschaltet");
        return Results.NoContent();
    }
}

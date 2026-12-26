using System.Security.Claims;
using LittleSister.Api.Security;
using LittleSister.Core.Security;
using LittleSister.Core.Settings;
using LittleSister.Infrastructure.Data;
using LittleSister.Infrastructure.Identity;
using LittleSister.Infrastructure.Mail;
using LittleSister.Infrastructure.Security;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace LittleSister.Api.Endpoints;

/// <summary>Benachrichtigung per E-Mail: eigene Wünsche jedes Benutzers und der Mailserver des Admins.</summary>
internal static class MailEndpoints
{
    public static void MapMailEndpoints(this RouteGroupBuilder api)
    {
        var mine = api.MapGroup("/notifications").RequireAuthorization(Policies.Viewer).WithTags("Mail");
        mine.MapGet("", GetMine);
        mine.MapPut("", SaveMine);
        mine.MapPost("/test", TestMine).RequireRateLimiting(Policies.TestMailRateLimit);

        var server = api.MapGroup("/mail").RequireAuthorization(Policies.Admin).WithTags("Mail");
        server.MapGet("", GetServer);
        server.MapPut("", SaveServer);
        server.MapPost("/test", TestServer).RequireRateLimiting(Policies.TestMailRateLimit);
    }

    /// <param name="Blocked">Warum gerade keine Mails möglich sind: "mailOff" (Versand aus), "mailNotAllowed" (Admin) oder null.</param>
    /// <param name="MutedCameras">Kameras, von denen der Benutzer keine Mails möchte.</param>
    /// <param name="QuietTimes">Zeiten, in denen er keine Mails möchte.</param>
    /// <param name="Language">Sprache der Mails; ohne eigene Wahl die aus der Einrichtung.</param>
    internal sealed record MyMails(
        string? Blocked, bool Enabled, string? Email, IReadOnlyList<Guid> MutedCameras, IReadOnlyList<QuietTime> QuietTimes, string Language);

    /// <param name="Language">Ohne Angabe bleibt die Sprache, wie sie ist.</param>
    internal sealed record MyMailsUpdate(
        bool Enabled, string? Email, IReadOnlyList<Guid>? MutedCameras, IReadOnlyList<QuietTime>? QuietTimes, string? Language = null);

    /// <param name="HasPassword">Passwort ist gespeichert; es selbst wird nie ausgeliefert.</param>
    internal sealed record MailServerDto(
        bool Enabled, string? Host, int Port, string Security, string? Username, bool HasPassword, string? From,
        int LockMinutes, int PhotoDelaySeconds, bool DrawBoxes, bool Bcc, bool SystemFaults, int OfflineMinutes);

    /// <param name="Password">Leer = gespeichertes Passwort behalten.</param>
    internal sealed record MailServerUpdate(
        bool Enabled, string? Host, int Port, string? Security, string? Username, string? Password, string? From,
        int LockMinutes, int PhotoDelaySeconds, bool DrawBoxes, bool Bcc, bool SystemFaults = true, int OfflineMinutes = 5);

    internal sealed record TestResult(string Email);

    private static async Task<SystemSettings> SettingsAsync(LittleSisterDbContext db) =>
        await db.SystemSettings.FindAsync(SystemSettings.SingletonId) ?? new SystemSettings();

    private static string? BlockedReason(SystemSettings settings, AppUser user, MailSender sender) =>
        !settings.MailEnabled || sender.ServerFrom(settings) is null ? "mailOff" : user.MailAllowed ? null : "mailNotAllowed";

    private static async Task<IResult> GetMine(ClaimsPrincipal principal, UserManager<AppUser> users, LittleSisterDbContext db, MailSender sender)
    {
        if (await users.GetUserAsync(principal) is not { } user)
            return Results.Unauthorized();
        var settings = await SettingsAsync(db);
        return Results.Ok(new MyMails(BlockedReason(settings, user, sender), user.MailEnabled, user.Email,
            await db.UserMutedCameras.Where(m => m.UserId == user.Id).Select(m => m.CameraId).ToListAsync(),
            QuietTime.Parse(user.MailQuietTimes), user.MailLanguage ?? settings.Language));
    }

    private static async Task<IResult> SaveMine(
        MyMailsUpdate update, ClaimsPrincipal principal, UserManager<AppUser> users, LittleSisterDbContext db, CameraAccess access, MailSender sender)
    {
        if (await users.GetUserAsync(principal) is not { } user)
            return Results.Unauthorized();
        if (BlockedReason(await SettingsAsync(db), user, sender) is { } blocked)
            return Results.Problem(statusCode: StatusCodes.Status409Conflict, title: blocked);
        var email = string.IsNullOrWhiteSpace(update.Email) ? null : update.Email.Trim();
        if (email is not null && !MailSender.IsAddress(email))
            return Invalid("email", "invalidEmail");
        var quiet = update.QuietTimes ?? [];
        if (quiet.Count > QuietTime.MaxCount || quiet.Any(q => q is not { IsValid: true }))
            return Invalid("quietTimes", "invalidQuietTimes");
        if (update.Language is not null && !SupportedLanguages.IsSupported(update.Language))
            return Invalid("language", "unsupported");

        // Direkt statt über den UserManager: Die Adresse dient nur für Mails, nicht zur Anmeldung, und soll niemanden abmelden
        user.Email = email;
        user.MailEnabled = update.Enabled;
        user.MailQuietTimes = QuietTime.Serialize(quiet);
        user.MailLanguage = update.Language?.ToLowerInvariant() ?? user.MailLanguage;
        // Nur sichtbare Kameras ändern; Abwahlen gerade gesperrter Kameras bleiben für später erhalten
        var rights = await access.ForAsync(principal);
        var visible = (await db.Cameras.Select(c => c.Id).ToListAsync()).Where(rights.CanSee).ToHashSet();
        var muted = (update.MutedCameras ?? []).Where(visible.Contains).ToHashSet();
        var stored = await db.UserMutedCameras.Where(m => m.UserId == user.Id).ToListAsync();
        db.UserMutedCameras.RemoveRange(stored.Where(m => visible.Contains(m.CameraId) && !muted.Contains(m.CameraId)));
        db.UserMutedCameras.AddRange(muted.Except(stored.Select(m => m.CameraId)).Select(c => new UserMutedCamera { UserId = user.Id, CameraId = c }));
        await db.SaveChangesAsync();
        return Results.NoContent();
    }

    /// <summary>Testmail an die gespeicherte eigene Adresse.</summary>
    private static async Task<IResult> TestMine(
        ClaimsPrincipal principal, UserManager<AppUser> users, LittleSisterDbContext db, MailSender sender, ILogger<MailSender> logger, CancellationToken ct)
    {
        if (await users.GetUserAsync(principal) is not { } user)
            return Results.Unauthorized();
        var settings = await SettingsAsync(db);
        return BlockedReason(settings, user, sender) is { } blocked
            ? Results.Problem(statusCode: StatusCodes.Status409Conflict, title: blocked)
            : await SendTestAsync(user, user.MailLanguage ?? settings.Language, sender.ServerFrom(settings)!, sender, logger, ct);
    }

    private static async Task<MailServerDto> GetServer(LittleSisterDbContext db)
    {
        var s = await SettingsAsync(db);
        return new MailServerDto(s.MailEnabled, s.SmtpHost, s.SmtpPort, s.SmtpSecurity, s.SmtpUsername, s.SmtpProtectedPassword is not null,
            s.MailFrom, s.MailLockMinutes, s.MailPhotoDelaySeconds, s.MailDrawBoxes, s.MailBcc, s.MailSystemFaults, s.MailOfflineMinutes);
    }

    private static async Task<IResult> SaveServer(MailServerUpdate update, LittleSisterDbContext db, SmtpPasswordProtector passwords)
    {
        var settings = await db.SystemSettings.FindAsync(SystemSettings.SingletonId);
        if (settings is null)
            return Results.Problem(statusCode: StatusCodes.Status409Conflict, title: "setupRequired");
        // Solange der Versand aus ist, dürfen die Zugangsdaten noch unvollständig sein
        if (Apply(update, settings, passwords, complete: update.Enabled) is { } invalid)
            return invalid;
        await db.SaveChangesAsync();
        return Results.Ok(await GetServer(db));
    }

    /// <summary>Testmail mit den Angaben aus dem Formular, auch wenn sie noch nicht gespeichert sind; geht an die Adresse des Admins.</summary>
    private static async Task<IResult> TestServer(
        MailServerUpdate update, ClaimsPrincipal principal, UserManager<AppUser> users, LittleSisterDbContext db, SmtpPasswordProtector passwords,
        MailSender sender, ILogger<MailSender> logger, CancellationToken ct)
    {
        if (await users.GetUserAsync(principal) is not { } user)
            return Results.Unauthorized();
        // Kopie außerhalb der Datenbank: hier wird nichts gespeichert
        var settings = await db.SystemSettings.AsNoTracking().FirstOrDefaultAsync(s => s.Id == SystemSettings.SingletonId) ?? new SystemSettings();
        return Apply(update, settings, passwords, complete: true)
            ?? await SendTestAsync(user, user.MailLanguage ?? settings.Language, sender.ServerFrom(settings)!, sender, logger, ct);
    }

    /// <summary>Prüft die Angaben und überträgt sie; liefert bei Fehlern die Antwort.</summary>
    private static IResult? Apply(MailServerUpdate update, SystemSettings s, SmtpPasswordProtector passwords, bool complete)
    {
        var host = Clean(update.Host);
        var from = Clean(update.From);
        var username = Clean(update.Username);
        var security = SmtpSecurity.All.FirstOrDefault(x => string.Equals(x, update.Security, StringComparison.OrdinalIgnoreCase));
        if (complete && host is null)
            return Invalid("host", "required");
        if (host is not null && Uri.CheckHostName(host) == UriHostNameType.Unknown)
            return Invalid("host", "invalidHost");
        if (complete && from is null)
            return Invalid("from", "required");
        if (from is not null && !MailSender.IsAddress(from))
            return Invalid("from", "invalidEmail");
        if (update.Port is < 1 or > 65535)
            return Invalid("port", LimitError.Range(1, 65535));
        if (update.LockMinutes is < 0 or > 1440)
            return Invalid("lockMinutes", LimitError.Range(0, 1440));
        if (update.PhotoDelaySeconds is < 0 or > SystemSettings.MaxMailPhotoDelaySeconds)
            return Invalid("photoDelaySeconds", LimitError.Range(0, SystemSettings.MaxMailPhotoDelaySeconds));
        if (update.OfflineMinutes is < 1 or > 1440)
            return Invalid("offlineMinutes", LimitError.Range(1, 1440));
        if (security is null)
            return Invalid("security", "unknown");
        if (username?.Length > 200)
            return Invalid("username", LimitError.MaxLength(200));

        (s.MailEnabled, s.SmtpHost, s.SmtpPort, s.SmtpSecurity) = (update.Enabled, host, update.Port, security);
        (s.MailFrom, s.MailLockMinutes, s.MailPhotoDelaySeconds) = (from, update.LockMinutes, update.PhotoDelaySeconds);
        (s.MailDrawBoxes, s.MailBcc) = (update.DrawBoxes, update.Bcc);
        (s.MailSystemFaults, s.MailOfflineMinutes) = (update.SystemFaults, update.OfflineMinutes);
        // Ohne Benutzername meldet sich niemand an, dann braucht es auch kein Passwort mehr
        if (username is null)
            s.SmtpProtectedPassword = null;
        else if (!string.IsNullOrEmpty(update.Password))
            s.SmtpProtectedPassword = passwords.Protect(update.Password);
        s.SmtpUsername = username;
        return null;
    }

    private static async Task<IResult> SendTestAsync(AppUser user, string language, MailServer server, MailSender sender, ILogger logger, CancellationToken ct)
    {
        if (user.Email is not { } email)
            return Results.Problem(statusCode: StatusCodes.Status409Conflict, title: "mailNoAddress");
        try
        {
            await sender.SendAsync(server, MailText.Test(language), null, "", [email], bcc: false, ct);
            return Results.Ok(new TestResult(email));
        }
        catch (MailException ex)
        {
            logger.LogWarning("Testmail über {Server} nicht verschickt ({Code}): {Error}", server.ToString(), ex.Code, ex.Message);
            return Results.Problem(statusCode: StatusCodes.Status502BadGateway, title: ex.Code);
        }
    }

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static IResult Invalid(string field, string code) =>
        Results.ValidationProblem(new Dictionary<string, string[]> { [field] = [code] });
}

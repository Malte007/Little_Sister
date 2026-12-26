using System.Collections.Concurrent;
using System.Threading.Channels;
using LittleSister.Core.Cameras;
using LittleSister.Core.Security;
using LittleSister.Core.Settings;
using LittleSister.Infrastructure.Ai;
using LittleSister.Infrastructure.Data;
using LittleSister.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace LittleSister.Infrastructure.Mail;

/// <summary>
/// Benachrichtigt die Benutzer per E-Mail, wenn eine Aufnahme beginnt. Alles läuft im Hintergrund:
/// Erkennung und Aufnahme legen nur einen Eintrag ab und warten nie auf Foto oder Mailserver.
/// </summary>
public sealed class MailNotifier(
    IServiceScopeFactory scopes, CameraAccess access, AiMatches matches, MailPhoto photos, MailSender sender,
    TimeProvider time, ILogger<MailNotifier> logger) : BackgroundService
{
    /// <summary>Wartezeiten vor einem neuen Versuch, wenn der Mailserver gerade nicht erreichbar ist.</summary>
    private static readonly TimeSpan[] Retries = [TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(60)];

    private sealed record Start(Camera Camera, DateTimeOffset At, AiMatch? Match);
    private sealed record Recipient(string Email, string Language);
    private sealed record Outgoing(string About, MailServer Server, MailText Text, byte[]? Photo, string PhotoName, List<string> Recipients, bool Bcc);

    // Begrenzt: Hängt der Mailserver, fallen die ältesten Mails weg statt den Speicher zu füllen
    private readonly Channel<Start> starts = Channel.CreateBounded<Start>(new BoundedChannelOptions(20) { FullMode = BoundedChannelFullMode.DropOldest });
    private readonly Channel<Outgoing> outbox = Channel.CreateBounded<Outgoing>(new BoundedChannelOptions(50) { FullMode = BoundedChannelFullMode.DropOldest });
    private readonly ConcurrentDictionary<Guid, DateTimeOffset> lastMail = new();

    /// <summary>Eine Aufnahme hat begonnen; kehrt sofort zurück.</summary>
    public void RecordingStarted(Camera camera, DateTimeOffset now) => starts.Writer.TryWrite(new Start(camera, now, matches.Take(camera.Id, now)));

    /// <summary>
    /// Meldung zum System an alle Admins, die Mails erhalten; gilt auch in Ruhezeiten.
    /// <paramref name="text"/> bekommt die Sprache der Empfänger und die Umrechnung in die Zeitzone der Installation.
    /// </summary>
    /// <returns>false, wenn der Versand aus ist oder kein Admin eine Adresse hat.</returns>
    public async Task<bool> SystemAsync(Func<string, Func<DateTimeOffset, DateTimeOffset>, MailText> text, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<LittleSisterDbContext>();
        var settings = await db.SystemSettings.AsNoTracking().FirstOrDefaultAsync(s => s.Id == SystemSettings.SingletonId, ct);
        if (settings is not { MailEnabled: true } || sender.ServerFrom(settings) is not { } server)
            return false;
        var admins = await db.Users.AsNoTracking()
            .Where(u => u.MailAllowed && u.MailEnabled && u.Email != null
                && db.UserRoles.Any(ur => ur.UserId == u.Id && db.Roles.Any(r => r.Id == ur.RoleId && r.Name == Roles.Admin)))
            .Select(u => new Recipient(u.Email!, u.MailLanguage ?? settings.Language)).ToListAsync(ct);
        foreach (var (language, emails) in ByLanguage(admins))
        {
            var mail = text(language, at => LocalTime(at, settings));
            outbox.Writer.TryWrite(new Outgoing(mail.Subject, server, mail, null, "", emails, settings.MailBcc));
        }
        return admins.Count > 0;
    }

    /// <summary>Jede Adresse nur einmal, zusammengefasst nach Sprache: So bleibt es bei einer Mail je Sprache.</summary>
    private static IEnumerable<(string Language, List<string> Emails)> ByLanguage(IEnumerable<Recipient> recipients) =>
        recipients.DistinctBy(r => r.Email, StringComparer.OrdinalIgnoreCase).GroupBy(r => r.Language).Select(g => (g.Key, g.Select(r => r.Email).ToList()));

    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        Task.WhenAll(PrepareLoopAsync(stoppingToken), SendLoopAsync(stoppingToken));

    private async Task PrepareLoopAsync(CancellationToken ct)
    {
        try
        {
            await foreach (var start in starts.Reader.ReadAllAsync(ct))
            {
                try
                {
                    if (await RecipientsAsync(start, ct) is { } job)
                        // Fotos gleichzeitig holen, damit eine langsame Kamera die anderen nicht aufhält; die Sperrzeit begrenzt die Anzahl
                        _ = QueueAsync(start, job.Settings, job.Server, job.Recipients, ct);
                }
                catch (Exception ex) when (!ct.IsCancellationRequested)
                {
                    logger.LogError(ex, "Benachrichtigung für {Camera} fehlgeschlagen", start.Camera.Name);
                }
            }
        }
        catch (OperationCanceledException) { }
    }

    /// <summary>Prüft Einstellungen, Empfänger und Sperrzeit; null = keine Mail.</summary>
    private async Task<(SystemSettings Settings, MailServer Server, List<Recipient> Recipients)?> RecipientsAsync(Start start, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<LittleSisterDbContext>();
        var settings = await db.SystemSettings.AsNoTracking().FirstOrDefaultAsync(s => s.Id == SystemSettings.SingletonId, ct);
        if (settings is not { MailEnabled: true } || sender.ServerFrom(settings) is not { } server)
            return null;

        var id = start.Camera.Id;
        if (lastMail.TryGetValue(id, out var last) && start.At - last < TimeSpan.FromMinutes(settings.MailLockMinutes))
            return null;

        var hidden = await access.HiddenForAsync(id, ct);
        var users = await db.Users.AsNoTracking()
            .Where(u => u.MailAllowed && u.MailEnabled && u.Email != null && !db.UserMutedCameras.Any(m => m.UserId == u.Id && m.CameraId == id))
            .Select(u => new { u.Id, u.Email, u.MailQuietTimes, u.MailLanguage }).ToListAsync(ct);
        var local = LocalTime(start.At, settings).DateTime;
        var recipients = users.Where(u => !hidden.Contains(u.Id) && !QuietTime.Parse(u.MailQuietTimes).Any(q => q.Covers(local)))
            .Select(u => new Recipient(u.Email!, u.MailLanguage ?? settings.Language)).ToList();
        if (recipients.Count == 0)
            return null;

        lastMail[id] = start.At;
        return (settings, server, recipients);
    }

    /// <summary>Zeitpunkt in der Zeitzone der Installation.</summary>
    private static DateTimeOffset LocalTime(DateTimeOffset at, SystemSettings settings) =>
        TimeZoneInfo.ConvertTime(at, TimeZoneInfo.TryFindSystemTimeZoneById(settings.TimeZoneId, out var zone) ? zone : TimeZoneInfo.Utc);

    private async Task QueueAsync(Start start, SystemSettings settings, MailServer server, List<Recipient> recipients, CancellationToken ct)
    {
        try
        {
            var picture = start.Match;
            if (settings.MailPhotoDelaySeconds > 0)
            {
                // Immer zum eingestellten Zeitpunkt, auch wenn die Aufnahme dann schon zu Ende ist
                var wait = start.At + TimeSpan.FromSeconds(settings.MailPhotoDelaySeconds) - time.GetUtcNow();
                if (wait > TimeSpan.Zero)
                    await Task.Delay(wait, time, ct);
                picture = matches.Latest(start.Camera.Id, time.GetUtcNow());
            }
            var photo = await photos.CreateAsync(start.Camera, picture, settings.MailDrawBoxes, ct);
            var local = LocalTime(start.At, settings);
            foreach (var (language, emails) in ByLanguage(recipients))
            {
                var text = MailText.Recording(language, start.Camera.Name, local, start.Match, photo is not null);
                outbox.Writer.TryWrite(new Outgoing(start.Camera.Name, server, text, photo, $"{local:yyyy-MM-dd_HH-mm-ss}.jpg", emails, settings.MailBcc));
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex)
        {
            logger.LogError(ex, "Mail für {Camera} nicht vorbereitet", start.Camera.Name);
        }
    }

    private async Task SendLoopAsync(CancellationToken ct)
    {
        try
        {
            await foreach (var mail in outbox.Reader.ReadAllAsync(ct))
                await SendAsync(mail, ct);
        }
        catch (OperationCanceledException) { }
    }

    private async Task SendAsync(Outgoing mail, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                var count = await sender.SendAsync(mail.Server, mail.Text, mail.Photo, mail.PhotoName, mail.Recipients, mail.Bcc, ct);
                logger.LogInformation("Mail zu {About} an {Count} Empfänger verschickt", mail.About, count);
                return;
            }
            catch (MailException ex) when (ex.Temporary && attempt < Retries.Length)
            {
                logger.LogDebug("Mail zu {About} noch nicht verschickt, neuer Versuch folgt: {Error}", mail.About, ex.Message);
                await Task.Delay(Retries[attempt], time, ct);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                logger.LogWarning("Mail zu {About} nicht verschickt ({Code}): {Error}", mail.About, (ex as MailException)?.Code ?? "mailFailed", ex.Message);
                return;
            }
        }
    }
}

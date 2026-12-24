using System.Collections.Concurrent;
using System.Threading.Channels;
using LittleSister.Core.Cameras;
using LittleSister.Core.Settings;
using LittleSister.Infrastructure.Ai;
using LittleSister.Infrastructure.Data;
using LittleSister.Infrastructure.Events;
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
    IServiceScopeFactory scopes, CameraAccess access, AiMatches matches, MotionSignals signals, MailPhoto photos, MailSender sender,
    TimeProvider time, ILogger<MailNotifier> logger) : BackgroundService
{
    /// <summary>Wartezeiten vor einem neuen Versuch, wenn der Mailserver gerade nicht erreichbar ist.</summary>
    private static readonly TimeSpan[] Retries = [TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(60)];

    private sealed record Start(Camera Camera, DateTimeOffset At, AiMatch? Match);
    private sealed record Outgoing(string Camera, MailServer Server, MailText Text, byte[]? Photo, string PhotoName, List<string> Recipients, bool Bcc);

    // Begrenzt: Hängt der Mailserver, fallen die ältesten Mails weg statt den Speicher zu füllen
    private readonly Channel<Start> starts = Channel.CreateBounded<Start>(new BoundedChannelOptions(20) { FullMode = BoundedChannelFullMode.DropOldest });
    private readonly Channel<Outgoing> outbox = Channel.CreateBounded<Outgoing>(new BoundedChannelOptions(50) { FullMode = BoundedChannelFullMode.DropOldest });
    private readonly ConcurrentDictionary<Guid, DateTimeOffset> lastMail = new();

    /// <summary>Eine Aufnahme hat begonnen; kehrt sofort zurück.</summary>
    public void RecordingStarted(Camera camera, DateTimeOffset now) => starts.Writer.TryWrite(new Start(camera, now, matches.Take(camera.Id, now)));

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
    private async Task<(SystemSettings Settings, MailServer Server, List<string> Recipients)?> RecipientsAsync(Start start, CancellationToken ct)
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
            .Select(u => new { u.Id, u.Email }).ToListAsync(ct);
        var recipients = users.Where(u => !hidden.Contains(u.Id)).Select(u => u.Email!).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (recipients.Count == 0)
            return null;

        lastMail[id] = start.At;
        return (settings, server, recipients);
    }

    private async Task QueueAsync(Start start, SystemSettings settings, MailServer server, List<string> recipients, CancellationToken ct)
    {
        try
        {
            var picture = start.Match;
            if (settings.MailPhotoDelaySeconds > 0)
            {
                await WaitForPhotoAsync(start, TimeSpan.FromSeconds(settings.MailPhotoDelaySeconds), ct);
                picture = matches.Latest(start.Camera.Id, time.GetUtcNow());
            }
            var photo = await photos.CreateAsync(start.Camera, picture, settings.MailDrawBoxes, ct);
            var zone = TimeZoneInfo.TryFindSystemTimeZoneById(settings.TimeZoneId, out var z) ? z : TimeZoneInfo.Utc;
            var local = TimeZoneInfo.ConvertTime(start.At, zone);
            var text = MailText.Recording(settings.Language, start.Camera.Name, local, start.Match, photo is not null);
            outbox.Writer.TryWrite(new Outgoing(start.Camera.Name, server, text, photo, $"{local:yyyy-MM-dd_HH-mm-ss}.jpg", recipients, settings.MailBcc));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex)
        {
            logger.LogError(ex, "Mail für {Camera} nicht vorbereitet", start.Camera.Name);
        }
    }

    /// <summary>Wartet bis zum eingestellten Zeitpunkt; endet die Aufnahme (Bewegung plus Nachlauf) früher, nur bis dahin.</summary>
    private async Task WaitForPhotoAsync(Start start, TimeSpan delay, CancellationToken ct)
    {
        var postRoll = TimeSpan.FromSeconds(start.Camera.PostRollSeconds);
        while (true)
        {
            var now = time.GetUtcNow();
            var (motion, changed) = signals.Snapshot(start.Camera.Id);
            var until = start.At + delay;
            if (!motion.Active && (motion.EndUtc ?? now) + postRoll is var end && end < until)
                until = end;
            if (now >= until)
                return;
            // Beginnt oder endet eine Bewegung, verschiebt sich das Ende der Aufnahme
            await Task.WhenAny(changed, Task.Delay(until - now, time, ct));
            ct.ThrowIfCancellationRequested();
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
                logger.LogInformation("Mail zu {Camera} an {Count} Empfänger verschickt", mail.Camera, count);
                return;
            }
            catch (MailException ex) when (ex.Temporary && attempt < Retries.Length)
            {
                logger.LogDebug("Mail zu {Camera} noch nicht verschickt, neuer Versuch folgt: {Error}", mail.Camera, ex.Message);
                await Task.Delay(Retries[attempt], time, ct);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                logger.LogWarning("Mail zu {Camera} nicht verschickt ({Code}): {Error}", mail.Camera, (ex as MailException)?.Code ?? "mailFailed", ex.Message);
                return;
            }
        }
    }
}

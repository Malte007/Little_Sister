using LittleSister.Core.Cameras;
using LittleSister.Core.Settings;
using LittleSister.Infrastructure.Ai;
using LittleSister.Infrastructure.Data;
using LittleSister.Infrastructure.Mail;
using LittleSister.Infrastructure.Recording;
using LittleSister.Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace LittleSister.Infrastructure.Faults;

public enum FaultKind
{
    /// <summary>Kamera seit der eingestellten Zeit ohne Verbindung.</summary>
    CameraOffline,
    /// <summary>Aufnahmeordner nicht erreichbar oder nicht eingehängt.</summary>
    RecordingsUnavailable,
    /// <summary>Freispeichergrenze unterschritten, und es gibt nichts mehr zu löschen.</summary>
    StorageFull,
    /// <summary>KI ist eingeschaltet, erkennt aber gar nichts mehr.</summary>
    AiFailed,
}

/// <summary>Eine laufende Störung der Installation.</summary>
/// <param name="CameraId">Betroffene Kamera, nur bei <see cref="FaultKind.CameraOffline"/>.</param>
/// <param name="Reason">Fehlercode, falls bekannt, z. B. "cameraUnauthorized" oder "aiLoadFailed".</param>
public sealed record Fault(FaultKind Kind, Guid? CameraId, string? Camera, DateTimeOffset SinceUtc, string? Reason);

/// <summary>
/// Sucht regelmäßig nach Störungen, führt sie für das Warnzeichen der Admins und meldet Beginn und Ende je einmal per Mail.
/// Liest nur vorhandene Zustände und fragt weder Kameras noch KI zusätzlich ab. Der Stand lebt im Speicher:
/// Nach einem Neustart wird eine noch bestehende Störung erneut gemeldet.
/// </summary>
public sealed class FaultMonitor(
    IServiceScopeFactory scopes, CameraStatusRegistry statuses, RecordingSupervisor recording, RetentionService retention,
    OpenVinoObjectDetector detector, MailNotifier mails, TimeProvider time, ILogger<FaultMonitor> logger) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(15);

    /// <summary>So lange muss alles wieder laufen, bevor eine Störung als behoben gilt; verhindert Mails im Minutentakt bei Wackelkontakt.</summary>
    public static readonly TimeSpan Settle = TimeSpan.FromMinutes(1);

    /// <summary>Wie <see cref="Settle"/>, für den Speicher: Er pendelt nahe der Grenze mit jeder neuen Aufnahme.</summary>
    public static readonly TimeSpan StorageSettle = TimeSpan.FromMinutes(5);

    /// <summary>Kurze Aussetzer der KI (z. B. Neustart des KI-Servers) sind noch keine Störung.</summary>
    public static readonly TimeSpan AiDelay = TimeSpan.FromMinutes(2);

    internal enum Health { Ok, Bad, /* gerade nicht beurteilbar, z. B. beim Laden */ Unknown }

    private sealed class Track
    {
        public required Fault Fault { get; set; }
        public DateTimeOffset? OkSince { get; set; }
        public bool Reported { get; set; }
        public bool Mailed { get; set; }
    }

    private readonly Dictionary<(FaultKind, Guid?), Track> tracks = [];
    private volatile IReadOnlyList<Fault> current = [];

    /// <summary>Gemeldete Störungen, die neueste zuerst.</summary>
    public IReadOnlyList<Fault> Current => current;

    /// <summary>Wird aufgerufen, wenn sich <see cref="Current"/> geändert hat.</summary>
    public event Action? Changed;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval, time);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    await CheckAsync(time.GetUtcNow(), stoppingToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogError(ex, "Prüfung auf Störungen fehlgeschlagen");
                }
            }
        }
        catch (OperationCanceledException) { }
    }

    // Tests rufen die Prüfung selbst auf, während der Dienst läuft
    private readonly SemaphoreSlim check = new(1, 1);

    /// <summary>Eine Prüfung zum Zeitpunkt <paramref name="now"/>; öffentlich, damit Tests sie direkt auslösen können.</summary>
    public async Task CheckAsync(DateTimeOffset now, CancellationToken ct)
    {
        await check.WaitAsync(ct);
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<LittleSisterDbContext>();
            var settings = await db.SystemSettings.AsNoTracking().FirstOrDefaultAsync(s => s.Id == SystemSettings.SingletonId, ct);
            if (settings is null)
                return;
            var cameras = await db.Cameras.AsNoTracking().Where(c => c.RecordingMode != RecordingMode.Off).ToListAsync(ct);

            var seen = new HashSet<(FaultKind, Guid?)>();
            var rootMissing = recording.RootMissing;
            var diskFull = false;
            foreach (var camera in cameras)
            {
                var status = statuses.Get(camera.Id);
                diskFull |= IsDiskFull(status);
                var health = CameraHealth(camera, status);
                if (rootMissing)
                {
                    // Dann stehen alle Kameras still: eine Störung statt einer je Kamera, danach zählt die Zeit neu
                    if (tracks.TryGetValue((FaultKind.CameraOffline, camera.Id), out var waiting) && !waiting.Reported)
                        tracks.Remove((FaultKind.CameraOffline, camera.Id));
                    health = Health.Unknown;
                }
                // Genauer als der Takt, aber nie älter: Der Zustand kann noch von einer anderen Ursache stammen
                var since = status.State is CameraState.Error or CameraState.Connecting && status.SinceUtc > now - Interval && status.SinceUtc < now
                    ? status.SinceUtc : now;
                await StepAsync(new Fault(FaultKind.CameraOffline, camera.Id, camera.Name, since, CameraReason(status)),
                    health, TimeSpan.FromMinutes(settings.MailOfflineMinutes));
            }

            await StepAsync(new Fault(FaultKind.RecordingsUnavailable, null, null, now, null), rootMissing ? Health.Bad : Health.Ok, TimeSpan.Zero);
            // Eine volle Platte meldet ffmpeg auch dann, wenn die Freispeichergrenze auf 0 steht
            await StepAsync(new Fault(FaultKind.StorageFull, null, null, now, null),
                rootMissing ? Health.Unknown : retention.Shortage is not null || diskFull ? Health.Bad : Health.Ok, TimeSpan.Zero);
            // Ohne Kamera, die die KI nutzt, fehlt auch nichts
            if (settings.AiEnabled && cameras.Any(c => c.RecordingMode == RecordingMode.Motion && c.MotionDetection == MotionDetection.Ai))
            {
                var ai = detector.Status;
                await StepAsync(new Fault(FaultKind.AiFailed, null, null, now, ai.State == "Unavailable" ? ai.Reason : "aiFailed"),
                    ai.State switch { "Unavailable" => Health.Bad, "Ready" => detector.Failing ? Health.Bad : Health.Ok, _ => Health.Unknown }, AiDelay);
            }

            // Kamera gelöscht, Aufnahme oder KI ausgeschaltet: Störung erledigt sich ohne Meldung, „wieder da“ wäre falsch
            foreach (var key in tracks.Keys.Where(k => !seen.Contains(k)).ToList())
                tracks.Remove(key);
            Publish();

            async Task StepAsync(Fault fault, Health health, TimeSpan delay)
            {
                var key = (fault.Kind, fault.CameraId);
                seen.Add(key);
                tracks.TryGetValue(key, out var track);
                switch (health)
                {
                    case Health.Bad:
                        if (track is null)
                            tracks[key] = track = new Track { Fault = fault };
                        else
                            track.Fault = fault with { SinceUtc = track.Fault.SinceUtc };
                        track.OkSince = null;
                        if (!track.Reported && now - track.Fault.SinceUtc >= delay)
                        {
                            track.Reported = true;
                            logger.LogWarning("Störung: {Kind} {Camera}", fault.Kind, fault.Camera);
                        }
                        break;
                    case Health.Ok when track is { Reported: false }:
                        tracks.Remove(key);
                        return;
                    case Health.Ok when track is not null:
                        track.OkSince ??= now;
                        if (now - track.OkSince < (fault.Kind == FaultKind.StorageFull ? StorageSettle : Settle))
                            break;
                        tracks.Remove(key);
                        logger.LogInformation("Störung behoben: {Kind} {Camera}", fault.Kind, fault.Camera);
                        if (track.Mailed && settings.MailSystemFaults)
                            await mails.SystemAsync((language, local) => MailText.FaultOver(language, track.Fault, local(track.OkSince.Value),
                                track.OkSince.Value - track.Fault.SinceUtc), ct);
                        return;
                }
                // Auch später noch, wenn der Schalter oder die Adresse erst nach Beginn der Störung dazukommt
                if (track is { Reported: true, Mailed: false, OkSince: null } && settings.MailSystemFaults)
                    track.Mailed = await mails.SystemAsync((language, local) => MailText.FaultBegan(language, track.Fault, local(track.Fault.SinceUtc),
                        settings.RecordingsPath, retention.Shortage), ct);
            }
        }
        finally { check.Release(); }
    }

    private void Publish()
    {
        List<Fault> faults = [.. tracks.Values.Where(t => t.Reported).Select(t => t.Fault).OrderByDescending(f => f.SinceUtc)];
        if (faults.SequenceEqual(current))
            return;
        current = faults;
        Changed?.Invoke();
    }

    internal static Health CameraHealth(Camera camera, CameraStatus status) => status.State switch
    {
        // Dafür gibt es die Meldung „Speicher voll“
        _ when IsDiskFull(status) => Health.Unknown,
        CameraState.Error or CameraState.Connecting => Health.Bad,
        CameraState.Recording => Health.Ok,
        // Ohne Vorlauf läuft im Wartezustand keine Aufnahme; dann zeigt nur die Bewegungserkennung, ob die Kamera da ist
        CameraState.Standby when camera is { RecordingMode: RecordingMode.Motion, PreRollSeconds: 0 } => status.Events switch
        {
            EventState.Connected => Health.Ok,
            EventState.Error when camera.MotionDetection != MotionDetection.Onvif || status.EventError == "onvifUnreachable" => Health.Bad,
            EventState.Error => Health.Ok, // Kamera antwortet, nur ihre Ereignisse gehen nicht
            _ => Health.Unknown,
        },
        CameraState.Standby => Health.Ok,
        _ => Health.Unknown, // Idle: Aufnahme startet gerade neu, z. B. nach einer Änderung
    };

    private static bool IsDiskFull(CameraStatus status) =>
        status.State is CameraState.Error or CameraState.Connecting && status.LastError?.Contains("No space left on device", StringComparison.OrdinalIgnoreCase) == true;

    private static string? CameraReason(CameraStatus status) =>
        status.LastError?.Contains("401 Unauthorized", StringComparison.OrdinalIgnoreCase) == true ? "cameraUnauthorized" : null;
}

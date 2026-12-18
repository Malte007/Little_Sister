using System.Collections.Concurrent;

namespace LittleSister.Infrastructure.Recording;

/// <summary>Zustand einer Kamera aus Sicht der Aufnahme.</summary>
public enum CameraState
{
    /// <summary>Aufnahme ist für diese Kamera ausgeschaltet.</summary>
    Idle,
    /// <summary>Modus "Bei Bewegung": wartet auf Bewegung, es wird nichts gespeichert.</summary>
    Standby,
    /// <summary>ffmpeg startet und verbindet sich.</summary>
    Connecting,
    /// <summary>Segmente werden geschrieben.</summary>
    Recording,
    /// <summary>Verbindung verloren oder ffmpeg abgestürzt; Neustart läuft.</summary>
    Error,
}

/// <summary>Verbindung zu den ONVIF-Ereignissen einer Kamera.</summary>
public enum EventState
{
    /// <summary>Keine Ereignisse (keine ONVIF-Adresse oder Aufnahme aus).</summary>
    None,
    Connecting,
    Connected,
    /// <summary>Abonnement fehlgeschlagen; neuer Versuch läuft.</summary>
    Error,
}

/// <param name="EventError">Fehlercode der Ereignisverbindung, z. B. "onvifUnauthorized".</param>
/// <param name="Motion">Meldet die Kamera gerade Bewegung?</param>
/// <param name="AiError">KI-Erkennung: Grund, warum gerade jede Bewegung zählt (Rückfall), z. B. "aiNoModel"; null = in Ordnung.</param>
/// <param name="AiObject">KI-Erkennung: Objektart, die gerade die Aufnahme auslöst.</param>
public sealed record CameraStatus(
    CameraState State,
    DateTimeOffset SinceUtc,
    string? LastError = null,
    int Restarts = 0,
    DateTimeOffset? LastSegmentUtc = null,
    EventState Events = EventState.None,
    string? EventError = null,
    bool Motion = false,
    DateTimeOffset? LastMotionUtc = null,
    string? AiError = null,
    string? AiObject = null);

/// <summary>Aktueller Zustand aller Kameras im Speicher (wird nicht persistiert).</summary>
public sealed class CameraStatusRegistry(TimeProvider time)
{
    private readonly ConcurrentDictionary<Guid, CameraStatus> statuses = new();

    /// <summary>Wird nach jeder Änderung aufgerufen (null = Kamera entfernt), z. B. für die Live-Meldung an die Oberfläche.</summary>
    public event Action<Guid, CameraStatus?>? Changed;

    public CameraStatus Get(Guid cameraId) =>
        statuses.TryGetValue(cameraId, out var status) ? status : new CameraStatus(CameraState.Idle, time.GetUtcNow());

    /// <summary>Ändert den Zustand; der Zeitpunkt "seit" bleibt erhalten, solange der Zustand gleich bleibt.</summary>
    public void Update(Guid cameraId, Func<CameraStatus, CameraStatus> update)
    {
        var changed = true;
        var status = statuses.AddOrUpdate(
            cameraId,
            _ => update(new CameraStatus(CameraState.Idle, time.GetUtcNow())),
            (_, old) =>
            {
                var updated = update(old);
                updated = updated.State == old.State ? updated with { SinceUtc = old.SinceUtc } : updated with { SinceUtc = time.GetUtcNow() };
                changed = updated != old;
                return updated;
            });
        if (changed)
            Changed?.Invoke(cameraId, status);
    }

    public void Remove(Guid cameraId)
    {
        if (statuses.TryRemove(cameraId, out _))
            Changed?.Invoke(cameraId, null);
    }
}

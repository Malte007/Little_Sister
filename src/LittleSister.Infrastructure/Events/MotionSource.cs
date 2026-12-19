using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using LittleSister.Core.Cameras;
using LittleSister.Infrastructure.Onvif;
using LittleSister.Infrastructure.Security;
using Microsoft.Extensions.Logging;

namespace LittleSister.Infrastructure.Events;

/// <summary>Liefert den Bewegungszustand einer Kamera; austauschbar für Tests.</summary>
public interface IMotionSource
{
    /// <summary>Zuerst den aktuellen Zustand, danach jede Änderung. Bricht die Verbindung ab, gibt es eine Ausnahme.</summary>
    IAsyncEnumerable<bool> WatchAsync(Camera camera, CancellationToken ct);
}

/// <summary>
/// Objektgruppen, die eine Kamera tatsächlich per ONVIF gemeldet hat (z. B. Reolink "PeopleDetect").
/// Manche Kameras nennen ihre KI-Themen nicht in GetEventProperties, schicken sie aber; so wird die Auswahl
/// trotzdem nur bei Kameras mit eigener Objekterkennung angeboten. Nur im Speicher: nach einem Neustart
/// lernt Little Sister sie mit der nächsten Meldung neu, bereits gewählte Gruppen bleiben ohnehin sichtbar.
/// </summary>
public sealed class OnvifObjectGroupsSeen
{
    private readonly ConcurrentDictionary<Guid, ConcurrentDictionary<string, byte>> seen = new();

    /// <summary>Merkt sich die Gruppe; true, wenn sie für diese Kamera neu ist.</summary>
    public bool Add(Guid cameraId, string group) => seen.GetOrAdd(cameraId, _ => new()).TryAdd(group, 0);

    public IReadOnlyCollection<string> Get(Guid cameraId) => seen.TryGetValue(cameraId, out var groups) ? [.. groups.Keys] : [];
}

/// <summary>Bewegung aus den ONVIF-Ereignissen der Kamera (PullPoint, ersatzweise von der Kamera geschickt).</summary>
public sealed class OnvifMotionSource(
    OnvifClient onvif, CameraCredentialProtector credentials, IOnvifEventCallback callback, TimeProvider time,
    OnvifObjectGroupsSeen objectGroups, ILogger<OnvifMotionSource> logger) : IMotionSource
{
    /// <summary>
    /// Zählt die Meldung als Auslöser? Ohne gewählte Gruppen jede Bewegungsmeldung, sonst nur passende
    /// Objektmeldungen der Kamera-KI (z. B. Reolink "PeopleDetect"); die reine Bewegung zählt dann nicht.
    /// </summary>
    public static bool Triggers(OnvifEvent e, IReadOnlyList<string> groups) =>
        groups.Count == 0 ? e.IsMotion : e.ObjectGroup is { } g && groups.Contains(g);

    public async IAsyncEnumerable<bool> WatchAsync(Camera camera, [EnumeratorCancellation] CancellationToken ct)
    {
        await using var subscription = await onvif.SubscribeEventsAsync(
            camera.OnvifAddress!, camera.Username, credentials.Unprotect(camera.ProtectedPassword), ct, callback);

        logger.LogDebug("Ereignisse von {Camera} abonniert: {Mode}", camera.Name,
            subscription.Consumer is { } consumer ? $"Kamera schickt selbst an {consumer}" : "PullPoint");

        var groups = OnvifObjects.Parse(camera.OnvifObjects);
        bool Counts(OnvifEvent e) => Triggers(e, groups);

        // Zustand je Thema und Quelle; Bewegung, solange irgendeine davon aktiv ist
        var states = new Dictionary<string, bool>();
        // Jede Art Meldung einmal protokollieren: zeigt, was die Kamera überhaupt schickt
        var seen = new HashSet<string>();
        bool? last = null;
        var renewAt = time.GetUtcNow() + OnvifEventSubscription.RenewInterval;

        while (!ct.IsCancellationRequested)
        {
            var started = time.GetUtcNow();
            var events = await subscription.PullAsync(ct);
            foreach (var e in events)
            {
                if (seen.Add($"{e.Topic}|{e.Source}"))
                    logger.LogDebug("Meldung von {Camera}: {Topic} [{Source}] = {Active} ({Kind})", camera.Name, e.Topic, e.Source,
                        e.Active?.ToString() ?? "?", Counts(e) ? "löst aus" : "wird nicht ausgewertet");
                // Objektmeldung der Kamera-KI: merken, damit die Kamera-Einstellungen die Auswahl anbieten
                if (e.ObjectGroup is { } group && objectGroups.Add(camera.Id, group))
                    logger.LogInformation("{Camera} meldet eigene Objekterkennung per ONVIF: {Group} ({Topic})", camera.Name, group, e.Topic);
                if (Counts(e) && e.Active is not null)
                    states[$"{e.Topic}|{e.Source}"] = e.Active.Value;
            }

            var active = states.Values.Any(v => v);
            if (active != last)
            {
                last = active;
                yield return active;
            }

            if (time.GetUtcNow() >= renewAt)
            {
                await subscription.RenewAsync(ct);
                renewAt = time.GetUtcNow() + OnvifEventSubscription.RenewInterval;
            }

            // Manche Kameras warten nicht auf neue Meldungen, sondern antworten sofort: dann nicht im Kreis fragen
            if (events.Count == 0 && time.GetUtcNow() - started < TimeSpan.FromSeconds(1))
                await Task.Delay(TimeSpan.FromSeconds(1), time, ct);
        }
    }
}

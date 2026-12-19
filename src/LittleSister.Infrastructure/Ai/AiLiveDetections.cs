using System.Collections.Concurrent;

namespace LittleSister.Infrastructure.Ai;

/// <summary>Ein Rahmen für das Live-Bild; Counts = würde eine Aufnahme auslösen (Objektart gewählt, genug im Erkennungsbereich).</summary>
public sealed record AiLiveBox(string Label, float Confidence, float X, float Y, float Width, float Height, bool Counts);

/// <summary>Ergebnis eines geprüften Bildes für das Live-Bild (Pflichtenheft F12); leere Liste = nichts erkannt.</summary>
public sealed record AiLiveFrame(DateTimeOffset TimeUtc, IReadOnlyList<AiLiveBox> Boxes);

/// <summary>
/// Verbindet KI-Quellen und offene Live-Bilder: Wer zuschaut, meldet sich je Kamera an (Schlüssel z. B. die
/// SignalR-Verbindung) und bekommt jedes Ergebnis. Nur ein Zuschauer der Einzelansicht (focused) lässt die KI die Kamera
/// auch ohne Bewegung dauernd und schneller prüfen; in der Übersicht gibt es Rahmen nur, wenn die KI ohnehin läuft.
/// </summary>
public sealed class AiLiveDetections
{
    // Wert: Einzelansicht (true) oder Kachel in der Übersicht (false)
    private readonly ConcurrentDictionary<(string Key, Guid Camera), bool> watchers = new();

    /// <summary>Anzahl der Zuschauer einer Kamera hat sich geändert.</summary>
    public event Action<Guid>? WatchersChanged;

    /// <summary>Neues Ergebnis für eine Kamera (nur solange jemand zuschaut).</summary>
    public event Action<Guid, AiLiveFrame>? Detected;

    /// <summary>Irgendjemand zeigt das Live-Bild (Einzelansicht oder Übersicht): Ergebnisse melden.</summary>
    public bool IsWatched(Guid cameraId) => watchers.Keys.Any(w => w.Camera == cameraId);

    /// <summary>Jemand hat die Einzelansicht offen: dauernd und schneller prüfen.</summary>
    public bool IsFocused(Guid cameraId) => watchers.Any(w => w.Key.Camera == cameraId && w.Value);

    /// <param name="focused">true = Einzelansicht, false = Kachel in der Übersicht.</param>
    public void Watch(string key, Guid cameraId, bool focused = true)
    {
        var changed = true;
        watchers.AddOrUpdate((key, cameraId), focused, (_, old) =>
        {
            changed = old != focused;
            return focused;
        });
        if (changed)
            WatchersChanged?.Invoke(cameraId);
    }

    public void Unwatch(string key, Guid cameraId)
    {
        if (watchers.TryRemove((key, cameraId), out _))
            WatchersChanged?.Invoke(cameraId);
    }

    /// <summary>Alle Anmeldungen eines Zuschauers aufheben, z. B. wenn die Verbindung abbricht.</summary>
    public void UnwatchAll(string key)
    {
        foreach (var watcher in watchers.Keys.Where(w => w.Key == key).ToList())
            Unwatch(watcher.Key, watcher.Camera);
    }

    public void Publish(Guid cameraId, AiLiveFrame frame) => Detected?.Invoke(cameraId, frame);
}

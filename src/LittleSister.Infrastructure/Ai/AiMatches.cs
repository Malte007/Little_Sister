using System.Collections.Concurrent;

namespace LittleSister.Infrastructure.Ai;

/// <summary>Bild und Rahmen der Erkennung, die eine Aufnahme ausgelöst hat.</summary>
public sealed record AiMatch(RgbFrame Frame, IReadOnlyList<AiLiveBox> Boxes, DateTimeOffset At);

/// <summary>
/// Hält je Kamera die auslösende Erkennung kurz fest, damit die Benachrichtigung genau dieses schon
/// geprüfte Bild verwendet und kein neues von der Kamera holen muss. Für ein verzögertes Foto gibt es
/// zusätzlich das jeweils neueste geprüfte Bild.
/// </summary>
public sealed class AiMatches
{
    /// <summary>Ältere Erkennungen gehören nicht mehr zur gerade beginnenden Aufnahme.</summary>
    public static readonly TimeSpan MaxAge = TimeSpan.FromSeconds(10);

    /// <summary>So alt darf das neueste Bild für ein verzögertes Foto höchstens sein.</summary>
    public static readonly TimeSpan MaxLatestAge = TimeSpan.FromSeconds(2);

    private readonly ConcurrentDictionary<Guid, AiMatch> matches = new(), latest = new();

    public void Set(Guid cameraId, AiMatch match) => matches[cameraId] = match;

    /// <summary>Entnimmt die Erkennung; null, wenn die Aufnahme nicht durch die KI begann.</summary>
    public AiMatch? Take(Guid cameraId, DateTimeOffset now) =>
        matches.TryRemove(cameraId, out var match) && now - match.At <= MaxAge ? match : null;

    /// <summary>Merkt das zuletzt geprüfte Bild einer laufenden Aufnahme, auch wenn darauf nichts erkannt wurde.</summary>
    public void SetLatest(Guid cameraId, AiMatch frame) => latest[cameraId] = frame;

    /// <summary>Das gerade eben geprüfte Bild; null, wenn die KI diese Kamera im Moment nicht prüft.</summary>
    public AiMatch? Latest(Guid cameraId, DateTimeOffset now) =>
        latest.TryGetValue(cameraId, out var frame) && now - frame.At <= MaxLatestAge ? frame : null;
}

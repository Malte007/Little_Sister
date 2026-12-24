using System.Collections.Concurrent;

namespace LittleSister.Infrastructure.Ai;

/// <summary>Bild und Rahmen der Erkennung, die eine Aufnahme ausgelöst hat.</summary>
public sealed record AiMatch(RgbFrame Frame, IReadOnlyList<AiLiveBox> Boxes, DateTimeOffset At);

/// <summary>
/// Hält je Kamera die auslösende Erkennung kurz fest, damit die Benachrichtigung genau dieses schon
/// geprüfte Bild verwendet und kein neues von der Kamera holen muss.
/// </summary>
public sealed class AiMatches
{
    /// <summary>Ältere Erkennungen gehören nicht mehr zur gerade beginnenden Aufnahme.</summary>
    public static readonly TimeSpan MaxAge = TimeSpan.FromSeconds(10);

    private readonly ConcurrentDictionary<Guid, AiMatch> matches = new();

    public void Set(Guid cameraId, AiMatch match) => matches[cameraId] = match;

    /// <summary>Entnimmt die Erkennung; null, wenn die Aufnahme nicht durch die KI begann.</summary>
    public AiMatch? Take(Guid cameraId, DateTimeOffset now) =>
        matches.TryRemove(cameraId, out var match) && now - match.At <= MaxAge ? match : null;
}

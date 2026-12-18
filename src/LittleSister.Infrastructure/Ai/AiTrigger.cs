using LittleSister.Core.Cameras;

namespace LittleSister.Infrastructure.Ai;

/// <summary>
/// Entscheidet, ob eine Erkennung eine Aufnahme auslöst: gewählte Objektart und genug Überlappung
/// mit dem Erkennungsbereich (Pflichtenheft F05, F08). Die Mindestsicherheit prüft schon der Detektor.
/// </summary>
public sealed class AiTrigger
{
    private readonly HashSet<string> objects;
    private readonly string? zones;
    private readonly float minOverlap;

    public AiTrigger(Camera camera)
    {
        objects = AiDefaults.ParseObjects(camera.AiObjects).ToHashSet(StringComparer.OrdinalIgnoreCase);
        zones = MotionZones.IsValid(camera.MotionZones) && camera.MotionZones!.Contains('0') ? camera.MotionZones : null;
        minOverlap = Math.Clamp(camera.AiMinOverlapPercent, 1, 100) / 100f;
    }

    /// <summary>Erste Erkennung, die auslöst; null = keine.</summary>
    public Detection? FirstMatch(IEnumerable<Detection> detections) =>
        detections.Where(d => objects.Contains(d.Label)).OrderByDescending(d => d.Confidence)
            .FirstOrDefault(d => Overlap(d, zones) >= minOverlap);

    /// <summary>Rahmen der gewählten Objektarten für das Live-Bild, mit der Angabe, ob sie auslösen würden.</summary>
    public IReadOnlyList<AiLiveBox> Boxes(IEnumerable<Detection> detections) =>
        detections.Where(d => objects.Contains(d.Label))
            .Select(d => new AiLiveBox(d.Label, d.Confidence, d.X, d.Y, d.Width, d.Height, Overlap(d, zones) >= minOverlap))
            .ToList();

    /// <summary>Anteil (0–1) der Rahmenfläche, der in aktiven Feldern des Rasters liegt; ohne Bereiche 1.</summary>
    public static float Overlap(Detection d, string? zones)
    {
        if (zones is null)
            return 1;
        var area = d.Width * d.Height;
        if (area <= 0)
            return 0;
        float cellW = 1f / MotionZones.Columns, cellH = 1f / MotionZones.Rows, inside = 0;
        for (var row = 0; row < MotionZones.Rows; row++)
        for (var col = 0; col < MotionZones.Columns; col++)
        {
            if (zones[row * MotionZones.Columns + col] != '1')
                continue;
            var w = Math.Min(d.X + d.Width, (col + 1) * cellW) - Math.Max(d.X, col * cellW);
            var h = Math.Min(d.Y + d.Height, (row + 1) * cellH) - Math.Max(d.Y, row * cellH);
            if (w > 0 && h > 0)
                inside += w * h;
        }
        return Math.Min(1, inside / area);
    }
}

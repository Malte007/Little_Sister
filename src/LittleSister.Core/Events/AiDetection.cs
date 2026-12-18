namespace LittleSister.Core.Events;

/// <summary>
/// Ein von der KI erkanntes Objekt in einem geprüften Bild (Pflichtenheft F14, D04). Rahmen relativ zum
/// ungedrehten Kamerabild (0–1); wird zusammen mit den Aufnahmen gelöscht.
/// </summary>
public sealed class AiDetection
{
    public long Id { get; set; }

    public Guid CameraId { get; set; }

    /// <summary>Zeitpunkt des geprüften Bildes; alle Rahmen eines Bildes haben denselben.</summary>
    public DateTimeOffset TimeUtc { get; set; }

    /// <summary>Objektart in COCO-Schreibweise, z. B. „person“.</summary>
    public string Label { get; set; } = "";

    public float Confidence { get; set; }

    public float X { get; set; }

    public float Y { get; set; }

    public float Width { get; set; }

    public float Height { get; set; }

    /// <summary>Hätte eine Aufnahme ausgelöst (gewählte Objektart, genug im Erkennungsbereich).</summary>
    public bool Counts { get; set; }
}

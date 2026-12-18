namespace LittleSister.Infrastructure.Ai;

/// <summary>Erkennt Objekte in Kamerabildern; austauschbar für Tests (und später externe Detektoren).</summary>
public interface IObjectDetector
{
    /// <summary>Bereit mit geladenem Modell? Sonst steht der Grund in <see cref="UnavailableReason"/>.</summary>
    bool IsReady { get; }

    /// <summary>Fehlercode, warum die KI nicht bereit ist, z. B. "aiDisabled", "aiNoModel", "aiRuntimeMissing".</summary>
    string? UnavailableReason { get; }

    /// <summary>ffmpeg-Filter, mit dem die Bilder für das geladene Modell verkleinert werden.</summary>
    string ScaleFilter { get; }

    /// <summary>Objekte ab Mindestsicherheit (0–1) mit Rahmen relativ zum Bild.</summary>
    Task<IReadOnlyList<Detection>> DetectAsync(RgbFrame frame, float minConfidence, CancellationToken ct);
}

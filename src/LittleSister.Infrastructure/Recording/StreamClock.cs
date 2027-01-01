using System.Globalization;
using System.Text.RegularExpressions;

namespace LittleSister.Infrastructure.Recording;

/// <summary>
/// Erkennt Sprünge in der Zeitrechnung eines Streams. Bricht die Kamera kurz ab, verbindet go2rtc neu und reicht deren neue
/// Zeitstempel an das laufende ffmpeg weiter. Springen sie zurück, drückt ffmpeg alle weiteren Bilder auf fast denselben
/// Zeitpunkt zusammen: In der Wiedergabe sind dann nur noch Standbilder zu sehen.
/// </summary>
internal sealed partial class StreamClock
{
    /// <summary>Kleinere Abweichungen sind normaler Takt der Kamera.</summary>
    private const double MaxGapSeconds = 2;

    /// <summary>Rücksprung in Zeitstempel-Schritten: 1 s beim Bild (90 kHz), beim gröber gezählten Ton mehr.</summary>
    private const long MaxBackwardTicks = 90_000;

    /// <summary>
    /// ffmpeg-Filter vor „fps“ und „select“: schließt Zeitsprünge, sonst kämen danach stundenlang keine Bilder (Sprung zurück)
    /// oder tausende Wiederholungen je Sekunde (Sprung vor). Ohne Sprung bleiben die Zeiten, wie sie sind.
    /// </summary>
    internal const string Filter =
        @"setpts='if(isnan(PREV_INPTS)\,PTS\,PREV_OUTPTS+if(between(PTS-PREV_INPTS\,0\,10/TB)\,PTS-PREV_INPTS\,0.04/TB))'";

    private double? lastEnd;

    /// <summary>Prüft ein fertiges Segment (Sekunden seit Streambeginn); true = es schließt nicht an das vorige an.</summary>
    public bool Jumped(double from, double to)
    {
        var jumped = lastEnd is { } end && Math.Abs(from - end) > MaxGapSeconds;
        lastEnd = to;
        return jumped;
    }

    /// <summary>Meldet ffmpeg in dieser Zeile, dass die Zeit deutlich zurückspringt?</summary>
    public static bool IsBackwardJump(string line) =>
        BackwardLine().Match(line) is { Success: true } m
        && long.TryParse(m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var previous)
        && long.TryParse(m.Groups[2].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var current)
        && previous - current > MaxBackwardTicks;

    /// <summary>
    /// Meldet ffmpeg, dass die Paketnummern neu beginnen? Das ist das früheste Zeichen einer neuen Verbindung; die Folgen
    /// für die Zeit zeigen sich erst bis zu 10 s später.
    /// </summary>
    public static bool IsNewConnection(string line) => line.Contains("bad cseq", StringComparison.Ordinal);

    // Ältere ffmpeg-Versionen schreiben "Non-monotonous"
    [GeneratedRegex(@"Non-monoton\w+ DTS.*previous: (-?\d+), current: (-?\d+)")]
    private static partial Regex BackwardLine();
}

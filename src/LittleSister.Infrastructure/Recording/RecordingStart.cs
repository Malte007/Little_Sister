using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using LittleSister.Core.Cameras;
using Microsoft.Extensions.Logging;

namespace LittleSister.Infrastructure.Recording;

/// <summary>
/// Bereinigt den Anfang einer Aufnahme. Steigt ffmpeg zwischen zwei Vollbildern ein, kommt zuerst nur Ton; das erste
/// Vollbild zieht ffmpeg dann auf den Dateianfang vor und lässt es bis zum nächsten Bild stehen. In der Wiedergabe hinge
/// das Video so lange, während die KI-Rahmen schon weiterlaufen. Deshalb beginnt die Datei hier erst mit dem Vollbild.
/// Ohne Vorlauf entfällt außerdem, was vor dem letzten Vollbild vor der Auslösung liegt.
/// </summary>
internal sealed class RecordingStart(RecordingOptions options, ILogger logger)
{
    /// <summary>Kürzeres Stehen fällt nicht auf und kann auch vom ungleichmäßigen Takt der Kamera kommen.</summary>
    internal const double MinSeconds = 0.5;

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    /// <summary>Schneidet das stehende Bild am Anfang weg; ohne Neuberechnung des Videos.</summary>
    /// <returns>Tatsächliche Länge. Klappt etwas nicht, bleiben Datei und Länge, wie sie sind.</returns>
    public Task<TimeSpan> TrimAsync(string file, TimeSpan duration) => RewriteAsync(file, duration, packets =>
    {
        var (still, length) = Measure(packets, duration.TotalSeconds);
        return (still > 0 ? TrimArguments(file, Trimmed(file), still) : null, length);
    });

    /// <summary>Lässt die Datei mit dem letzten Vollbild vor <paramref name="at"/> beginnen (gerechnet ab Dateianfang).</summary>
    /// <returns>Neue Länge. Klappt etwas nicht, bleiben Datei und Länge, wie sie sind.</returns>
    public Task<TimeSpan> CutAsync(string file, TimeSpan at, TimeSpan duration) => RewriteAsync(file, duration, packets =>
    {
        var keyframe = LastKeyframe(packets, at.TotalSeconds);
        return keyframe >= MinSeconds && keyframe < duration.TotalSeconds
            ? (CutArguments(file, Trimmed(file), keyframe), duration.TotalSeconds - keyframe)
            : (null, duration.TotalSeconds);
    });

    /// <summary>
    /// Schließt Zeitsprünge innerhalb der Datei: Verbindet sich die Kamera neu, liegen alle Bilder nach dem ersten sonst
    /// Stunden später. Die Wiedergabe zeigte nur ein Standbild, und jeder Export mit dieser Datei wäre unbrauchbar.
    /// </summary>
    public Task<TimeSpan> CloseGapsAsync(string file, TimeSpan duration) =>
        RewriteAsync(file, duration, _ => (GapArguments(file, Trimmed(file)), duration.TotalSeconds));

    // Andere Endung, damit kein Aufräumen die halbfertige Datei als Aufnahme übernimmt
    private static string Trimmed(string file) => file + ".trim";

    /// <param name="plan">Bekommt die Pakete der Datei; liefert den ffmpeg-Aufruf (null = nichts zu tun) und die neue Länge.</param>
    private async Task<TimeSpan> RewriteAsync(string file, TimeSpan duration, Func<string, (IReadOnlyList<string>? Arguments, double Length)> plan)
    {
        var trimmed = Trimmed(file);
        try
        {
            var packets = await RunAsync(options.FfprobePath,
                ["-v", "error", "-show_entries", "packet=codec_type,dts_time,duration_time,flags", "-of", "csv=p=0", file]);
            var (arguments, length) = plan(packets);
            if (arguments is not null)
            {
                await RunAsync(options.FfmpegPath, arguments);
                File.Move(trimmed, file, overwrite: true);
            }
            return TimeSpan.FromSeconds(length);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or Win32Exception or OperationCanceledException)
        {
            logger.LogWarning("Anfang der Aufnahme {File} nicht bereinigt: {Error}", Path.GetFileName(file), StreamUrl.Redact(ex.Message));
            return duration;
        }
        finally
        {
            try { File.Delete(trimmed); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* stört die Aufnahme nicht */ }
        }
    }

    /// <summary>
    /// Wertet die Pakete aus ("video,Zeit,Dauer,Merkmale" je Zeile): Still = so lange steht das erste Bild (0 = gar nicht),
    /// Length = Länge der Aufnahme ohne diese Zeit.
    /// </summary>
    internal static (double Still, double Length) Measure(string packets, double duration)
    {
        var video = new List<(double Time, double Duration)>();
        var audio = false;
        foreach (var line in packets.Split('\n'))
        {
            var parts = line.Trim().Split(',');
            audio |= parts[0] == "audio";
            if (parts[0] == "video" && parts.Length >= 3 && TryParse(parts[1], out var at))
                video.Add((at, TryParse(parts[2], out var d) ? d : 0));
        }
        if (video.Count < 3)
            return (0, duration);

        if (audio)
        {
            // Übliche Bilddauer aus den folgenden Bildern; was darüber hinausgeht, stand das erste Bild
            var still = video[1].Time - video[0].Time - (video[2].Time - video[1].Time);
            return still >= MinSeconds && still < duration ? (still, duration - still) : (0, duration);
        }
        // Ohne Ton rückt ffmpeg alle Bilder nach vorn: Die Datei stimmt, nur die gemeldete Länge enthält die Wartezeit
        var length = video[^1].Time + video[^1].Duration - video[0].Time;
        return (0, length > 0 && duration - length >= MinSeconds ? length : duration);

        static bool TryParse(string text, out double value) => double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
    }

    /// <summary>Zeit des letzten Vollbilds bis <paramref name="at"/>; 0, wenn es davor keines gibt.</summary>
    internal static double LastKeyframe(string packets, double at)
    {
        var last = 0.0;
        foreach (var line in packets.Split('\n'))
        {
            var parts = line.Trim().Split(',');
            if (parts.Length >= 4 && parts[0] == "video" && parts[3].Contains('K')
                && double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var time) && time <= at)
                last = Math.Max(last, time);
        }
        return last;
    }

    /// <summary>Bild und Ton vor <paramref name="from"/> (Zeit eines Vollbilds) entfallen, der Rest rückt an den Anfang.</summary>
    internal static IReadOnlyList<string> CutArguments(string input, string output, double from)
    {
        var s = from.ToString("0.######", CultureInfo.InvariantCulture);
        // Halbe Millisekunde Spielraum: ffprobe rundet, das Vollbild selbst darf nicht wegfallen
        var filter = $"noise=drop='lt(dts*tb,{s}-0.0005)',setts=ts='TS-{s}/TB'";
        return Arguments(input, output, filter, filter);
    }

    /// <summary>Erstes Bild bleibt bei 0, alles Weitere rückt um <paramref name="still"/> Sekunden vor; der Ton davor entfällt.</summary>
    internal static IReadOnlyList<string> TrimArguments(string input, string output, double still)
    {
        var s = still.ToString("0.######", CultureInfo.InvariantCulture);
        return Arguments(input, output, $"setts=ts='if(N,TS-{s}/TB,TS)'", $"noise=drop='lt(pts*tb,{s})',setts=ts='TS-{s}/TB'");
    }

    /// <summary>Abstände über 2 s oder rückwärts werden durch eine übliche Bilddauer ersetzt, alle anderen bleiben.</summary>
    internal static IReadOnlyList<string> GapArguments(string input, string output)
    {
        const string Dts = "if(N,PREV_OUTDTS+if(between(DTS-PREV_INDTS,0,2/TB),DTS-PREV_INDTS,0.04/TB),DTS)";
        const string Filter = $"setts=dts='{Dts}':pts='{Dts}+PTS-DTS'";
        return Arguments(input, output, Filter, Filter);
    }

    private static IReadOnlyList<string> Arguments(string input, string output, string video, string audio) =>
    [
        "-hide_banner", "-loglevel", "error", "-nostdin", "-y", "-i", input, "-map", "0", "-c", "copy",
        "-bsf:v", video, "-bsf:a", audio, "-f", "mp4", "-movflags", CameraRecorder.Mp4Flags, output,
    ];

    private static async Task<string> RunAsync(string program, IReadOnlyList<string> arguments)
    {
        var psi = new ProcessStartInfo(program) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var arg in arguments)
            psi.ArgumentList.Add(arg);
        using var process = new Process { StartInfo = psi };
        process.Start();
        using var timeout = new CancellationTokenSource(Timeout);
        try
        {
            var stdout = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var stderr = process.StandardError.ReadToEndAsync(timeout.Token);
            await process.WaitForExitAsync(timeout.Token);
            return process.ExitCode == 0 ? await stdout : throw new InvalidOperationException((await stderr).Trim());
        }
        finally
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { /* bereits beendet */ }
        }
    }
}

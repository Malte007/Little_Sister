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
/// </summary>
internal sealed class RecordingStart(RecordingOptions options, ILogger logger)
{
    /// <summary>Kürzeres Stehen fällt nicht auf und kann auch vom ungleichmäßigen Takt der Kamera kommen.</summary>
    internal const double MinSeconds = 0.5;

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    /// <summary>Schneidet das stehende Bild am Anfang weg; ohne Neuberechnung des Videos.</summary>
    /// <returns>Tatsächliche Länge. Klappt etwas nicht, bleiben Datei und Länge, wie sie sind.</returns>
    public async Task<TimeSpan> TrimAsync(string file, TimeSpan duration)
    {
        var trimmed = file + ".trim"; // andere Endung, damit kein Aufräumen die halbfertige Datei als Aufnahme übernimmt
        try
        {
            var packets = await RunAsync(options.FfprobePath,
                ["-v", "error", "-show_entries", "packet=codec_type,dts_time,duration_time", "-of", "csv=p=0", file]);
            var (still, length) = Measure(packets, duration.TotalSeconds);
            if (still > 0)
            {
                await RunAsync(options.FfmpegPath, TrimArguments(file, trimmed, still));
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
    /// Wertet die Pakete aus ("video,Zeit,Dauer" je Zeile): Still = so lange steht das erste Bild (0 = gar nicht),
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

    /// <summary>Erstes Bild bleibt bei 0, alles Weitere rückt um <paramref name="still"/> Sekunden vor; der Ton davor entfällt.</summary>
    internal static IReadOnlyList<string> TrimArguments(string input, string output, double still)
    {
        var s = still.ToString("0.######", CultureInfo.InvariantCulture);
        return
        [
            "-hide_banner", "-loglevel", "error", "-nostdin", "-y", "-i", input, "-map", "0", "-c", "copy",
            "-bsf:v", $"setts=ts='if(N,TS-{s}/TB,TS)'",
            "-bsf:a", $"noise=drop='lt(pts*tb,{s})',setts=ts='TS-{s}/TB'",
            "-f", "mp4", "-movflags", CameraRecorder.Mp4Flags, output,
        ];
    }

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

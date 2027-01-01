using System.Diagnostics;
using System.Runtime.CompilerServices;
using LittleSister.Core.Cameras;
using LittleSister.Infrastructure.Security;
using Microsoft.Extensions.Options;

namespace LittleSister.Infrastructure.Ai;

/// <summary>Liefert Kamerabilder für die KI; austauschbar für Tests.</summary>
public interface IAiFrameSource
{
    /// <summary>Bilder mit <paramref name="framesPerSecond"/>, verkleinert per <paramref name="scaleFilter"/>; endet bei Verbindungsabbruch mit Ausnahme.</summary>
    IAsyncEnumerable<RgbFrame> ReadAsync(Camera camera, int framesPerSecond, string scaleFilter, CancellationToken ct);
}

/// <summary>
/// ffmpeg holt den Substream (oder auf Wunsch den Hauptstream), nimmt nur so viele Bilder pro Sekunde
/// wie eingestellt und gibt sie als PPM aus. Läuft nur, solange die KI gebraucht wird und die Bilderkennung
/// keine passenden Bilder mitliefert (<see cref="AiSharedFrames"/>).
/// </summary>
public sealed class FfmpegAiFrameSource(Live.CameraStreams streams, IOptions<LittleSisterOptions> options) : IAiFrameSource
{
    public async IAsyncEnumerable<RgbFrame> ReadAsync(
        Camera camera, int framesPerSecond, string scaleFilter, [EnumeratorCancellation] CancellationToken ct)
    {
        var psi = new ProcessStartInfo(options.Value.Recording.FfmpegPath)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var arg in BuildArguments(camera, streams.Url(camera, UsesMainStream(camera)), framesPerSecond, scaleFilter))
            psi.ArgumentList.Add(arg);

        using var process = new Process { StartInfo = psi };
        try { process.Start(); }
        catch (System.ComponentModel.Win32Exception ex)
        {
            throw new InvalidOperationException($"ffmpeg nicht gefunden ({psi.FileName}): {ex.Message}", ex);
        }

        string? lastError = null;
        var stderr = Task.Run(async () =>
        {
            while (await process.StandardError.ReadLineAsync(CancellationToken.None) is { } line)
                lastError = StreamUrl.Redact(line);
        }, CancellationToken.None);
        await using var stop = ct.Register(() =>
        {
            try { process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { /* bereits beendet */ }
        });

        try
        {
            var stream = process.StandardOutput.BaseStream;
            while (await PpmReader.ReadAsync(stream, CancellationToken.None) is { } frame)
                yield return frame;
        }
        finally
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { /* bereits beendet */ }
            await process.WaitForExitAsync(CancellationToken.None);
            await stderr;
        }

        ct.ThrowIfCancellationRequested();
        throw new InvalidOperationException($"KI-Bilder beendet: {lastError ?? $"ffmpeg-Exitcode {process.ExitCode}"}");
    }

    /// <summary>Substream, außer der Hauptstream ist gewünscht oder es gibt keinen Substream (Pflichtenheft F07b).</summary>
    internal static string StreamOf(Camera camera) => UsesMainStream(camera) ? camera.MainStreamUrl : camera.SubStreamUrl!;

    internal static bool UsesMainStream(Camera camera) => camera.AiUseMainStream || string.IsNullOrWhiteSpace(camera.SubStreamUrl);

    /// <summary>
    /// Lässt ein Bild durch, sobald seit dem letzten genug Zeit vergangen ist. Anders als der Filter „fps“ wartet
    /// „select“ nicht auf das nächste Bild; „fps“ hielt jedes Bild eine volle Taktlänge zurück (bei 2 Bildern/s bis 0,5 s).
    /// </summary>
    internal static string SelectFilter(int framesPerSecond)
    {
        var rate = Math.Clamp(framesPerSecond, AiDefaults.MinFramesPerSecond, AiDefaults.MaxFramesPerSecond);
        // Etwas kürzer als der Takt, damit Zeitstempel-Schwankungen kein Bild kosten
        var interval = (0.99 / rate).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
        return $"select='isnan(prev_selected_t)+gte(t-prev_selected_t\\,{interval})'";
    }

    internal static IReadOnlyList<string> BuildArguments(Camera camera, string url, int framesPerSecond, string scaleFilter) =>
    [
        "-hide_banner", "-loglevel", "error", "-nostdin",
        "-threads", "1",
        // Nicht puffern: Für die KI zählt nur das neueste Bild
        "-fflags", "nobuffer", "-flags", "low_delay",
        "-rtsp_transport", "tcp",
        "-timeout", "10000000",
        "-i", url,
        "-an", "-sn",
        "-vf", $"{Recording.StreamClock.Filter},{SelectFilter(framesPerSecond)},{scaleFilter}",
        // Bilder nicht auf die Eingangsrate auffüllen, sonst kämen wieder alle Bilder an
        "-fps_mode", "passthrough",
        "-f", "image2pipe", "-c:v", "ppm",
        "pipe:1",
    ];
}

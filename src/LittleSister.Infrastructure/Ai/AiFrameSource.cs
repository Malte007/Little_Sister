using System.Diagnostics;
using System.Runtime.CompilerServices;
using LittleSister.Core.Cameras;
using LittleSister.Infrastructure.Security;
using Microsoft.Extensions.Options;

namespace LittleSister.Infrastructure.Ai;

/// <summary>Liefert Kamerabilder für die KI; austauschbar für Tests.</summary>
public interface IAiFrameSource
{
    /// <summary>Bilder mit der eingestellten Rate, verkleinert per <paramref name="scaleFilter"/>; endet bei Verbindungsabbruch mit Ausnahme.</summary>
    IAsyncEnumerable<RgbFrame> ReadAsync(Camera camera, string scaleFilter, CancellationToken ct);
}

/// <summary>
/// ffmpeg holt den Substream (oder auf Wunsch den Hauptstream), nimmt nur so viele Bilder pro Sekunde
/// wie eingestellt und gibt sie als PPM aus. Läuft nur, solange die KI gebraucht wird.
/// </summary>
public sealed class FfmpegAiFrameSource(CameraCredentialProtector credentials, IOptions<LittleSisterOptions> options) : IAiFrameSource
{
    public async IAsyncEnumerable<RgbFrame> ReadAsync(Camera camera, string scaleFilter, [EnumeratorCancellation] CancellationToken ct)
    {
        var psi = new ProcessStartInfo(options.Value.Recording.FfmpegPath)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var arg in BuildArguments(camera, StreamUrl.WithCredentials(StreamOf(camera), camera.Username,
                     credentials.Unprotect(camera.ProtectedPassword)), scaleFilter))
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
    internal static string StreamOf(Camera camera) =>
        camera.AiUseMainStream || string.IsNullOrWhiteSpace(camera.SubStreamUrl) ? camera.MainStreamUrl : camera.SubStreamUrl;

    internal static IReadOnlyList<string> BuildArguments(Camera camera, string url, string scaleFilter) =>
    [
        "-hide_banner", "-loglevel", "error", "-nostdin",
        "-threads", "1",
        "-rtsp_transport", "tcp",
        "-timeout", "10000000",
        "-i", url,
        "-an", "-sn",
        "-vf", $"fps={Math.Clamp(camera.AiFramesPerSecond, AiDefaults.MinFramesPerSecond, AiDefaults.MaxFramesPerSecond)},{scaleFilter}",
        "-f", "image2pipe", "-c:v", "ppm",
        "pipe:1",
    ];
}

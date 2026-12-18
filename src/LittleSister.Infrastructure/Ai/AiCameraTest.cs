using System.Diagnostics;
using LittleSister.Core.Cameras;
using LittleSister.Infrastructure.Security;
using Microsoft.Extensions.Options;

namespace LittleSister.Infrastructure.Ai;

/// <summary>Ergebnis des Testknopfs: Kamerabild (JPEG), erkannte Objekte und Rechenzeit.</summary>
/// <param name="Milliseconds">Reine Rechenzeit der KI für dieses Bild.</param>
public sealed record AiTestResult(byte[] Jpeg, IReadOnlyList<AiLiveBox> Boxes, double Milliseconds);

/// <summary>Fehler beim Testknopf mit Code für die Oberfläche, z. B. „aiSnapshotFailed“.</summary>
public sealed class AiTestException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

/// <summary>
/// Testknopf (Pflichtenheft F16): holt ein aktuelles Bild der Kamera, lässt die KI darüber laufen und gibt das Bild
/// mit den Rahmen zurück. Ein einziger ffmpeg-Aufruf liefert dasselbe Bild zweimal: verkleinert für die KI und als JPEG
/// zum Anzeigen, damit Rahmen und Bild genau zusammenpassen.
/// </summary>
public sealed class AiCameraTest(IObjectDetector detector, CameraCredentialProtector credentials, IOptions<LittleSisterOptions> options)
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);

    public async Task<AiTestResult> RunAsync(Camera camera, CancellationToken ct)
    {
        if (!detector.IsReady)
            throw new AiTestException(detector.UnavailableReason ?? "aiUnavailable", "KI nicht bereit");

        var jpegPath = Path.Combine(Path.GetTempPath(), $"little-sister-ai-test-{Guid.NewGuid():N}.jpg");
        try
        {
            var url = StreamUrl.WithCredentials(FfmpegAiFrameSource.StreamOf(camera), camera.Username, credentials.Unprotect(camera.ProtectedPassword));
            var frame = await GrabAsync(BuildArguments(url, detector.ScaleFilter, jpegPath), ct);
            var watch = Stopwatch.StartNew();
            IReadOnlyList<Detection> detections;
            try { detections = await detector.DetectAsync(frame, AiDefaults.MinConfidence(camera.AiSensitivity), ct); }
            catch (KServeException ex) { throw new AiTestException(ex.Code, ex.Message); }
            watch.Stop();
            var jpeg = await File.ReadAllBytesAsync(jpegPath, ct);
            return new AiTestResult(jpeg, new AiTrigger(camera).Boxes(detections), watch.Elapsed.TotalMilliseconds);
        }
        finally
        {
            try { File.Delete(jpegPath); }
            catch (IOException) { /* Aufräumen ist nicht wichtig genug für einen Fehler */ }
        }
    }

    /// <summary>Startet ffmpeg und liest das eine Bild für die KI; das JPEG schreibt ffmpeg selbst.</summary>
    private async Task<RgbFrame> GrabAsync(IReadOnlyList<string> arguments, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(options.Value.Recording.FfmpegPath)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var arg in arguments)
            psi.ArgumentList.Add(arg);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(Timeout);
        using var process = new Process { StartInfo = psi };
        try { process.Start(); }
        catch (System.ComponentModel.Win32Exception ex)
        {
            throw new AiTestException("aiSnapshotFailed", $"ffmpeg nicht gefunden: {ex.Message}");
        }
        var stderr = process.StandardError.ReadToEndAsync(CancellationToken.None);
        await using var kill = timeout.Token.Register(() =>
        {
            try { process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { /* bereits beendet */ }
        });
        var frame = await PpmReader.ReadAsync(process.StandardOutput.BaseStream, CancellationToken.None);
        await process.WaitForExitAsync(CancellationToken.None);
        ct.ThrowIfCancellationRequested();
        if (frame is null || process.ExitCode != 0)
        {
            var error = StreamUrl.Redact((await stderr).Trim().Split('\n').LastOrDefault() ?? "");
            throw new AiTestException("aiSnapshotFailed", timeout.IsCancellationRequested ? "Zeitüberschreitung" : error);
        }
        return frame;
    }

    /// <summary>Ein Bild, zweimal ausgegeben: verkleinert als PPM für die KI und als JPEG (höchstens 1280 breit) zum Anzeigen.</summary>
    internal static IReadOnlyList<string> BuildArguments(string url, string scaleFilter, string jpegPath) =>
    [
        "-hide_banner", "-loglevel", "error", "-nostdin",
        "-rtsp_transport", "tcp",
        "-timeout", "10000000",
        "-i", url,
        "-an", "-sn",
        "-filter_complex", $"[0:v]split=2[a][b];[a]{scaleFilter}[ai];[b]scale='min(1280,iw)':-2[view]",
        "-map", "[ai]", "-frames:v", "1", "-f", "image2pipe", "-c:v", "ppm", "pipe:1",
        "-map", "[view]", "-frames:v", "1", "-q:v", "4", "-update", "1", "-y", jpegPath,
    ];
}

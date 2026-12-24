using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using LittleSister.Core.Cameras;
using LittleSister.Infrastructure.Ai;
using LittleSister.Infrastructure.Live;
using LittleSister.Infrastructure.Recording;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace LittleSister.Infrastructure.Mail;

/// <summary>
/// Foto für die Mail, möglichst ohne Mehrarbeit für Server und Kamera: bei KI-Kameras das schon geprüfte Bild,
/// sonst ein Standbild aus dem Substream über go2rtc. ffmpeg läuft höchstens kurz für dieses eine Bild.
/// </summary>
public sealed class MailPhoto(
    Go2rtcClient go2rtc, LiveStatus live, CameraStreams streams, StreamProbe probe, IOptions<LittleSisterOptions> options, ILogger<MailPhoto> logger)
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    /// <summary>Größere Standbilder (Kamera ohne Substream) werden für die Mail verkleinert.</summary>
    private const int MaxBytes = 600_000, MaxSide = 1280;

    // Seitenverhältnis je Kamera und Stream; die KI-Bilder sind auf ein Quadrat gezogen
    private readonly ConcurrentDictionary<(Guid, string), double> aspects = new();

    /// <summary>JPEG oder null, wenn es gerade kein Bild gibt; die Mail geht dann ohne Foto raus.</summary>
    public async Task<byte[]?> CreateAsync(Camera camera, AiMatch? match, bool drawBoxes, CancellationToken ct)
    {
        try
        {
            if (match is not null)
                return await RunAsync(FrameArguments(match, await AspectAsync(camera, match.Frame, ct), camera.Rotation, drawBoxes), match.Frame.Pixels, ct);
            if (!live.Current.Available)
                return null;
            var frame = await go2rtc.GetFrameAsync(LiveStreams.Name(camera.Id), ct);
            return frame is null || camera.Rotation == 0 && frame.Length <= MaxBytes
                ? frame
                : await RunAsync(SnapshotArguments(camera.Rotation), frame, ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning("Foto von {Camera} für die Mail fehlgeschlagen: {Error}", camera.Name, StreamUrl.Redact(ex.Message));
            return null;
        }
    }

    /// <summary>Breite durch Höhe des Kamerabilds; einmal je Kamera und Stream abgefragt.</summary>
    private async Task<double> AspectAsync(Camera camera, RgbFrame frame, CancellationToken ct)
    {
        // Nicht quadratisch: Das Modell hat das Seitenverhältnis erhalten
        if (frame.Width != frame.Height)
            return (double)frame.Width / frame.Height;
        var main = FfmpegAiFrameSource.UsesMainStream(camera);
        var key = (camera.Id, main ? camera.MainStreamUrl : camera.SubStreamUrl!);
        if (aspects.TryGetValue(key, out var known))
            return known;
        var result = await probe.ProbeAsync(streams.Url(camera, main), null, null, ct);
        if (result is not { Success: true, Width: > 0, Height: > 0 })
            return 16.0 / 9; // Übliches Kameraformat; beim nächsten Mal erneut fragen
        return aspects[key] = (double)result.Width / result.Height;
    }

    /// <summary>Rohbild der KI entzerren, auf Wunsch Rahmen zeichnen, drehen und als JPEG ausgeben.</summary>
    internal static IReadOnlyList<string> FrameArguments(AiMatch match, double aspect, int rotation, bool drawBoxes)
    {
        var frame = match.Frame;
        var side = Math.Max(frame.Width, frame.Height);
        var (w, h) = aspect >= 1 ? (side, Even(side / aspect)) : (Even(side * aspect), side);
        var filters = new List<string> { $"scale={w}:{h}" };
        if (drawBoxes)
            filters.AddRange(match.Boxes.Where(b => b.Counts).Select(b =>
                $"drawbox=x={Px(b.X * w)}:y={Px(b.Y * h)}:w={Px(b.Width * w)}:h={Px(b.Height * h)}:color=0x7aa2ff:t=3"));
        return Arguments(["-f", "rawvideo", "-pix_fmt", "rgb24", "-video_size", $"{frame.Width}x{frame.Height}"], filters, rotation);

        static int Even(double value) => Math.Max(2, (int)Math.Round(value / 2) * 2);
        static string Px(double value) => ((int)Math.Round(value)).ToString(CultureInfo.InvariantCulture);
    }

    internal static IReadOnlyList<string> SnapshotArguments(int rotation) =>
        Arguments(["-f", "image2pipe", "-c:v", "mjpeg"],
            [$"scale='min({MaxSide},iw)':'min({MaxSide},ih)':force_original_aspect_ratio=decrease:force_divisible_by=2"], rotation);

    private static IReadOnlyList<string> Arguments(IReadOnlyList<string> input, List<string> filters, int rotation)
    {
        // Drehung wie in der Oberfläche, im Uhrzeigersinn
        if (rotation switch { 90 => "transpose=clock", 180 => "hflip,vflip", 270 => "transpose=cclock", _ => null } is { } turn)
            filters.Add(turn);
        return
        [
            "-hide_banner", "-loglevel", "error", "-threads", "1", .. input, "-i", "pipe:0",
            "-frames:v", "1", "-vf", string.Join(',', filters), "-f", "image2", "-c:v", "mjpeg", "-q:v", "4", "pipe:1",
        ];
    }

    private async Task<byte[]> RunAsync(IReadOnlyList<string> arguments, byte[] input, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(options.Value.Recording.FfmpegPath)
        {
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
        };
        foreach (var arg in arguments)
            psi.ArgumentList.Add(arg);
        using var process = new Process { StartInfo = psi };
        process.Start();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(Timeout);
        try
        {
            using var image = new MemoryStream();
            var stdout = process.StandardOutput.BaseStream.CopyToAsync(image, timeout.Token);
            var stderr = process.StandardError.ReadToEndAsync(timeout.Token);
            try
            {
                await process.StandardInput.BaseStream.WriteAsync(input, timeout.Token);
                process.StandardInput.Close();
            }
            catch (IOException) { /* ffmpeg hat vorher aufgegeben; der Grund steht in stderr */ }
            await Task.WhenAll(stdout, process.WaitForExitAsync(timeout.Token));
            return process.ExitCode == 0 && image.Length > 0 ? image.ToArray() : throw new InvalidOperationException($"ffmpeg: {(await stderr).Trim()}");
        }
        finally
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { /* bereits beendet */ }
        }
    }
}

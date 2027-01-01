using System.Diagnostics;
using System.Runtime.CompilerServices;
using LittleSister.Core.Cameras;
using LittleSister.Infrastructure.Security;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace LittleSister.Infrastructure.Events;

/// <summary>Liefert die ffmpeg-Eingabe für die Bilderkennung (austauschbar für Tests).</summary>
public interface IMotionInputFactory
{
    IReadOnlyList<string> CreateInputArguments(Camera camera);
}

/// <summary>Standard: der kleine Substream per RTSP über TCP, ersatzweise der Hauptstream; direkt oder über go2rtc.</summary>
public sealed class RtspMotionInputFactory(Live.CameraStreams streams) : IMotionInputFactory
{
    public IReadOnlyList<string> CreateInputArguments(Camera camera) =>
    [
        "-rtsp_transport", "tcp",
        "-timeout", "10000000",
        "-i", streams.Url(camera, main: false),
    ];
}

/// <summary>
/// Bewegung aus dem Bild: ffmpeg dekodiert den Substream und liefert winzige Graustufenbilder,
/// <see cref="MotionDetector"/> vergleicht sie. Die CPU-Last steckt fast ganz im Dekodieren.
/// Bei Kameras mit KI-Erkennung liefert derselbe ffmpeg-Lauf auch die Bilder für die KI (<see cref="Ai.AiSharedFrames"/>).
/// </summary>
public sealed class VideoMotionSource(
    IMotionInputFactory input, IOptions<LittleSisterOptions> options, ILogger<VideoMotionSource> logger,
    Ai.AiSharedFrames? shared = null) : IMotionSource
{
    /// <summary>Größe und Rate der Analysebilder; genügt für Personen und Fahrzeuge.</summary>
    public const int Width = 80, Height = 60, FramesPerSecond = 5;

    public async IAsyncEnumerable<bool> WatchAsync(Camera camera, [EnumeratorCancellation] CancellationToken ct)
    {
        // Ein Lauf endet ohne Fehler nur, wenn die KI ein anderes Bildformat braucht: dann mit diesem neu starten
        while (true)
        {
            await foreach (var motion in RunAsync(camera, shared?.FilterFor(camera), ct))
                yield return motion;
        }
    }

    private async IAsyncEnumerable<bool> RunAsync(Camera camera, string? aiFilter, [EnumeratorCancellation] CancellationToken ct)
    {
        var psi = new ProcessStartInfo(options.Value.Recording.FfmpegPath)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var arg in BuildArguments(input.CreateInputArguments(camera), aiFilter))
            psi.ArgumentList.Add(arg);

        using var process = new Process { StartInfo = psi };
        try
        {
            process.Start();
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            throw new InvalidOperationException($"ffmpeg nicht gefunden ({psi.FileName}): {ex.Message}", ex);
        }

        using var tap = aiFilter is null ? null : shared!.Open(camera, aiFilter);
        string? lastError = null;
        var stderr = Task.Run(async () =>
        {
            while (await process.StandardError.ReadLineAsync(CancellationToken.None) is { } line)
                lastError = StreamUrl.Redact(line); // ohne Passwort aus der Eingabeadresse
        }, CancellationToken.None);

        await using var stop = ct.Register(() =>
        {
            try { process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { /* bereits beendet */ }
        });

        try
        {
            var detector = new MotionDetector(camera.MotionSensitivity, FramesPerSecond, MotionZones.ToMask(camera.MotionZones, Width, Height));
            var frame = new byte[Width * Height];
            var stream = process.StandardOutput.BaseStream;
            var first = true;
            byte[]? combined = null;
            while (true)
            {
                if (tap is null)
                {
                    if (!await ReadFrameAsync(stream, frame))
                        break;
                }
                else
                {
                    if (await Ai.PpmReader.ReadAsync(stream, CancellationToken.None, combined) is not { } both)
                        break;
                    combined = both.Pixels;
                    Split(both, frame, tap);
                }
                if (shared?.FilterFor(camera) is { } wanted && wanted != aiFilter)
                {
                    logger.LogDebug("Bilderkennung {Camera}: neu starten, um Bilder für die KI mitzuliefern", camera.Name);
                    yield break;
                }
                var changed = detector.Process(frame);
                if (first)
                {
                    // Erstes Bild: Verbindung steht, Ausgangszustand melden
                    first = false;
                    logger.LogDebug("Bilderkennung {Camera} gestartet", camera.Name);
                    yield return false;
                }
                else if (changed is { } active)
                {
                    logger.LogDebug("Bilderkennung {Camera}: {Change:P1} verändert", camera.Name, detector.LastChange);
                    yield return active;
                }
            }
        }
        finally
        {
            try
            {
                if (!process.HasExited)
                    process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException) { /* bereits beendet */ }
            await process.WaitForExitAsync(CancellationToken.None);
            await stderr;
        }

        ct.ThrowIfCancellationRequested();
        throw new InvalidOperationException($"Bilderkennung beendet: {lastError ?? $"ffmpeg-Exitcode {process.ExitCode}"}");
    }

    /// <summary>Liest genau ein Bild; false am Ende des Streams.</summary>
    private static async Task<bool> ReadFrameAsync(Stream stream, byte[] frame)
    {
        try
        {
            await stream.ReadExactlyAsync(frame);
            return true;
        }
        catch (EndOfStreamException)
        {
            return false;
        }
    }

    /// <summary>Gemeinsames Bild trennen: oben das KI-Bild, darunter links das Graustufenbild der Bilderkennung.</summary>
    private static void Split(Ai.RgbFrame both, byte[] gray, Ai.AiSharedFrames.Tap tap)
    {
        var row = both.Width * 3;
        var aiHeight = both.Height - Height;
        for (var y = 0; y < Height; y++)
            for (var x = 0; x < Width; x++)
                gray[y * Width + x] = both.Pixels[(aiHeight + y) * row + x * 3];
        tap.Publish(both.Width, aiHeight, both.Pixels.AsSpan(0, aiHeight * row));
    }

    /// <summary>
    /// Nur ein Dekoder-Thread, kein Ton; Bildrate reduzieren, verkleinern (Mittelwert, glättet Rauschen)
    /// und als rohe Graustufen ausgeben: ein Byte je Pixel. Mit <paramref name="aiFilter"/> steht das Graustufenbild
    /// unter dem KI-Bild (ein PPM je Bild): .NET kann von einem Prozess nur eine Bildausgabe lesen.
    /// </summary>
    internal static IReadOnlyList<string> BuildArguments(IReadOnlyList<string> inputArguments, string? aiFilter = null) =>
    [
        "-hide_banner", "-loglevel", "error", "-nostdin",
        "-threads", "1",
        .. inputArguments,
        "-an", "-sn",
        .. aiFilter is null
            ? (string[])["-vf", $"{Recording.StreamClock.Filter},fps={FramesPerSecond},{GrayFilter}", "-f", "rawvideo", "-pix_fmt", "gray"]
            :
            [
                "-vf", $"{Recording.StreamClock.Filter},fps={FramesPerSecond},split[a][b];[a]{aiFilter},format=rgb24,pad=iw:ih+{Height}[ki];"
                    + $"[b]{GrayFilter},format=rgb24[grau];[ki][grau]overlay=0:H-h:format=rgb,format=rgb24",
                "-f", "image2pipe", "-c:v", "ppm",
            ],
        "pipe:1",
    ];

    private static readonly string GrayFilter = $"scale={Width}:{Height}:flags=area,format=gray";
}

/// <summary>Wählt je Kamera die Quelle: Bilderkennung, ONVIF-Ereignisse der Kamera oder KI-Erkennung.</summary>
public sealed class CameraMotionSource(VideoMotionSource video, OnvifMotionSource onvif, Ai.AiMotionSource ai) : IMotionSource
{
    public IAsyncEnumerable<bool> WatchAsync(Camera camera, CancellationToken ct) => camera.MotionDetection switch
    {
        MotionDetection.Onvif => onvif.WatchAsync(camera, ct),
        MotionDetection.Ai => ai.WatchAsync(camera, ct),
        _ => video.WatchAsync(camera, ct),
    };
}

using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using LittleSister.Core.Cameras;
using LittleSister.Infrastructure.Events;

namespace LittleSister.Infrastructure.Ai;

/// <summary>
/// Gibt der KI die Bilder, welche die Bilderkennung (<see cref="VideoMotionSource"/>) ohnehin dauernd dekodiert. Die KI
/// beginnt so sofort mit dem Bild, das die Bewegung ausgelöst hat; ein eigener Stream müsste erst aufs nächste
/// Vollbild warten. Passen diese Bilder nicht (Hauptstream gewünscht, höhere Bildrate), liefert <paramref name="own"/>;
/// ebenso für die Einzelansicht, denn die Bilder hier kommen etwas später und die Rahmen liefen dem Live-Bild nach.
/// </summary>
public sealed class AiSharedFrames(IObjectDetector detector, FfmpegAiFrameSource own, AiLiveDetections live) : IAiFrameSource
{
    /// <summary>So viel später kommen die Bilder an: Der Filter „fps“ hält jedes etwa einen Takt zurück.</summary>
    private static readonly TimeSpan Delay = TimeSpan.FromSeconds(1.0 / VideoMotionSource.FramesPerSecond);

    private readonly ConcurrentDictionary<Guid, Tap> taps = new();

    /// <summary>Filter, mit dem die Bilderkennung KI-Bilder mitliefern soll; null = gerade nicht nötig oder nicht möglich.</summary>
    public string? FilterFor(Camera camera) =>
        camera.MotionDetection == MotionDetection.Ai && SameStream(camera)
        && camera.AiFramesPerSecond <= VideoMotionSource.FramesPerSecond && detector.IsReady
            ? detector.ScaleFilter
            : null;

    /// <summary>Die Bilderkennung liest den Substream, ersatzweise den Hauptstream; nur dann sind es dieselben Bilder.</summary>
    internal static bool SameStream(Camera camera) => !camera.AiUseMainStream || string.IsNullOrWhiteSpace(camera.SubStreamUrl);

    /// <summary>Meldet die Bilderkennung als Lieferant an, bis das Ergebnis verworfen wird.</summary>
    public Tap Open(Camera camera, string scaleFilter)
    {
        var tap = new Tap(scaleFilter, t => taps.TryRemove(new(camera.Id, t)));
        taps[camera.Id] = tap;
        return tap;
    }

    public async IAsyncEnumerable<RgbFrame> ReadAsync(
        Camera camera, int framesPerSecond, string scaleFilter, [EnumeratorCancellation] CancellationToken ct)
    {
        if (framesPerSecond <= VideoMotionSource.FramesPerSecond && SameStream(camera) && !live.IsFocused(camera.Id)
            && taps.TryGetValue(camera.Id, out var tap) && tap.ScaleFilter == scaleFilter)
        {
            await foreach (var frame in tap.ReadAsync(framesPerSecond, ct))
                yield return frame;
        }
        // Kein Lieferant oder er endete (z. B. Modellwechsel): eigener Stream
        await foreach (var frame in own.ReadAsync(camera, framesPerSecond, scaleFilter, ct))
            yield return frame;
    }

    /// <summary>Hält nur das neueste Bild einer Kamera; kopiert wird für die KI erst, wenn sie eines braucht.</summary>
    public sealed class Tap(string scaleFilter, Action<Tap> closed) : IDisposable
    {
        private readonly Lock sync = new();
        private TaskCompletionSource changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private byte[] pixels = [];
        private int width, height;
        private long version;
        private bool isClosed;

        public string ScaleFilter => scaleFilter;

        public void Publish(int frameWidth, int frameHeight, ReadOnlySpan<byte> rgb)
        {
            lock (sync)
            {
                if (pixels.Length != rgb.Length)
                    pixels = new byte[rgb.Length];
                rgb.CopyTo(pixels);
                (width, height) = (frameWidth, frameHeight);
                version++;
                Wake();
            }
        }

        /// <summary>Beginnt mit dem neuesten vorhandenen Bild; endet, wenn der Lieferant endet.</summary>
        internal async IAsyncEnumerable<RgbFrame> ReadAsync(int framesPerSecond, [EnumeratorCancellation] CancellationToken ct)
        {
            var interval = TimeSpan.FromSeconds(1.0 / Math.Max(framesPerSecond, 1));
            // Halber Takt der Bilderkennung als Spielraum, damit Schwankungen kein Bild kosten
            var tolerance = TimeSpan.FromSeconds(0.5 / VideoMotionSource.FramesPerSecond);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var due = TimeSpan.Zero;
            long seen = 0;
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                RgbFrame? frame = null;
                Task next;
                lock (sync)
                {
                    if (isClosed)
                        yield break;
                    if (version != seen && clock.Elapsed >= due - tolerance)
                        frame = new RgbFrame(width, height, pixels.ToArray()) { Delay = Delay };
                    seen = version;
                    next = changed.Task;
                }
                if (frame is null)
                {
                    await next.WaitAsync(ct);
                    continue;
                }
                // Am Sollzeitpunkt weiterrechnen, damit die Rate im Mittel stimmt; nach einer Pause nichts nachholen
                due = due + interval > clock.Elapsed ? due + interval : clock.Elapsed + interval;
                yield return frame;
            }
        }

        public void Dispose()
        {
            closed(this);
            lock (sync)
            {
                isClosed = true;
                Wake();
            }
        }

        private void Wake()
        {
            var waiting = changed;
            changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
            waiting.TrySetResult();
        }
    }
}

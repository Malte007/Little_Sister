using System.Runtime.CompilerServices;
using System.Threading.Channels;
using LittleSister.Core.Cameras;
using LittleSister.Infrastructure.Events;
using LittleSister.Infrastructure.Recording;
using Microsoft.Extensions.Logging;

namespace LittleSister.Infrastructure.Ai;

/// <summary>
/// Erkennungsart „KI-Erkennung“: Die vorhandene Bilderkennung (<paramref name="prefilter"/>) dient als Vorfilter. Nur während einer Bewegung
/// holt ffmpeg Bilder für die KI; „Bewegung“ meldet diese Quelle erst, wenn ein gewähltes Objekt im
/// Erkennungsbereich ist, und beendet sie 5 s nach der letzten passenden Erkennung (Pflichtenheft F07–F09).
/// Ist die KI nicht verfügbar, gilt jede Bewegung (Rückfall, F11) und der Status zeigt eine Warnung.
/// Solange jemand das Live-Bild ansieht, prüft die KI auch ohne Bewegung und meldet die Rahmen (F12); auslösen
/// kann ein Objekt aber nur während einer Bewegung, damit z. B. ein geparktes Auto keine Daueraufnahme startet.
/// </summary>
public sealed class AiMotionSource(
    IMotionSource prefilter, IObjectDetector detector, IAiFrameSource frames, CameraStatusRegistry statuses,
    AiLiveDetections live, AiDetectionRecorder recorder, AiMatches matches, TimeProvider time, ILogger<AiMotionSource> logger) : IMotionSource
{
    /// <summary>So lange nach der letzten passenden Erkennung gilt das Objekt noch als da.</summary>
    public static readonly TimeSpan Hold = TimeSpan.FromSeconds(5);

    /// <summary>So lange läuft die Bildquelle nach dem Ende der Bewegung weiter (spart ffmpeg-Neustarts).</summary>
    public static readonly TimeSpan Linger = TimeSpan.FromSeconds(10);

    /// <summary>Wartezeit, bevor eine abgebrochene Bildquelle neu gestartet wird.</summary>
    public static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(5);

    // Für die innere Klasse Run (Parameter des primären Konstruktors sind dort nicht sichtbar)
    private IObjectDetector Detector => detector;
    private IAiFrameSource Frames => frames;
    private CameraStatusRegistry Statuses => statuses;
    private AiLiveDetections Live => live;
    private AiDetectionRecorder Recorder => recorder;
    private AiMatches Matches => matches;
    private TimeProvider Time => time;
    private ILogger Logger => logger;

    private abstract record Signal;
    private sealed record MotionSignal(bool Active) : Signal;
    /// <summary>Bild von ffmpeg; At = Aufnahmezeit (Ankunft minus bekannte Verzögerung), damit gespeicherte Rahmen nicht um die Rechenzeit der KI zu spät liegen.</summary>
    private sealed record FrameSignal(RgbFrame Frame, DateTimeOffset At) : Signal;
    private sealed record FramesEnded(int Generation, Exception? Error) : Signal;
    private sealed record PrefilterFailed(Exception Error) : Signal;
    private sealed record Tick : Signal;

    public async IAsyncEnumerable<bool> WatchAsync(Camera camera, [EnumeratorCancellation] CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var channel = Channel.CreateUnbounded<Signal>(new UnboundedChannelOptions { SingleReader = true });
        var run = new Run(camera, this, channel.Writer, cts.Token);
        // Öffnet oder schließt jemand das Live-Bild, sofort neu entscheiden, ob Bilder gebraucht werden
        void OnWatchers(Guid id)
        {
            if (id == camera.Id)
                channel.Writer.TryWrite(new Tick());
        }
        live.WatchersChanged += OnWatchers;

        var motionTask = Task.Run(async () =>
        {
            try
            {
                await foreach (var motion in prefilter.WatchAsync(camera, cts.Token))
                    channel.Writer.TryWrite(new MotionSignal(motion));
                // Endet der Vorfilter ohne Fehler, muss die Überwachung trotzdem neu aufgebaut werden
                channel.Writer.TryWrite(new PrefilterFailed(new InvalidOperationException("Bilderkennung beendet")));
            }
            catch (OperationCanceledException) when (cts.IsCancellationRequested) { }
            catch (Exception ex) { channel.Writer.TryWrite(new PrefilterFailed(ex)); }
        }, CancellationToken.None);
        var tickTask = Task.Run(async () =>
        {
            try
            {
                while (!cts.IsCancellationRequested)
                {
                    await Task.Delay(TimeSpan.FromSeconds(1), time, cts.Token);
                    channel.Writer.TryWrite(new Tick());
                }
            }
            catch (OperationCanceledException) { }
        }, CancellationToken.None);

        try
        {
            await foreach (var signal in channel.Reader.ReadAllAsync(ct))
            {
                if (signal is PrefilterFailed failed)
                    throw failed.Error is OperationCanceledException ? new InvalidOperationException("Bilderkennung beendet") : failed.Error;
                if (await run.HandleAsync(signal) is { } state)
                    yield return state;
            }
        }
        finally
        {
            live.WatchersChanged -= OnWatchers;
            await cts.CancelAsync();
            await run.StopFramesAsync();
            await Task.WhenAll(motionTask, tickTask);
            statuses.Update(camera.Id, s => s with { AiError = null, AiObject = null });
        }
    }

    /// <summary>Zustand einer laufenden Überwachung; alle Signale kommen nacheinander über einen Kanal.</summary>
    private sealed class Run(Camera camera, AiMotionSource owner, ChannelWriter<Signal> writer, CancellationToken ct)
    {
        private readonly AiTrigger trigger = new(camera);
        private readonly float minConfidence = AiDefaults.MinConfidence(camera.AiSensitivity);
        private bool started, motion, active, failed;
        private DateTimeOffset lastMatch = DateTimeOffset.MinValue, motionEnded = DateTimeOffset.MinValue, retryAt = DateTimeOffset.MinValue;
        private CancellationTokenSource? framesCts;
        private Task? framesTask;
        private int framePending, generation, framesRate;
        private string? lastError;

        private DateTimeOffset Now => owner.Time.GetUtcNow();

        /// <summary>Rückfall: ohne bereite KI zählt jede Bewegung.</summary>
        private bool Fallback => !owner.Detector.IsReady || failed;

        /// <summary>Verarbeitet ein Signal; liefert den neuen Zustand, wenn er sich ändert (bzw. den ersten).</summary>
        public async Task<bool?> HandleAsync(Signal signal)
        {
            switch (signal)
            {
                case MotionSignal m:
                    // Nur ein echtes Ende zählt (nicht der Ausgangszustand „keine Bewegung“)
                    if (motion && !m.Active)
                        motionEnded = Now;
                    motion = m.Active;
                    break;
                case FrameSignal f:
                    Interlocked.Exchange(ref framePending, 0);
                    await DetectAsync(f.Frame, f.At);
                    break;
                case FramesEnded e when e.Generation == generation:
                    framesTask = null;
                    framesCts?.Dispose();
                    framesCts = null;
                    if (e.Error is not null)
                    {
                        Fail("aiStreamFailed", e.Error);
                        retryAt = Now + RetryDelay;
                    }
                    break;
            }

            await ManageFramesAsync();

            bool? result = null;
            if (!started)
            {
                // Erst wenn der Vorfilter verbunden ist, steht der Ausgangszustand fest
                if (signal is MotionSignal)
                {
                    started = true;
                    active = Desired();
                    result = active;
                }
            }
            else if (Desired() != active)
            {
                active = !active;
                result = active;
            }
            ReportStatus();
            return result;
        }

        private bool Desired() => Fallback ? motion : Now - lastMatch <= Hold;

        /// <summary>Während einer Bewegung und kurz danach darf ein Objekt auslösen bzw. die Aufnahme verlängern.</summary>
        private bool MotionWindow => motion || Now - motionEnded < Linger;

        private async Task DetectAsync(RgbFrame frame, DateTimeOffset at)
        {
            if (!owner.Detector.IsReady)
                return;
            try
            {
                var detections = await owner.Detector.DetectAsync(frame, minConfidence, ct);
                failed = false;
                var watched = owner.Live.IsWatched(camera.Id);
                var relevant = MotionWindow || active;
                if (watched || relevant)
                {
                    var checkedFrame = new AiLiveFrame(at, trigger.Boxes(detections));
                    if (watched)
                        owner.Live.Publish(camera.Id, checkedFrame);
                    // Für die Wiedergabe nur speichern, wenn gerade aufgenommen werden kann (Bewegung oder Objekt), nicht fürs Live-Bild allein
                    if (relevant)
                    {
                        owner.Recorder.Add(camera.Id, checkedFrame);
                        owner.Matches.SetLatest(camera.Id, new AiMatch(frame, checkedFrame.Boxes, at));
                    }
                }
                if (MotionWindow && trigger.FirstMatch(detections) is { } match)
                {
                    if (Now - lastMatch > Hold)
                    {
                        owner.Logger.LogDebug("KI {Camera}: {Label} {Confidence:P0}", camera.Name, match.Label, match.Confidence);
                        owner.Matches.Set(camera.Id, new AiMatch(frame, trigger.Boxes(detections), Now));
                    }
                    lastMatch = Now;
                    owner.Statuses.Update(camera.Id, s => s with { AiObject = match.Label });
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
            catch (Exception ex)
            {
                Fail("aiFailed", ex);
            }
        }

        private void Fail(string code, Exception ex)
        {
            if (!failed || lastError != code)
                owner.Logger.LogWarning("KI für {Camera} gestört ({Code}), es gilt jede Bewegung: {Error}", camera.Name, code, StreamUrl.Redact(ex.Message));
            failed = true;
            lastError = code;
        }

        /// <summary>Bildquelle läuft, solange Bewegung oder ein Objekt da ist, kurz danach und solange jemand die Einzelansicht offen hat.</summary>
        private async Task ManageFramesAsync()
        {
            // Nur die Einzelansicht hält die KI dauernd am Laufen; die Übersicht bekommt Rahmen nur, wenn sie ohnehin läuft
            var focused = owner.Live.IsFocused(camera.Id);
            var needed = owner.Detector.IsReady && (MotionWindow || active || focused);
            // In der Einzelansicht mehr Bilder, damit die Rahmen dem Bild folgen; ändert sich die Rate, ffmpeg neu starten
            var rate = focused ? Math.Max(camera.AiFramesPerSecond, AiDefaults.LiveFramesPerSecond) : camera.AiFramesPerSecond;
            if (needed && framesTask is not null && rate != framesRate)
                await StopFramesAsync();
            if (needed && framesTask is null && Now >= retryAt)
            {
                var filter = owner.Detector.ScaleFilter;
                var current = ++generation;
                framesRate = rate;
                framesCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                var token = framesCts.Token;
                framesTask = Task.Run(async () =>
                {
                    Exception? error = null;
                    try
                    {
                        await foreach (var frame in owner.Frames.ReadAsync(camera, rate, filter, token))
                        {
                            // Ist die KI noch mit dem letzten Bild beschäftigt, wird dieses verworfen
                            if (Interlocked.Exchange(ref framePending, 1) == 0)
                                writer.TryWrite(new FrameSignal(frame, owner.Time.GetUtcNow() - frame.Delay));
                        }
                    }
                    catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
                    catch (Exception ex) { error = ex; }
                    writer.TryWrite(new FramesEnded(current, error ?? new InvalidOperationException("Bildquelle beendet")));
                }, CancellationToken.None);
            }
            else if (!needed && framesTask is not null)
                await StopFramesAsync();
        }

        public async Task StopFramesAsync()
        {
            if (framesTask is null)
                return;
            await framesCts!.CancelAsync();
            await framesTask;
            framesCts.Dispose();
            framesTask = null;
            framesCts = null;
            Interlocked.Exchange(ref framePending, 0);
        }

        private void ReportStatus()
        {
            var error = !owner.Detector.IsReady ? owner.Detector.UnavailableReason ?? "aiUnavailable" : failed ? lastError : null;
            var detected = active && !Fallback;
            owner.Statuses.Update(camera.Id, s => s with { AiError = error, AiObject = detected ? s.AiObject : null });
        }
    }
}

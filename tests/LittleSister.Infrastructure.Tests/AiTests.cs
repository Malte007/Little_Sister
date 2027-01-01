using System.Diagnostics;
using System.Runtime.CompilerServices;
using LittleSister.Core.Cameras;
using LittleSister.Infrastructure.Ai;
using LittleSister.Infrastructure.Events;
using LittleSister.Infrastructure.Recording;
using Microsoft.Extensions.Logging.Abstractions;

namespace LittleSister.Infrastructure.Tests;

/// <summary>Auswertung der Modellfamilien, Auslöse-Regeln und Ablauf der KI-Erkennung.</summary>
public class AiTests
{
    [Fact]
    public void GpuAccess_OhneGeraeteordner_KeinKnoten()
    {
        var access = GpuAccess.Check(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")));
        Assert.Null(access.Node);
        Assert.False(access.Accessible);
    }

    [Fact]
    public void GpuAccess_LesbarerKnoten_ZugriffUndGruppe()
    {
        if (!OperatingSystem.IsLinux())
            return;
        var dir = Directory.CreateTempSubdirectory().FullName;
        try
        {
            File.WriteAllText(Path.Combine(dir, "renderD128"), "");
            var access = GpuAccess.Check(dir);
            Assert.Equal(Path.Combine(dir, "renderD128"), access.Node);
            Assert.True(access.Accessible);
            Assert.NotNull(access.GroupId);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    private static RgbFrame Frame(int w, int h) => new(w, h, new byte[w * h * 3]);

    private static ModelSignature Sig(long[] input, params (string Name, long[] Shape)[] outputs) =>
        new([new TensorInfo("in", input)], [.. outputs.Select(o => new TensorInfo(o.Name, o.Shape))]);

    [Fact]
    public void Familie_WirdAnEinUndAusgaengenErkannt()
    {
        Assert.Equal(ModelFamily.DFine, ModelAdapter.Detect(Sig([-1, 3, -1, -1], ("logits", [1, 300, 80]), ("pred_boxes", [1, 300, 4]))));
        Assert.Equal(ModelFamily.Yolox, ModelAdapter.Detect(Sig([1, 3, 640, 640], ("output", [1, 8400, 85]))));
        Assert.Null(ModelAdapter.Detect(Sig([1, 3, 640, 640], ("a", [1, 10]))));
        Assert.Equal(80, ModelAdapter.ClassCount(ModelFamily.Yolox, Sig([1, 3, 640, 640], ("output", [1, 8400, 85]))));
    }

    [Fact]
    public void DFine_RechnetMittelpunktInEckeUmUndFiltertNachSicherheit()
    {
        const int queries = 3, classes = 80;
        var logits = Enumerable.Repeat(-10f, queries * classes).ToArray();
        logits[0 * classes + 0] = 3f;   // Anfrage 0: Person, sigmoid(3) ≈ 95 %
        logits[1 * classes + 2] = -0.5f; // Anfrage 1: Auto, ≈ 38 % → unter 50 %
        float[] boxes = [0.5f, 0.5f, 0.2f, 0.4f, 0.1f, 0.1f, 0.1f, 0.1f, 0, 0, 0, 0];
        var outputs = new[] { new TensorData([1, queries, classes], logits), new TensorData([1, queries, 4], boxes) };

        var result = new DFineAdapter().Parse(outputs, Frame(640, 640), 640, CocoClasses.All, 0.5f);

        var d = Assert.Single(result);
        Assert.Equal("person", d.Label);
        Assert.Equal(0.95f, d.Confidence, 2);
        Assert.Equal(0.4f, d.X, 4);
        Assert.Equal(0.3f, d.Y, 4);
        Assert.Equal(0.2f, d.Width, 4);
        Assert.Equal(0.4f, d.Height, 4);
    }

    [Fact]
    public void Yolox_DekodiertGitterUndFasstDoppelteRahmenZusammen()
    {
        const int width = 85;
        var values = new float[8400 * width];
        // Zwei benachbarte Gitterzellen (Schrittweite 8) sehen denselben Hund
        void Anchor(int index, float score)
        {
            var o = index * width;
            values[o + 2] = MathF.Log(10); // Breite/Höhe = e^log(10) * 8 = 80 px
            values[o + 3] = MathF.Log(10);
            values[o + 4] = 1;
            values[o + 5 + 16] = score; // Klasse 16 = dog
        }
        Anchor(10 * 80 + 10, 0.9f); // Mittelpunkt (80, 80)
        Anchor(10 * 80 + 11, 0.8f); // Mittelpunkt (88, 80), überlappt stark
        var output = new TensorData([1, 8400, width], values);

        // Bild 640×320: seitenrichtig eingesetzt, Maßstab 1
        var result = new YoloxAdapter().Parse([output], Frame(640, 320), 640, CocoClasses.All, 0.5f);

        var d = Assert.Single(result);
        Assert.Equal("dog", d.Label);
        Assert.Equal(0.9f, d.Confidence, 3);
        Assert.Equal(40f / 640, d.X, 4);
        Assert.Equal(40f / 320, d.Y, 4);
        Assert.Equal(80f / 640, d.Width, 4);
        Assert.Equal(80f / 320, d.Height, 4);
    }

    [Fact]
    public void Yolox_Vorbereitung_SetztBildLinksObenEinUndFuelltRandGrau()
    {
        var frame = new RgbFrame(2, 1, [10, 20, 30, 40, 50, 60]);
        var input = new float[3 * 4 * 4];
        new YoloxAdapter().Prepare(frame, 4, input);
        // Maßstab 2: Pixel (0,0) stammt aus Bildpixel 0, BGR-Reihenfolge, Werte 0–255
        Assert.Equal(30, input[0]);
        Assert.Equal(20, input[16]);
        Assert.Equal(10, input[32]);
        Assert.Equal(114, input[3 * 4 + 3]); // untere Zeile ist Rand
    }

    [Fact]
    public void Ueberlappung_ZaehltNurAktiveFelder()
    {
        // Nur rechte Bildhälfte überwacht
        var zones = string.Concat(Enumerable.Repeat(new string('0', 8) + new string('1', 8), MotionZones.Rows));
        var left = new Detection("person", 0.9f, 0.1f, 0.2f, 0.2f, 0.5f);
        var half = new Detection("person", 0.9f, 0.4f, 0.2f, 0.2f, 0.5f);
        Assert.Equal(0, AiTrigger.Overlap(left, zones), 3);
        Assert.Equal(0.5f, AiTrigger.Overlap(half, zones), 3);
        Assert.Equal(1, AiTrigger.Overlap(left, null));

        var camera = new Camera { MotionZones = zones, AiObjects = "person", AiMinOverlapPercent = 30 };
        var trigger = new AiTrigger(camera);
        Assert.Null(trigger.FirstMatch([left]));
        Assert.Same(half, trigger.FirstMatch([left, half]));
        Assert.Null(trigger.FirstMatch([half with { Label = "cat" }]));
    }

    [Fact]
    public async Task Ppm_LiestBilderMitGroesseAusDemKopf()
    {
        var stream = new MemoryStream();
        foreach (var (w, h) in new[] { (2, 1), (1, 2) })
        {
            stream.Write(System.Text.Encoding.ASCII.GetBytes($"P6\n{w} {h}\n255\n"));
            stream.Write(Enumerable.Range(1, w * h * 3).Select(i => (byte)i).ToArray());
        }
        stream.Position = 0;
        var first = await PpmReader.ReadAsync(stream, CancellationToken.None);
        var second = await PpmReader.ReadAsync(stream, CancellationToken.None);
        Assert.Equal((2, 1), (first!.Width, first.Height));
        Assert.Equal((1, 2), (second!.Width, second.Height));
        Assert.Equal([1, 2, 3, 4, 5, 6], second.Pixels);
        Assert.Null(await PpmReader.ReadAsync(stream, CancellationToken.None));
    }

    [Fact]
    public void Bildquelle_SubstreamAusserHauptstreamGewuenscht()
    {
        var camera = new Camera { MainStreamUrl = "rtsp://k/main", SubStreamUrl = "rtsp://k/sub", AiFramesPerSecond = 3 };
        Assert.Equal("rtsp://k/sub", FfmpegAiFrameSource.StreamOf(camera));
        Assert.Equal("rtsp://k/main", FfmpegAiFrameSource.StreamOf(new Camera { MainStreamUrl = "rtsp://k/main" }));
        camera.AiUseMainStream = true;
        Assert.Equal("rtsp://k/main", FfmpegAiFrameSource.StreamOf(camera));
        var args = FfmpegAiFrameSource.BuildArguments(camera, "rtsp://k/main", 3, "scale=640:640");
        Assert.Contains(StreamClock.Filter + @",select='isnan(prev_selected_t)+gte(t-prev_selected_t\,0.33)',scale=640:640", args);
        Assert.Contains("passthrough", args);
    }

    [Fact]
    public void Sha_AusEtag()
    {
        var sha = new string('a', 64);
        Assert.Equal(sha, AiModelDownloads.ParseSha($"\"{sha}\""));
        Assert.Null(AiModelDownloads.ParseSha("\"abc\""));
        Assert.Null(AiModelDownloads.ParseSha(null));
    }

    // --- Ablauf mit Attrappen ---

    private sealed class FakePrefilter : IMotionSource
    {
        public System.Threading.Channels.Channel<bool> States { get; } = System.Threading.Channels.Channel.CreateUnbounded<bool>();

        public async IAsyncEnumerable<bool> WatchAsync(Camera camera, [EnumeratorCancellation] CancellationToken ct)
        {
            await foreach (var s in States.Reader.ReadAllAsync(ct))
                yield return s;
        }
    }

    private sealed class FakeDetector : IObjectDetector
    {
        public bool IsReady { get; set; } = true;
        public string? UnavailableReason => IsReady ? null : "aiNoModel";
        public string ScaleFilter => "scale=4:4";
        public volatile string? Label = "person";
        public Task<IReadOnlyList<Detection>> DetectAsync(RgbFrame frame, float minConfidence, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<Detection>>(Label is { } l ? [new Detection(l, 0.9f, 0.1f, 0.1f, 0.5f, 0.5f)] : []);
    }

    private sealed class FakeFrames : IAiFrameSource
    {
        public int Started;
        public volatile int LastRate;
        public async IAsyncEnumerable<RgbFrame> ReadAsync(Camera camera, int framesPerSecond, string scaleFilter, [EnumeratorCancellation] CancellationToken ct)
        {
            Interlocked.Increment(ref Started);
            LastRate = framesPerSecond;
            while (true)
            {
                await Task.Delay(100, ct);
                yield return new RgbFrame(4, 4, new byte[48]);
            }
        }
    }

    private static (AiMotionSource Source, CameraStatusRegistry Statuses) Create(
        FakePrefilter prefilter, FakeDetector detector, FakeFrames frames, AiLiveDetections? live = null, AiDetectionRecorder? recorder = null, AiMatches? matches = null)
    {
        var statuses = new CameraStatusRegistry(TimeProvider.System);
        // Ohne Datenbank: der Rekorder sammelt nur, geschrieben wird hier nichts
        recorder ??= new AiDetectionRecorder(null!, TimeProvider.System, NullLogger<AiDetectionRecorder>.Instance);
        return (new AiMotionSource(prefilter, detector, frames, statuses, live ?? new AiLiveDetections(), recorder, matches ?? new AiMatches(), TimeProvider.System,
            NullLogger<AiMotionSource>.Instance), statuses);
    }

    private static async Task<bool> NextAsync(IAsyncEnumerator<bool> e, int seconds = 3)
    {
        var move = e.MoveNextAsync().AsTask();
        Assert.Same(move, await Task.WhenAny(move, Task.Delay(TimeSpan.FromSeconds(seconds))));
        Assert.True(await move);
        return e.Current;
    }

    [Fact]
    public async Task Ki_LoestNurMitObjektAusUndEndetFuenfSekundenNachDemLetzten()
    {
        var prefilter = new FakePrefilter();
        var detector = new FakeDetector { Label = null };
        var frames = new FakeFrames();
        var matches = new AiMatches();
        var (source, statuses) = Create(prefilter, detector, frames, matches: matches);
        var camera = new Camera { MotionDetection = MotionDetection.Ai };
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await using var e = source.WatchAsync(camera, cts.Token).GetAsyncEnumerator(cts.Token);

        prefilter.States.Writer.TryWrite(false);
        Assert.False(await NextAsync(e));

        // Bewegung ohne Objekt: Bildquelle startet, aber keine Aufnahme (die Quelle arbeitet nur, solange jemand liest)
        prefilter.States.Writer.TryWrite(true);
        var pending = e.MoveNextAsync().AsTask();
        await Task.Delay(500);
        Assert.Equal(1, frames.Started);
        Assert.False(pending.IsCompleted);

        // Person erscheint → Bewegung
        detector.Label = "person";
        Assert.Same(pending, await Task.WhenAny(pending, Task.Delay(3000)));
        Assert.True(await pending);
        Assert.True(e.Current);
        Assert.Equal("person", statuses.Get(camera.Id).AiObject);
        Assert.Equal("person", Assert.Single(matches.Latest(camera.Id, DateTimeOffset.UtcNow)!.Boxes).Label); // für ein verzögertes Mail-Foto

        // Person weg, Bewegung vorbei → Ende nach Haltezeit
        detector.Label = null;
        prefilter.States.Writer.TryWrite(false);
        var watch = Stopwatch.StartNew();
        Assert.False(await NextAsync(e, 10));
        Assert.InRange(watch.Elapsed.TotalSeconds, 4, 8);
    }

    [Fact]
    public async Task LiveBild_PrueftOhneBewegung_MeldetRahmen_LoestAberNichtAus()
    {
        var prefilter = new FakePrefilter();
        var frames = new FakeFrames();
        var live = new AiLiveDetections();
        var received = new System.Collections.Concurrent.ConcurrentQueue<AiLiveFrame>();
        live.Detected += (_, frame) => received.Enqueue(frame);
        var recorder = new AiDetectionRecorder(null!, TimeProvider.System, NullLogger<AiDetectionRecorder>.Instance);
        var (source, _) = Create(prefilter, new FakeDetector(), frames, live, recorder);
        var camera = new Camera { MotionDetection = MotionDetection.Ai };
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await using var e = source.WatchAsync(camera, cts.Token).GetAsyncEnumerator(cts.Token);

        prefilter.States.Writer.TryWrite(false);
        Assert.False(await NextAsync(e));
        // Ohne Bewegung bleibt die Bildquelle aus, bis jemand zuschaut
        var move = e.MoveNextAsync().AsTask();
        await Task.Delay(300);
        Assert.Equal(0, frames.Started);

        live.Watch("verbindung", camera.Id);
        await Task.Delay(800);
        Assert.Equal(1, frames.Started);
        // Mit offenem Live-Bild mindestens 5 Bilder/s
        Assert.Equal(AiDefaults.LiveFramesPerSecond, frames.LastRate);
        Assert.True(received.TryPeek(out var first));
        var box = Assert.Single(first.Boxes);
        Assert.Equal("person", box.Label);
        Assert.True(box.Counts);

        // Person im Bild, aber keine Bewegung: keine Aufnahme und nichts für die Wiedergabe gespeichert
        await Task.Delay(1000);
        Assert.False(move.IsCompleted);
        Assert.Equal(0, recorder.Pending);

        // Zuschauer weg: Bildquelle stoppt
        live.UnwatchAll("verbindung");
        await Task.Delay(1500);
        var count = received.Count;
        await Task.Delay(500);
        Assert.Equal(count, received.Count);
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => move);
    }

    [Fact]
    public async Task Uebersicht_PrueftOhneBewegungNicht_EinzelansichtSchon()
    {
        var prefilter = new FakePrefilter();
        var frames = new FakeFrames();
        var live = new AiLiveDetections();
        var recorder = new AiDetectionRecorder(null!, TimeProvider.System, NullLogger<AiDetectionRecorder>.Instance);
        var (source, _) = Create(prefilter, new FakeDetector(), frames, live, recorder);
        var camera = new Camera { MotionDetection = MotionDetection.Ai };
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await using var e = source.WatchAsync(camera, cts.Token).GetAsyncEnumerator(cts.Token);

        prefilter.States.Writer.TryWrite(false);
        Assert.False(await NextAsync(e));
        var move = e.MoveNextAsync().AsTask();

        // Kachel in der Übersicht: keine Dauerprüfung
        live.Watch("verbindung", camera.Id, focused: false);
        await Task.Delay(800);
        Assert.Equal(0, frames.Started);

        // Dieselbe Verbindung öffnet die Einzelansicht: jetzt dauernd und schneller
        live.Watch("verbindung", camera.Id, focused: true);
        await Task.Delay(800);
        Assert.Equal(1, frames.Started);
        Assert.Equal(AiDefaults.LiveFramesPerSecond, frames.LastRate);

        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => move);
    }

    [Fact]
    public async Task Bewegung_MitObjekt_SpeichertRahmenFuerDieWiedergabe()
    {
        var prefilter = new FakePrefilter();
        var recorder = new AiDetectionRecorder(null!, TimeProvider.System, NullLogger<AiDetectionRecorder>.Instance);
        var (source, _) = Create(prefilter, new FakeDetector(), new FakeFrames(), recorder: recorder);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await using var e = source.WatchAsync(new Camera { MotionDetection = MotionDetection.Ai }, cts.Token).GetAsyncEnumerator(cts.Token);

        prefilter.States.Writer.TryWrite(false);
        Assert.False(await NextAsync(e));
        prefilter.States.Writer.TryWrite(true);
        Assert.True(await NextAsync(e));
        Assert.True(recorder.Pending > 0);
        await cts.CancelAsync();
    }

    [Theory]
    [InlineData(null, "person", "person")]
    [InlineData("person", "person", "person")]
    [InlineData("person", "car", "person,car")]
    public void Ereignisobjekte_OhneDoppelte(string? before, string label, string expected) =>
        Assert.Equal(expected, AiDetectionRecorder.MergeObjects(before, label));

    [Fact]
    public async Task StehendesObjekt_VerlaengertNichtEndlos()
    {
        var prefilter = new FakePrefilter();
        var (source, _) = Create(prefilter, new FakeDetector(), new FakeFrames());
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await using var e = source.WatchAsync(new Camera { MotionDetection = MotionDetection.Ai }, cts.Token).GetAsyncEnumerator(cts.Token);
        prefilter.States.Writer.TryWrite(false);
        Assert.False(await NextAsync(e));
        prefilter.States.Writer.TryWrite(true);
        Assert.True(await NextAsync(e));

        // Bewegung endet, das Objekt (z. B. geparktes Auto) bleibt: Ende nach Nachlauf der Bewegung (10 s) plus Haltezeit (5 s)
        prefilter.States.Writer.TryWrite(false);
        var watch = Stopwatch.StartNew();
        Assert.False(await NextAsync(e, 20));
        Assert.InRange(watch.Elapsed.TotalSeconds, 12, 18);
    }

    [Fact]
    public async Task OhneKi_ZaehltJedeBewegung_MitWarnung()
    {
        var prefilter = new FakePrefilter();
        var frames = new FakeFrames();
        var (source, statuses) = Create(prefilter, new FakeDetector { IsReady = false }, frames);
        var camera = new Camera { MotionDetection = MotionDetection.Ai };
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await using var e = source.WatchAsync(camera, cts.Token).GetAsyncEnumerator(cts.Token);

        prefilter.States.Writer.TryWrite(false);
        Assert.False(await NextAsync(e));
        prefilter.States.Writer.TryWrite(true);
        Assert.True(await NextAsync(e));
        Assert.Equal("aiNoModel", statuses.Get(camera.Id).AiError);
        prefilter.States.Writer.TryWrite(false);
        Assert.False(await NextAsync(e));
        Assert.Equal(0, frames.Started);
    }

    [Fact]
    public async Task VorfilterEndet_UeberwachungMeldetFehler()
    {
        var prefilter = new FakePrefilter();
        var (source, _) = Create(prefilter, new FakeDetector(), new FakeFrames());
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await using var e = source.WatchAsync(new Camera(), cts.Token).GetAsyncEnumerator(cts.Token);
        prefilter.States.Writer.TryWrite(false);
        Assert.False(await NextAsync(e));
        // Ohne Fehler beendet: der Ereignisdienst muss neu verbinden können, statt ewig zu warten
        prefilter.States.Writer.Complete();
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await e.MoveNextAsync());
    }

    /// <summary>
    /// Echter Lauf mit OpenVINO und YOLOX-S, nur wenn die Umgebung es bereitstellt
    /// (LITTLESISTER_TEST_OPENVINO = Bibliotheksordner, LITTLESISTER_TEST_YOLOX = Modell, LITTLESISTER_TEST_IMAGE = Bild mit Hund und Fahrrad).
    /// Ohne diese Variablen endet der Test sofort.
    /// </summary>
    [Fact]
    public async Task OpenVino_YoloxErkenntHundUndFahrrad()
    {
        var lib = Environment.GetEnvironmentVariable("LITTLESISTER_TEST_OPENVINO");
        var model = Environment.GetEnvironmentVariable("LITTLESISTER_TEST_YOLOX");
        var image = Environment.GetEnvironmentVariable("LITTLESISTER_TEST_IMAGE");
        if (lib is null || model is null || image is null)
            return;

        using var core = new OpenVinoCore(lib, null);
        Assert.Contains("CPU", core.Devices());
        var signature = core.ReadSignature(model);
        var adapter = ModelAdapter.For(ModelAdapter.Detect(signature)!.Value);
        // Eingabegröße aus dem Modell (YOLOX Nano/Tiny 416, sonst 640)
        var size = signature.Inputs[0].Shape[2] > 0 ? (int)signature.Inputs[0].Shape[2] : 640;
        using var compiled = core.Compile(model, "CPU", [1, 3, size, size]);

        var psi = new ProcessStartInfo("ffmpeg") { RedirectStandardOutput = true };
        foreach (var a in new[] { "-loglevel", "error", "-i", image, "-vf", adapter.ScaleFilter(size), "-f", "image2pipe", "-c:v", "ppm", "pipe:1" })
            psi.ArgumentList.Add(a);
        using var ffmpeg = Process.Start(psi)!;
        var frame = await PpmReader.ReadAsync(ffmpeg.StandardOutput.BaseStream, CancellationToken.None);

        var input = new float[3 * size * size];
        adapter.Prepare(frame!, size, input);
        var labels = adapter.Parse(compiled.Infer(input), frame!, size, CocoClasses.All, 0.5f).Select(d => d.Label).ToList();
        Assert.Contains("dog", labels);
        Assert.Contains("bicycle", labels);
    }
}

using System.Diagnostics;
using System.Globalization;
using LittleSister.Core.Cameras;
using LittleSister.Core.Recording;
using LittleSister.Infrastructure.Events;
using Microsoft.Extensions.Logging;

namespace LittleSister.Infrastructure.Recording;

/// <summary>
/// Nimmt eine Kamera auf: ein ffmpeg-Prozess kopiert den Hauptstream ohne Umwandlung in Segmente.
/// Bricht ffmpeg ab (Kamera weg, Netzwerk), startet der Recorder nach kurzer Pause neu.
/// Im Modus "Bei Bewegung" läuft der Stream dauernd in einen kurzen Zwischenspeicher, der ständig gelöscht wird; gespeichert
/// wird nur das Stück um eine Bewegung. So liegt bei der Auslösung schon ein Vollbild vor, und das Bild läuft sofort.
/// Ohne Vorlauf reichen dafür wenige Sekunden im Arbeitsspeicher.
/// </summary>
public sealed class CameraRecorder(
    Camera camera,
    string recordingsRoot,
    RecordingOptions options,
    ICameraInputFactory input,
    SegmentIndexer indexer,
    CameraStatusRegistry statuses,
    MotionSignals motion,
    TimeProvider time,
    ILogger logger)
{
    // Wartezeiten vor einem Neustart; Ziel laut Konzept: unter 10 s nach Wiedererreichbarkeit
    private static readonly TimeSpan[] Backoff = [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(8)];

    /// <summary>So oft darf eine neue Paketzählung allein zum Neustart führen; manche Kameras zählen auch ohne Abbruch unsauber.</summary>
    private static readonly TimeSpan EarlyRestartPause = TimeSpan.FromMinutes(5);
    private DateTimeOffset lastEarlyRestart = DateTimeOffset.MinValue;

    private readonly MemoryBuffer memory = new(camera.Id);
    private readonly AudioFormat audio = new(options, logger);

    private TimeSpan PreRoll => TimeSpan.FromSeconds(camera.PreRollSeconds);
    private TimeSpan PostRoll => TimeSpan.FromSeconds(camera.PostRollSeconds);

    /// <summary>
    /// Segmentlänge im Zwischenspeicher: etwa so lang wie der Vorlauf, damit wenig mehr als nötig übrig bleibt.
    /// Ohne Vorlauf 5 s: kurz genug für den Arbeitsspeicher, lang genug für nicht zu viele Dateien.
    /// </summary>
    internal static int BufferSegmentSeconds(int preRollSeconds) => preRollSeconds == 0 ? 5 : Math.Clamp(preRollSeconds, 2, 10);

    public async Task RunAsync(CancellationToken ct)
    {
        var incoming = SegmentFiles.IncomingDirectory(recordingsRoot, camera.Id);
        Directory.CreateDirectory(incoming);
        await indexer.RecoverIncomingAsync(recordingsRoot, camera.Id, ct);

        if (camera.RecordingMode != RecordingMode.Motion)
            await RunContinuouslyAsync(() => Task.FromResult(incoming), options.SegmentSeconds, CommitAsync, ct);
        else
            await RunOnMotionAsync(ct);

        statuses.Update(camera.Id, s => s with { State = CameraState.Idle });
    }

    private Task<Segment?> CommitAsync(string file, TimeSpan duration, DateTimeOffset? start) =>
        indexer.CommitAsync(recordingsRoot, camera.Id, file, duration, CancellationToken.None, start);

    /// <summary>ffmpeg dauerhaft laufen lassen und nach Abbrüchen neu starten.</summary>
    /// <param name="directory">Zielordner; wird vor jedem Start neu erfragt.</param>
    /// <param name="announce">Als "nimmt auf" melden, sobald ffmpeg schreibt (nicht beim Zwischenspeicher).</param>
    private async Task RunContinuouslyAsync(
        Func<Task<string>> directory, int segmentSeconds, Func<string, TimeSpan, DateTimeOffset?, Task<Segment?>> onSegment, CancellationToken ct,
        bool announce = true)
    {
        var attempt = 0;
        while (!ct.IsCancellationRequested)
        {
            statuses.Update(camera.Id, s => s with { State = CameraState.Connecting });
            var target = await directory();
            var result = await RunFfmpegOnceAsync(target, segmentSeconds, onSegment, ct, announce);
            if (ct.IsCancellationRequested)
                break;
            if (memory.GaveUp(target, result.LastError))
            {
                logger.LogWarning("Arbeitsspeicher für den Zwischenspeicher von {Camera} ist voll; es geht im Aufnahmeordner weiter", camera.Name);
                continue;
            }

            if (result.SegmentsWritten > 0)
                attempt = 0; // Lief eine Weile stabil: wieder mit kurzer Pause beginnen

            if (result.ClockJumped)
                logger.LogInformation("Kamera {Camera} hat sich neu verbunden; die Aufnahme beginnt dafür neu", camera.Name);
            else
                ReportFailure(result);
            await indexer.RecoverIncomingAsync(recordingsRoot, camera.Id, ct);
            if (!await DelayAsync(attempt++, ct))
                break;
        }
    }

    /// <summary>Stream läuft in den Zwischenspeicher, übernommen wird nur das Stück um eine Bewegung.</summary>
    private async Task RunOnMotionAsync(CancellationToken ct)
    {
        var bufferDirectory = SegmentFiles.BufferDirectory(recordingsRoot, camera.Id);
        // Reste vom letzten Lauf gehören zu keiner Bewegung mehr
        if (Directory.Exists(bufferDirectory))
            Directory.Delete(bufferDirectory, recursive: true);
        Directory.CreateDirectory(bufferDirectory);

        // Ohne Vorlauf beginnt die Aufnahme mit dem letzten Vollbild vor der Auslösung, früher geht es nicht ohne Neuberechnung
        var buffer = new PreRollBuffer(CommitAsync, PreRoll, PostRoll,
            camera.PreRollSeconds == 0 ? new RecordingStart(options, logger).CutAsync : null);
        // Vor jedem Start neu: Ist im Arbeitsspeicher kein Platz (mehr), dient der Aufnahmeordner als Zwischenspeicher
        async Task<string> DirectoryAsync()
        {
            var directory = camera.PreRollSeconds == 0 && memory.TryCreate() is { } ram ? ram : bufferDirectory;
            await buffer.RemoveLeftoversAsync(directory);
            return directory;
        }
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var flusher = Task.Run(async () =>
        {
            // Bei Bewegungsbeginn sofort die Segmente des Vorlaufs übernehmen und den Zustand melden,
            // nicht erst, wenn das laufende Segment fertig ist
            while (!stop.IsCancellationRequested)
            {
                var (state, changed) = motion.Snapshot(camera.Id);
                var now = time.GetUtcNow();
                await buffer.FlushAsync(state, now);
                var covered = state.Covers(now, PostRoll);
                statuses.Update(camera.Id, s => s.State is CameraState.Standby or CameraState.Recording
                    ? s with { State = covered ? CameraState.Recording : CameraState.Standby }
                    : s);
                var wait = covered && !state.Active ? state.EndUtc!.Value + PostRoll - now : Timeout.InfiniteTimeSpan;
                await Task.WhenAny(changed, Task.Delay(wait, time, stop.Token)).Unwrap();
            }
        }, CancellationToken.None);

        await RunContinuouslyAsync(DirectoryAsync, BufferSegmentSeconds(camera.PreRollSeconds), async (file, duration, start) =>
        {
            var segment = await buffer.AddAsync(file, duration, motion.Snapshot(camera.Id).State, time.GetUtcNow(), start);
            if (segment is null)
                statuses.Update(camera.Id, s => s with { State = CameraState.Standby, LastError = null });
            return segment;
        }, ct, announce: false);

        await stop.CancelAsync();
        try
        {
            await flusher;
        }
        catch (OperationCanceledException) { }
        memory.Delete();
    }

    private void ReportFailure(RunResult result)
    {
        var error = result.LastError ?? $"ffmpeg beendet (Code {result.ExitCode})";
        statuses.Update(camera.Id, s => s with { State = CameraState.Error, LastError = error, Restarts = s.Restarts + 1 });
        logger.LogWarning("Aufnahme {Camera} unterbrochen: {Error}", camera.Name, error);
    }

    /// <returns>false bei Abbruch.</returns>
    private async Task<bool> DelayAsync(int attempt, CancellationToken ct)
    {
        try
        {
            await Task.Delay(Backoff[Math.Min(attempt, Backoff.Length - 1)], time, ct);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    /// <param name="ClockJumped">ffmpeg wurde beendet, weil die Zeitstempel der Kamera gesprungen sind.</param>
    private sealed record RunResult(int ExitCode, string? LastError, int SegmentsWritten, bool ClockJumped = false);

    private async Task<RunResult> RunFfmpegOnceAsync(
        string directory, int segmentSeconds, Func<string, TimeSpan, DateTimeOffset?, Task<Segment?>> onSegment, CancellationToken ct,
        bool announce = false)
    {
        var psi = new ProcessStartInfo(options.FfmpegPath)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        var inputArguments = input.CreateInputArguments(camera);
        var copyAudio = await audio.CanCopyAsync(inputArguments, ct);
        if (ct.IsCancellationRequested)
            return new RunResult(0, null, 0);
        // Dateinamen per strftime immer in UTC, unabhängig von der Zeitzone des Servers
        psi.Environment["TZ"] = "UTC";
        foreach (var arg in BuildArguments(inputArguments, directory, segmentSeconds, camera.Rotation, copyAudio))
            psi.ArgumentList.Add(arg);

        var existing = Directory.EnumerateFiles(directory).ToHashSet();
        using var process = new Process { StartInfo = psi };
        try
        {
            process.Start();
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            return new RunResult(-1, $"ffmpeg nicht gefunden ({options.FfmpegPath}): {ex.Message}", 0);
        }

        // Das erste Segment ist erst nach der Segmentlänge fertig; "nimmt auf" gilt schon, sobald ffmpeg schreibt
        using var watch = new CancellationTokenSource();
        var watcher = announce ? AnnounceWhenWritingAsync(directory, existing, watch.Token) : Task.CompletedTask;

        // Nach einem Zeitsprung wären alle weiteren Aufnahmen unbrauchbar: ffmpeg beenden, der Neustart beginnt mit frischer Zeit
        var clock = new StreamClock();
        var clockJumped = 0;
        void OnClockJump()
        {
            if (Interlocked.Exchange(ref clockJumped, 1) == 0)
                StopFfmpeg(process);
        }

        var lastErrors = new Queue<string>();
        var stderrTask = Task.Run(async () =>
        {
            while (await process.StandardError.ReadLineAsync(CancellationToken.None) is { } raw)
            {
                // ffmpeg nennt bei Fehlern die Eingabeadresse samt Passwort; die Zeile landet im Protokoll und in der Oberfläche
                var line = StreamUrl.Redact(raw);
                logger.LogDebug("ffmpeg {Camera}: {Line}", camera.Name, line);
                if (StreamClock.IsBackwardJump(line) || StreamClock.IsNewConnection(line) && MayRestartEarly())
                    OnClockJump();
                lock (lastErrors)
                {
                    lastErrors.Enqueue(line);
                    if (lastErrors.Count > 3)
                        lastErrors.Dequeue();
                }
            }
        }, CancellationToken.None);

        // Bei Abbruch ffmpeg sauber mit "q" beenden, damit das letzte Segment vollständig geschrieben wird
        await using var stop = ct.Register(() => StopFfmpeg(process));

        var segments = 0;
        while (await process.StandardOutput.ReadLineAsync(CancellationToken.None) is { } line)
        {
            // Segmentliste im CSV-Format: Dateiname,Start,Ende (Sekunden seit Streambeginn)
            var parts = line.Split(',');
            if (parts.Length < 3
                || !double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var from)
                || !double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var to))
                continue;

            try
            {
                var file = Path.Combine(directory, Path.GetFileName(parts[0]));
                segments++;
                // Beginn vom Ende her rechnen: ffmpeg meldet das Segment, sobald es fertig ist. Der Dateiname ist nur
                // auf die Sekunde genau, beim ersten Segment sogar um die Dauer des Verbindungsaufbaus zu spät
                // (die beim Prüfen des Streams gepufferten Bilder liegen davor). So passt die Zeit zu den KI-Rahmen.
                var end = time.GetUtcNow();
                var duration = TimeSpan.FromSeconds(to - from);
                // Nur das erste Segment kann mitten zwischen zwei Vollbildern beginnen; alle weiteren schneidet ffmpeg am Vollbild
                if (segments == 1)
                    duration = await new RecordingStart(options, logger).TrimAsync(file, duration);
                if (clock.Jumped(from, to))
                    OnClockJump();
                // Der Sprung kann mitten in dieser Datei liegen
                if (Volatile.Read(ref clockJumped) == 1)
                    await new RecordingStart(options, logger).CloseGapsAsync(file, duration);
                var segment = await onSegment(file, duration, end - duration);
                if (segment is null)
                    continue;
                // Erst mit dem ersten übernommenen Segment gilt die Kamera als aufnehmend
                statuses.Update(camera.Id, s => s with { State = CameraState.Recording, LastError = null, LastSegmentUtc = segment.EndUtc });
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Microsoft.EntityFrameworkCore.DbUpdateException)
            {
                logger.LogError(ex, "Segment von {Camera} konnte nicht übernommen werden", camera.Name);
            }
        }

        await process.WaitForExitAsync(CancellationToken.None);
        await stderrTask;
        await watch.CancelAsync();
        await watcher;

        string? lastError;
        lock (lastErrors)
            lastError = lastErrors.LastOrDefault();
        // Ohne ein einziges Segment könnte das Tonformat inzwischen ein anderes sein: beim nächsten Start neu prüfen
        if (segments == 0)
            audio.Forget();
        return new RunResult(process.ExitCode, lastError, segments, clockJumped == 1);
    }

    private bool MayRestartEarly()
    {
        var now = time.GetUtcNow();
        if (now - lastEarlyRestart < EarlyRestartPause)
            return false;
        lastEarlyRestart = now;
        return true;
    }

    /// <summary>Beendet ffmpeg sauber; das letzte Segment wird noch fertig geschrieben.</summary>
    private static void StopFfmpeg(Process process)
    {
        try
        {
            process.StandardInput.Write('q');
            process.StandardInput.Flush();
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException) { /* Prozess bereits beendet */ }

        // Reagiert ffmpeg nicht (z. B. hängt beim Verbindungsaufbau), nach 10 s hart beenden
        _ = Task.Delay(TimeSpan.FromSeconds(10), CancellationToken.None).ContinueWith(_ =>
        {
            try
            {
                if (!process.HasExited)
                    process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException) { /* bereits beendet und freigegeben */ }
        }, TaskScheduler.Default);
    }

    private async Task AnnounceWhenWritingAsync(string directory, HashSet<string> existing, CancellationToken ct)
    {
        try
        {
            while (!Directory.EnumerateFiles(directory, "*.mp4").Any(f => !existing.Contains(f) && new FileInfo(f).Length > 0))
                await Task.Delay(TimeSpan.FromMilliseconds(500), time, ct);
            statuses.Update(camera.Id, s => s with { State = CameraState.Recording, LastError = null });
        }
        catch (OperationCanceledException) { }
        catch (IOException) { /* Ordner kurz nicht lesbar: Meldung kommt mit dem ersten Segment */ }
    }

    /// <summary>Fragmentiertes MP4: auch bei Absturz lesbar und später per HLS abspielbar.</summary>
    internal const string Mp4Flags = "+frag_keyframe+empty_moov+default_base_moof";

    /// <summary>ffmpeg-Aufruf: Video kopieren (keine CPU-Last), Ton nach AAC, damit auch G.711-Kameras in MP4 passen;
    /// sendet die Kamera schon AAC (<paramref name="copyAudio"/>), wird auch der Ton nur kopiert.
    /// Eine Drehung wird nur als Markierung in die Datei geschrieben; Player drehen beim Abspielen.</summary>
    internal static IReadOnlyList<string> BuildArguments(IReadOnlyList<string> inputArguments, string incomingDirectory, int segmentSeconds, int rotation = 0, bool copyAudio = false) =>
    [
        "-hide_banner", "-loglevel", "warning",
        // ffmpeg zählt gegen den Uhrzeigersinn, Little Sister im Uhrzeigersinn
        .. rotation == 0 ? Array.Empty<string>() : ["-display_rotation:v:0", (-rotation).ToString(CultureInfo.InvariantCulture)],
        .. inputArguments,
        "-map", "0:v:0", "-map", "0:a:0?",
        "-c:v", "copy",
        .. copyAudio ? new[] { "-c:a", "copy" } : ["-c:a", "aac", "-b:a", "64k"],
        "-f", "segment",
        "-segment_time", segmentSeconds.ToString(CultureInfo.InvariantCulture),
        "-segment_format", "mp4",
        "-segment_format_options", $"movflags={Mp4Flags}",
        "-reset_timestamps", "1",
        "-strftime", "1",
        "-segment_list", "pipe:1", "-segment_list_type", "csv",
        Path.Combine(incomingDirectory, SegmentFiles.IncomingPattern),
    ];
}

using System.Threading.Channels;
using LittleSister.Core.Cameras;
using LittleSister.Core.Settings;
using LittleSister.Infrastructure.Data;
using LittleSister.Infrastructure.Events;
using LittleSister.Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace LittleSister.Infrastructure.Recording;

/// <summary>
/// Startet und stoppt für jede aktive Kamera einen eigenen <see cref="CameraRecorder"/>.
/// Ändern sich Kameradaten, wird nur der betroffene Recorder neu gestartet.
/// </summary>
public sealed class RecordingSupervisor(
    IServiceScopeFactory scopes,
    CameraChanges changes,
    ICameraInputFactory input,
    SegmentIndexer indexer,
    CameraStatusRegistry statuses,
    MotionSignals motion,
    IOptions<LittleSisterOptions> options,
    TimeProvider time,
    ILoggerFactory loggers) : BackgroundService
{
    private readonly ILogger logger = loggers.CreateLogger<RecordingSupervisor>();
    private readonly ChannelReader<bool> reload = changes.Subscribe();
    private readonly Dictionary<Guid, Running> running = [];
    private volatile bool rootMissing;

    /// <summary>Aufnahmeordner ist eingerichtet, aber nicht erreichbar oder nicht eingehängt.</summary>
    public bool RootMissing => rootMissing;

    private sealed record Running(string Fingerprint, CancellationTokenSource Cts, Task Task);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await SyncAsync(stoppingToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogError(ex, "Abgleich der Aufnahmen fehlgeschlagen");
                }

                // Auf Änderungen warten; spätestens alle 30 s abgleichen (z. B. nach der Ersteinrichtung)
                await CameraChanges.WaitAsync(reload, TimeSpan.FromSeconds(30), stoppingToken);
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            await Task.WhenAll(running.Keys.ToList().Select(StopAsync));
        }
    }

    private async Task SyncAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<LittleSisterDbContext>();

        var settings = await db.SystemSettings.AsNoTracking().FirstOrDefaultAsync(s => s.Id == SystemSettings.SingletonId, ct);
        var root = settings?.RecordingsPath;
        // Ohne Kennung im Aufnahmeordner (Freigabe nicht eingehängt) nicht auf die falsche Platte schreiben;
        // der Abgleich alle 30 s startet die Aufnahme, sobald der Ordner wieder da ist
        var rootAvailable = !string.IsNullOrEmpty(root) && await StorageMarker.IsAvailableAsync(db, root, ct);
        if (!string.IsNullOrEmpty(root) && rootAvailable == rootMissing)
        {
            rootMissing = !rootAvailable;
            if (rootMissing)
                logger.LogError("Aufnahmeordner {Path} ist nicht erreichbar oder nicht eingehängt (Datei {Marker} fehlt); Aufnahme pausiert",
                    root, StorageMarker.FileName);
            else
                logger.LogInformation("Aufnahmeordner {Path} ist wieder erreichbar", root);
        }
        var cameras = !rootAvailable
            ? []
            : await db.Cameras.AsNoTracking().Where(c => c.RecordingMode != RecordingMode.Off).ToListAsync(ct);

        var wanted = cameras.ToDictionary(c => c.Id, c => (Camera: c, Fingerprint: Fingerprint(c, root!)));

        foreach (var id in running.Keys.Where(id => !wanted.TryGetValue(id, out var w) || w.Fingerprint != running[id].Fingerprint).ToList())
            await StopAsync(id);

        foreach (var (id, (camera, fingerprint)) in wanted)
        {
            if (running.ContainsKey(id))
                continue;

            var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var recorder = new CameraRecorder(camera, root!, options.Value.Recording, input, indexer, statuses, motion, time,
                loggers.CreateLogger<CameraRecorder>());
            running[id] = new Running(fingerprint, cts, Task.Run(() => recorder.RunAsync(cts.Token), CancellationToken.None));
            logger.LogInformation("Aufnahme gestartet: {Camera}", camera.Name);
        }

        // Kameras ohne Aufnahme als "aus" führen, bei fehlendem Aufnahmeordner als Fehler
        var all = await db.Cameras.AsNoTracking().Select(c => new { c.Id, c.RecordingMode }).ToListAsync(ct);
        foreach (var camera in all.Where(c => !running.ContainsKey(c.Id)))
            statuses.Update(camera.Id, s => rootMissing && camera.RecordingMode != RecordingMode.Off
                ? s with { State = CameraState.Error, LastError = $"Aufnahmeordner {root} nicht erreichbar oder nicht eingehängt" }
                : s with { State = CameraState.Idle });
    }

    private async Task StopAsync(Guid id)
    {
        if (!running.Remove(id, out var entry))
            return;
        await entry.Cts.CancelAsync();
        try
        {
            await entry.Task;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Recorder {Camera} ist mit Fehler beendet worden", id);
        }
        entry.Cts.Dispose();
    }

    /// <summary>Alles, was einen Neustart des Recorders erfordert.</summary>
    private static string Fingerprint(Camera c, string root) =>
        string.Join('|', root, c.MainStreamUrl, c.SubStreamUrl, c.SingleConnection, c.Username, c.ProtectedPassword, c.Rotation, c.RecordingMode, c.PreRollSeconds, c.PostRollSeconds);
}

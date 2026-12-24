using LittleSister.Core.Recording;
using LittleSister.Core.Settings;
using LittleSister.Core.Storage;
using LittleSister.Infrastructure.Data;
using LittleSister.Infrastructure.Playback;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace LittleSister.Infrastructure.Storage;

/// <summary>
/// Ringspeicher: löscht regelmäßig die ältesten Segmente, wenn Aufbewahrungsdauer,
/// Kontingent einer Kamera oder die globale Freispeichergrenze überschritten sind.
/// </summary>
public sealed class RetentionService(
    IServiceScopeFactory scopes,
    IOptions<LittleSisterOptions> options,
    IFreeSpaceProvider freeSpace,
    TimeProvider time,
    ILogger<RetentionService> logger) : BackgroundService
{
    private const long Gb = 1024L * 1024 * 1024;

    /// <summary>So viele Segmente je Durchlauf; reicht bei 1-Minuten-Segmenten für über einen Tag Aufnahmen.</summary>
    private const int BatchSize = 2000;

    /// <summary>So lange vor der ältesten Aufnahme bleiben Ereignisse noch erhalten.</summary>
    private static readonly TimeSpan EventMargin = TimeSpan.FromHours(1);

    private volatile StorageShortage? shortage;

    /// <summary>Gesetzt, solange die Freispeichergrenze unterschritten ist und es nicht mehr genug zum Löschen gibt.</summary>
    public StorageShortage? Shortage => shortage;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(options.Value.Recording.RetentionIntervalSeconds), time);
        do
        {
            try
            {
                await RunOnceAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Ringspeicher-Lauf fehlgeschlagen");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    /// <summary>Ein Durchlauf; öffentlich, damit Tests ihn direkt auslösen können.</summary>
    public async Task<int> RunOnceAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<LittleSisterDbContext>();

        var settings = await db.SystemSettings.AsNoTracking().FirstOrDefaultAsync(s => s.Id == SystemSettings.SingletonId, ct);
        if (string.IsNullOrEmpty(settings?.RecordingsPath))
            return 0;

        var root = settings.RecordingsPath;
        var deleted = 0;
        var now = time.GetUtcNow();

        // Ordner ohne Kennung (z. B. Freigabe nicht eingehängt) nicht anfassen: Löschen würde nur Datenbankeinträge
        // zu Dateien entfernen, die eigentlich noch da sind, und der Freispeicher gehört zur falschen Platte
        var available = new Dictionary<string, bool>();
        async Task<bool> IsAvailableAsync(string path)
        {
            if (!available.TryGetValue(path, out var ok))
            {
                available[path] = ok = await StorageMarker.IsAvailableAsync(db, path, ct);
                if (!ok)
                    logger.LogWarning("Aufnahmeordner {Path} ist nicht erreichbar oder nicht eingehängt (Datei {Marker} fehlt); Ringspeicher löscht dort nichts",
                        path, StorageMarker.FileName);
            }
            return ok;
        }
        async Task<int> DeleteAvailableAsync(IReadOnlyList<Segment> segments, List<Segment>? keep = null)
        {
            keep ??= [];
            foreach (var segment in segments)
                if (await IsAvailableAsync(segment.StorageRoot))
                    keep.Add(segment);
            return await DeleteAsync(db, keep, ct);
        }

        foreach (var camera in await db.Cameras.AsNoTracking().ToListAsync(ct))
        {
            // 1) Maximale Aufbewahrung (Datenschutz)
            if (RetentionPolicy.RetentionCutoff(camera.MaxRetentionDays, now) is { } cutoff)
            {
                var expired = await db.Segments
                    .Where(s => s.CameraId == camera.Id && !s.IsProtected && s.EndUtc < cutoff)
                    .ToListAsync(ct);
                deleted += await DeleteAvailableAsync(expired);
            }

            // 2) Kontingent der Kamera
            var used = await db.Segments.Where(s => s.CameraId == camera.Id).SumAsync(s => s.SizeBytes, ct);
            if (used > camera.QuotaBytes)
                deleted += await DeleteAvailableAsync(await OldestToFreeAsync(db, used - camera.QuotaBytes, camera.Id, ct));
        }

        // 3) Globale Freispeichergrenze über alle Kameras
        var required = (long)(settings.MinFreeGb * Gb);
        StorageShortage? missing = null;
        if (await IsAvailableAsync(root) && freeSpace.GetAvailableBytes(root) is { } free && free < required)
        {
            logger.LogWarning("Nur noch {Free:F1} GB frei (Grenze {Min} GB); lösche älteste Aufnahmen", free / (double)Gb, settings.MinFreeGb);
            var oldest = await OldestToFreeAsync(db, required - free, null, ct);
            var removed = new List<Segment>();
            deleted += await DeleteAvailableAsync(oldest, removed);
            // Ein voller Stapel heißt: Es gibt noch mehr, der nächste Durchlauf macht weiter
            if (oldest.Count < BatchSize && removed.Sum(s => s.SizeBytes) < required - free)
                missing = new StorageShortage(free, required);
        }
        shortage = missing;

        if (deleted > 0)
            logger.LogInformation("Ringspeicher: {Count} Segment(e) gelöscht", deleted);

        // 4) Ereignisse und KI-Rahmen ohne Aufnahme mehr dazu: deutlich älter als die älteste Aufnahme, oder älter als die maximale Aufbewahrung.
        //    Der Abstand schützt Ereignisse, deren Aufnahme erst kurz nach dem Ende der Bewegung begann.
        foreach (var camera in await db.Cameras.AsNoTracking().ToListAsync(ct))
        {
            var oldest = (await db.Segments.Where(s => s.CameraId == camera.Id)
                .OrderBy(s => s.StartUtc).Select(s => (DateTimeOffset?)s.StartUtc).FirstOrDefaultAsync(ct)) - EventMargin;
            var cutoff = RetentionPolicy.RetentionCutoff(camera.MaxRetentionDays, now);
            if ((oldest, cutoff) is (null, null))
                continue;
            var before = oldest is { } o && cutoff is { } c ? (o > c ? o : c) : (oldest ?? cutoff)!.Value;
            await db.Events.Where(e => e.CameraId == camera.Id && e.EndUtc != null && e.EndUtc < before).ExecuteDeleteAsync(ct);
            // KI-Rahmen gehören zu den Aufnahmen und verschwinden mit ihnen (Pflichtenheft F14)
            await db.AiDetections.Where(d => d.CameraId == camera.Id && d.TimeUtc < before).ExecuteDeleteAsync(ct);
        }
        return deleted;
    }

    /// <summary>Lädt die ältesten Segmente stapelweise, bis genug Platz zusammenkommt.</summary>
    private static async Task<IReadOnlyList<Segment>> OldestToFreeAsync(LittleSisterDbContext db, long bytesToFree, Guid? cameraId, CancellationToken ct)
    {
        var query = db.Segments.Where(s => !s.IsProtected);
        if (cameraId is { } id)
            query = query.Where(s => s.CameraId == id);

        var batch = await query.OrderBy(s => s.StartUtc).Take(BatchSize).ToListAsync(ct);
        return RetentionPolicy.SelectToFree(batch, bytesToFree);
    }

    private async Task<int> DeleteAsync(LittleSisterDbContext db, IReadOnlyList<Segment> segments, CancellationToken ct)
    {
        if (segments.Count == 0)
            return 0;

        foreach (var segment in segments)
            SegmentFileCleanup.Delete(segment, logger);

        db.Segments.RemoveRange(segments);
        await db.SaveChangesAsync(ct);
        return segments.Count;
    }
}

/// <summary>Speicher unter der Freispeichergrenze, obwohl alles Löschbare gelöscht ist.</summary>
public sealed record StorageShortage(long FreeBytes, long RequiredBytes);

/// <summary>Freier Speicherplatz eines Ordners; austauschbar für Tests.</summary>
public interface IFreeSpaceProvider
{
    long? GetAvailableBytes(string path);
}

public sealed class DriveFreeSpaceProvider : IFreeSpaceProvider
{
    public long? GetAvailableBytes(string path)
    {
        try
        {
            return Directory.Exists(path) ? new DriveInfo(Path.GetFullPath(path)).AvailableFreeSpace : null;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}

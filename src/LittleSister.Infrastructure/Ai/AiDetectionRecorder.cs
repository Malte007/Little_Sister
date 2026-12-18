using System.Threading.Channels;
using LittleSister.Core.Events;
using LittleSister.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace LittleSister.Infrastructure.Ai;

/// <summary>
/// Speichert die Rahmen geprüfter Bilder für die Wiedergabe (Pflichtenheft F14/F15) und vermerkt die auslösenden
/// Objektarten am laufenden Bewegungsereignis, damit die Zeitleiste z. B. „Person“ zeigen kann.
/// Die KI wartet nie auf die Datenbank: Bilder landen in einer Warteschlange und werden etwa jede Sekunde gesammelt geschrieben.
/// </summary>
public sealed class AiDetectionRecorder(IServiceScopeFactory scopes, TimeProvider time, ILogger<AiDetectionRecorder> logger) : BackgroundService
{
    /// <summary>So weit darf ein Bild nach dem Ende eines Ereignisses liegen und dessen Objekte noch ergänzen.</summary>
    internal static readonly TimeSpan EventSlack = TimeSpan.FromSeconds(15);

    // Staut sich etwas (langsame Platte), gehen die ältesten Bilder verloren statt Speicher zu füllen
    private readonly Channel<(Guid CameraId, AiLiveFrame Frame)> queue = Channel.CreateBounded<(Guid, AiLiveFrame)>(
        new BoundedChannelOptions(2000) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });

    /// <summary>Anzahl wartender Bilder (für Tests).</summary>
    internal int Pending => queue.Reader.Count;

    /// <summary>Merkt ein geprüftes Bild zum Speichern vor; Bilder ohne Rahmen werden nicht gespeichert.</summary>
    public void Add(Guid cameraId, AiLiveFrame frame)
    {
        if (frame.Boxes.Count > 0)
            queue.Writer.TryWrite((cameraId, frame));
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            while (await queue.Reader.WaitToReadAsync(stoppingToken))
            {
                await Task.Delay(TimeSpan.FromSeconds(1), time, stoppingToken);
                await FlushAsync(stoppingToken);
            }
        }
        catch (OperationCanceledException) { }
        // Beim Beenden den Rest noch schreiben
        await FlushAsync(CancellationToken.None);
    }

    /// <summary>Schreibt alle wartenden Bilder in einem Rutsch.</summary>
    public async Task FlushAsync(CancellationToken ct)
    {
        var batch = new List<(Guid CameraId, AiLiveFrame Frame)>();
        while (queue.Reader.TryRead(out var item))
            batch.Add(item);
        if (batch.Count == 0)
            return;
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<LittleSisterDbContext>();
            var cameras = (await db.Cameras.Select(c => c.Id).ToListAsync(ct)).ToHashSet();
            foreach (var (cameraId, frame) in batch.Where(b => cameras.Contains(b.CameraId)))
                db.AiDetections.AddRange(frame.Boxes.Select(b => new AiDetection
                {
                    CameraId = cameraId, TimeUtc = frame.TimeUtc, Label = b.Label, Confidence = b.Confidence,
                    X = b.X, Y = b.Y, Width = b.Width, Height = b.Height, Counts = b.Counts,
                }));

            // Auslösende Objektarten an das jeweilige Ereignis schreiben
            foreach (var group in batch.Where(b => cameras.Contains(b.CameraId)).GroupBy(b => b.CameraId))
            {
                var counted = group.SelectMany(g => g.Frame.Boxes.Where(b => b.Counts).Select(b => (g.Frame.TimeUtc, b.Label))).ToList();
                if (counted.Count == 0)
                    continue;
                var first = counted.Min(c => c.TimeUtc);
                var last = counted.Max(c => c.TimeUtc);
                var events = await db.Events
                    .Where(e => e.CameraId == group.Key && e.StartUtc <= last + EventSlack && (e.EndUtc == null || e.EndUtc >= first - EventSlack))
                    .OrderByDescending(e => e.StartUtc).ToListAsync(ct);
                foreach (var (at, label) in counted)
                {
                    // Das jüngste Ereignis, das zum Bild passt (läuft noch oder endete gerade erst)
                    var target = events.FirstOrDefault(e => e.StartUtc <= at + EventSlack && (e.EndUtc is null || e.EndUtc >= at - EventSlack));
                    if (target is not null)
                        target.Objects = MergeObjects(target.Objects, label);
                }
            }
            await db.SaveChangesAsync(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "KI-Erkennungen konnten nicht gespeichert werden ({Count} Bilder)", batch.Count);
        }
    }

    /// <summary>Fügt eine Objektart zur kommagetrennten Liste hinzu, ohne Doppelte.</summary>
    internal static string MergeObjects(string? objects, string label)
    {
        var list = string.IsNullOrEmpty(objects) ? [] : objects.Split(',').ToList();
        if (!list.Contains(label))
            list.Add(label);
        var merged = string.Join(',', list);
        return merged.Length <= 500 ? merged : objects ?? "";
    }
}

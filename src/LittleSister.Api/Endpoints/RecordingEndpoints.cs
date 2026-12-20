using System.Security.Claims;
using LittleSister.Api.Security;
using LittleSister.Core.Recording;
using LittleSister.Core.Settings;
using LittleSister.Infrastructure.Ai;
using LittleSister.Infrastructure.Data;
using LittleSister.Infrastructure.Playback;
using LittleSister.Infrastructure.Recording;
using Microsoft.EntityFrameworkCore;
using Microsoft.Net.Http.Headers;

namespace LittleSister.Api.Endpoints;

/// <summary>Aufnahmen ansehen: Tagesübersicht für die Zeitleiste, HLS-Wiedergabe und Export.</summary>
internal static class RecordingEndpoints
{
    public static void MapRecordingEndpoints(this RouteGroupBuilder api)
    {
        var group = api.MapGroup("/recordings").WithTags("Recordings").RequireAuthorization(Policies.Viewer);
        group.MapGet("/{id:guid}/day", Day);
        group.MapGet("/{id:guid}/day/{date}/index.m3u8", Playlist);
        group.MapGet("/segments/{segmentId:long}.mp4", SegmentFile);
        group.MapGet("/segments/{segmentId:long}/thumbnails.jpg", Thumbnails);
        group.MapGet("/{id:guid}/export", Export);
        group.MapGet("/{id:guid}/detections", Detections);
    }

    /// <summary>Längster Zeitraum einer Abfrage der KI-Rahmen; die Wiedergabe lädt sie stückweise nach.</summary>
    internal static readonly TimeSpan MaxDetectionWindow = TimeSpan.FromMinutes(10);

    /// <param name="Thumbnails">Anzahl der Vorschaubilder im Bildstreifen des Segments, eines je <see cref="DayDto.ThumbnailSeconds"/>.</param>
    internal sealed record SegmentDto(long Id, DateTimeOffset StartUtc, DateTimeOffset EndUtc, int Thumbnails);

    /// <summary>Ereignis auf der Zeitleiste (z. B. Bewegung); EndUtc null = läuft noch; Objects = von der KI erkannte, auslösende Objektarten.</summary>
    internal sealed record EventDto(DateTimeOffset StartUtc, DateTimeOffset? EndUtc, string Kind, IReadOnlyList<string> Objects);

    /// <param name="Segments">Abspielbare Segmente in Playlist-Reihenfolge; die Oberfläche rechnet damit Uhrzeit und Abspielposition um.</param>
    /// <param name="PreviousDate">Letzter Tag davor mit Aufnahmen, für die Blätter-Knöpfe.</param>
    /// <param name="ThumbnailSeconds">Abstand der Vorschaubilder in Sekunden; 0 = Vorschaubilder ausgeschaltet.</param>
    internal sealed record DayDto(
        DateOnly Date, DateOnly Today, string TimeZoneId, DateTimeOffset FromUtc, DateTimeOffset ToUtc,
        IReadOnlyList<SegmentDto> Segments, IReadOnlyList<EventDto> Events, DateOnly? PreviousDate, DateOnly? NextDate,
        int ThumbnailSeconds);

    /// <param name="date">Tag in der Zeitzone der Installation; ohne Angabe heute.</param>
    private static async Task<IResult> Day(
        Guid id, DateOnly? date, ClaimsPrincipal user, CameraAccessService access, LittleSisterDbContext db,
        SegmentThumbnails thumbnails, TimeProvider time, CancellationToken ct)
    {
        if (!await access.CanViewAsync(user, id, ct))
            return Results.NotFound();
        if (!await access.CanViewRecordingsAsync(user, id, ct))
            return RecordingsForbidden();

        var zoneId = await TimeZoneIdAsync(db, ct);
        var zone = RecordingDay.Zone(zoneId);
        var today = RecordingDay.DateOf(time.GetUtcNow(), zone);
        var day = RecordingDay.Of(date ?? today, zone);
        var segments = await PlayableSegmentsAsync(db, id, day, ct);

        var events = await db.Events.AsNoTracking()
            .Where(e => e.CameraId == id && e.StartUtc < day.ToUtc && (e.EndUtc == null || e.EndUtc > day.FromUtc))
            .OrderBy(e => e.StartUtc)
            .Select(e => new { e.StartUtc, e.EndUtc, e.Kind, e.Objects })
            .ToListAsync(ct);
        var eventDtos = events.Select(e => new EventDto(e.StartUtc, e.EndUtc, e.Kind,
            string.IsNullOrEmpty(e.Objects) ? [] : e.Objects.Split(','))).ToList();

        var previous = await db.Segments.Where(s => s.CameraId == id && s.StartUtc < day.FromUtc)
            .OrderByDescending(s => s.StartUtc).Select(s => (DateTimeOffset?)s.StartUtc).FirstOrDefaultAsync(ct);
        var next = await db.Segments.Where(s => s.CameraId == id && s.StartUtc >= day.ToUtc)
            .OrderBy(s => s.StartUtc).Select(s => (DateTimeOffset?)s.StartUtc).FirstOrDefaultAsync(ct);

        return Results.Ok(new DayDto(
            day.Date, today, zone.Id, day.FromUtc, day.ToUtc,
            segments.Select(s => new SegmentDto(s.Id, s.StartUtc, s.EndUtc, SegmentThumbnails.CountOf(s))).ToList(), eventDtos,
            previous is { } p ? RecordingDay.DateOf(p, zone) : null,
            next is { } n ? RecordingDay.DateOf(n, zone) : null,
            await thumbnails.IsEnabledAsync(ct) ? SegmentThumbnails.IntervalSeconds : 0));
    }

    /// <summary>
    /// Gespeicherte KI-Rahmen eines Zeitraums (Pflichtenheft F15), je geprüftem Bild zusammengefasst und nach Zeit sortiert.
    /// Höchstens <see cref="MaxDetectionWindow"/> auf einmal.
    /// </summary>
    private static async Task<IResult> Detections(
        Guid id, DateTimeOffset fromUtc, DateTimeOffset toUtc, ClaimsPrincipal user, CameraAccessService access,
        LittleSisterDbContext db, CancellationToken ct)
    {
        if (toUtc <= fromUtc || toUtc - fromUtc > MaxDetectionWindow)
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["toUtc"] = ["detectionWindowInvalid"] });
        if (!await access.CanViewAsync(user, id, ct))
            return Results.NotFound();
        if (!await access.CanViewRecordingsAsync(user, id, ct))
            return RecordingsForbidden();
        var rows = await db.AiDetections.AsNoTracking()
            .Where(d => d.CameraId == id && d.TimeUtc >= fromUtc && d.TimeUtc < toUtc)
            .OrderBy(d => d.TimeUtc)
            .ToListAsync(ct);
        var frames = rows.GroupBy(d => d.TimeUtc)
            .Select(g => new AiLiveFrame(g.Key, g.Select(d => new AiLiveBox(d.Label, d.Confidence, d.X, d.Y, d.Width, d.Height, d.Counts)).ToList()))
            .ToList();
        return Results.Ok(frames);
    }

    private static async Task<IResult> Playlist(
        Guid id, DateOnly date, ClaimsPrincipal user, CameraAccessService access, HttpContext http, LittleSisterDbContext db, CancellationToken ct)
    {
        if (!await access.CanViewAsync(user, id, ct))
            return Results.NotFound();
        if (!await access.CanViewRecordingsAsync(user, id, ct))
            return RecordingsForbidden();

        var day = RecordingDay.Of(date, RecordingDay.Zone(await TimeZoneIdAsync(db, ct)));
        var segments = await PlayableSegmentsAsync(db, id, day, ct);
        var basePath = $"{http.Request.PathBase}/api/recordings/segments/";
        var playlist = HlsPlaylist.Build(
            segments.Select(s => new PlaylistSegment(s.Id, s.StartUtc, s.EndUtc, s.InitBytes, s.SizeBytes)).ToList(),
            segmentId => $"{basePath}{segmentId}.mp4");

        // Heute wächst die Playlist noch; nicht zwischenspeichern
        http.Response.Headers.CacheControl = "no-store";
        return Results.Text(playlist, "application/vnd.apple.mpegurl");
    }

    private static async Task<IResult> SegmentFile(
        long segmentId, ClaimsPrincipal user, CameraAccessService access, HttpContext http, LittleSisterDbContext db, CancellationToken ct)
    {
        var segment = await db.Segments.AsNoTracking().FirstOrDefaultAsync(s => s.Id == segmentId, ct);
        // Segment-IDs sind fortlaufend. Darum prüfen wir die Freigabe über die Kamera des Segments.
        if (segment is null || !await access.CanViewAsync(user, segment.CameraId, ct))
            return Results.NotFound();
        if (!await access.CanViewRecordingsAsync(user, segment.CameraId, ct))
            return RecordingsForbidden();
        if (!File.Exists(segment.FullPath))
            return Results.NotFound();

        // Segmente ändern sich nach dem Schreiben nie mehr
        http.Response.Headers.CacheControl = "private, max-age=86400";
        return Results.File(segment.FullPath, "video/mp4", enableRangeProcessing: true);
    }

    /// <summary>Bildstreifen eines Segments; fehlt er noch (z. B. ältere Aufnahmen), wird er jetzt erzeugt,
    /// sofern Vorschaubilder eingeschaltet sind.</summary>
    private static async Task<IResult> Thumbnails(
        long segmentId, ClaimsPrincipal user, CameraAccessService access, HttpContext http, LittleSisterDbContext db,
        SegmentThumbnails thumbnails, CancellationToken ct)
    {
        var segment = await db.Segments.AsNoTracking().FirstOrDefaultAsync(s => s.Id == segmentId, ct);
        // Zuerst prüfen. So entstehen für fremde Kameras keine Vorschaubilder und keine Arbeit.
        if (segment is null || !await access.CanViewAsync(user, segment.CameraId, ct))
            return Results.NotFound();
        if (!await access.CanViewRecordingsAsync(user, segment.CameraId, ct))
            return RecordingsForbidden();
        var exists = File.Exists(SegmentThumbnails.PathOf(segment))
            || (await thumbnails.IsEnabledAsync(ct) && await thumbnails.EnsureAsync(segment).WaitAsync(ct));
        if (!exists)
            return Results.NotFound();

        http.Response.Headers.CacheControl = "private, max-age=86400";
        return Results.File(SegmentThumbnails.PathOf(segment), "image/jpeg");
    }

    private static async Task<IResult> Export(
        Guid id, DateTimeOffset fromUtc, DateTimeOffset toUtc, ClaimsPrincipal user, CameraAccessService access,
        HttpContext http, LittleSisterDbContext db, ClipExport export, CancellationToken ct)
    {
        if (toUtc <= fromUtc)
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["toUtc"] = ["endBeforeStart"] });
        if (toUtc - fromUtc > ClipExport.MaxLength)
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["toUtc"] = ["exportTooLong"] });
        if (!await access.CanViewAsync(user, id, ct))
            return Results.NotFound();
        if (!await access.CanViewRecordingsAsync(user, id, ct))
            return RecordingsForbidden();

        var camera = await db.Cameras.AsNoTracking().Where(c => c.Id == id).Select(c => new { c.Name }).FirstOrDefaultAsync(ct);
        if (camera is null)
            return Results.NotFound();

        var segments = await db.Segments.AsNoTracking()
            .Where(s => s.CameraId == id && s.StartUtc < toUtc && s.EndUtc > fromUtc)
            .OrderBy(s => s.StartUtc).ToListAsync(ct);
        segments.RemoveAll(s => !File.Exists(s.FullPath));
        if (segments.Count == 0)
            return Results.Problem(statusCode: StatusCodes.Status404NotFound, title: "noRecordings");

        var zone = RecordingDay.Zone(await TimeZoneIdAsync(db, ct));
        var start = TimeZoneInfo.ConvertTime(fromUtc, zone);
        http.Response.ContentType = "video/mp4";
        // filename* trägt Umlaute im Kameranamen, filename dient älteren Programmen als Ersatz
        var disposition = new ContentDispositionHeaderValue("attachment");
        disposition.SetHttpFileName($"{SafeFileName(camera.Name)}_{start:yyyy-MM-dd_HH-mm-ss}.mp4");
        http.Response.Headers.ContentDisposition = disposition.ToString();

        var ok = await export.WriteAsync(segments, fromUtc, toUtc, http.Response.Body, ct);
        if (!ok && !http.Response.HasStarted)
        {
            http.Response.Headers.ContentDisposition = default;
            return Results.Problem(statusCode: StatusCodes.Status500InternalServerError, title: "exportFailed");
        }
        return Results.Empty;
    }

    /// <summary>
    /// Segmente eines Tages, die sich per HLS abspielen lassen. Fehlt die Größe des Dateikopfs
    /// (Segmente aus älteren Versionen), wird sie jetzt ermittelt und gespeichert.
    /// </summary>
    private static async Task<List<Segment>> PlayableSegmentsAsync(LittleSisterDbContext db, Guid cameraId, RecordingDay day, CancellationToken ct)
    {
        var segments = await db.Segments
            .Where(s => s.CameraId == cameraId && s.StartUtc < day.ToUtc && s.EndUtc > day.FromUtc)
            .OrderBy(s => s.StartUtc).ToListAsync(ct);

        var missing = segments.Where(s => s.InitBytes <= 0).ToList();
        foreach (var segment in missing)
            segment.InitBytes = Mp4Boxes.FindInitSize(segment.FullPath) ?? 0;
        if (missing.Count > 0)
            await db.SaveChangesAsync(ct);

        return segments.Where(s => s.InitBytes > 0 && s.InitBytes < s.SizeBytes).ToList();
    }

    private static async Task<string?> TimeZoneIdAsync(LittleSisterDbContext db, CancellationToken ct) =>
        await db.SystemSettings.AsNoTracking().Where(s => s.Id == SystemSettings.SingletonId).Select(s => s.TimeZoneId).FirstOrDefaultAsync(ct);

    /// <summary>Betrachter ohne Aufnahme-Recht bekommen 403. Die Kamera selbst dürfen sie sehen.</summary>
    private static IResult RecordingsForbidden() =>
        Results.Problem(statusCode: StatusCodes.Status403Forbidden, title: "recordingsForbidden");

    /// <summary>Kameraname als Dateiname: Zeichen, die Dateisysteme nicht mögen, werden ersetzt.</summary>
    private static string SafeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars().Concat(['\\', ':', '*', '?', '"', '<', '>', '|']).ToHashSet();
        var safe = new string(name.Select(c => invalid.Contains(c) || char.IsControl(c) ? '_' : c).ToArray()).Trim();
        return safe.Length == 0 ? "kamera" : safe;
    }
}

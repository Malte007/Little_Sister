using System.Net.WebSockets;
using System.Security.Claims;
using LittleSister.Api.Live;
using LittleSister.Api.Security;
using LittleSister.Infrastructure.Data;
using LittleSister.Infrastructure.Live;
using Microsoft.EntityFrameworkCore;

namespace LittleSister.Api.Endpoints;

/// <summary>Live-Ansicht: Player-Verbindung und Standbild, beides nur angemeldet und über Little Sister.</summary>
internal static class LiveEndpoints
{
    public static void MapLiveEndpoints(this RouteGroupBuilder api)
    {
        var group = api.MapGroup("/live").WithTags("Live").RequireAuthorization(Policies.Viewer);
        group.MapGet("", (LiveStatus status) => status.Current);
        group.MapGet("/{id:guid}/ws", Connect);
        group.MapGet("/{id:guid}/snapshot", Snapshot);

        api.MapHub<StatusHub>("/hubs/status").RequireAuthorization(Policies.Viewer);
    }

    /// <param name="hd">true: Hauptstream statt Substream (nur, wenn die Kamera einen Substream hat).</param>
    private static async Task<IResult> Connect(
        Guid id, bool? hd, ClaimsPrincipal user, HttpContext http, CameraAccessService access, LittleSisterDbContext db,
        Go2rtcClient go2rtc, LiveStatus status, LiveRelayRegistry relays, ILogger<Go2rtcClient> logger)
    {
        if (!http.WebSockets.IsWebSocketRequest)
            return Results.BadRequest();
        if (await StreamNameAsync(id, hd, user, access, db) is not { } stream)
            return Results.NotFound();
        if (!status.Current.Available)
            return Results.Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: status.Current.Error);
        if (access.UserId(user) is not { } userId)
            return Results.NotFound();

        // Das Token gilt für die ganze Verbindung. Verliert der Benutzer die Kamera, wird das Token beendet. Dann wird auch der Stream getrennt.
        using var registration = relays.Register(userId, id, http.RequestAborted);
        // Zwischen erster Prüfung und Registrierung kann der Zugriff schon entzogen sein. Darum prüfen wir noch einmal.
        if (!await access.CanViewAsync(user, id, http.RequestAborted))
            return Results.NotFound();
        using var upstream = new ClientWebSocket();
        go2rtc.Authorize(upstream);
        try
        {
            await upstream.ConnectAsync(go2rtc.WebSocketUri(stream), registration.Token);
        }
        catch (WebSocketException ex)
        {
            logger.LogWarning(ex, "Verbindung zu go2rtc für {Stream} fehlgeschlagen", stream);
            return Results.Problem(statusCode: StatusCodes.Status502BadGateway, title: "go2rtcFailed");
        }
        catch (OperationCanceledException) when (registration.Token.IsCancellationRequested)
        {
            return Results.Empty;
        }

        using var browser = await http.WebSockets.AcceptWebSocketAsync();
        await WebSocketRelay.RunAsync(browser, upstream, registration.Token);
        return Results.Empty;
    }

    private static async Task<IResult> Snapshot(
        Guid id, bool? hd, ClaimsPrincipal user, HttpContext http, CameraAccessService access, LittleSisterDbContext db,
        Go2rtcClient go2rtc, LiveStatus status)
    {
        if (await StreamNameAsync(id, hd, user, access, db) is not { } stream)
            return Results.NotFound();
        if (!status.Current.Available)
            return Results.Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: status.Current.Error);

        var frame = await go2rtc.GetFrameAsync(stream, http.RequestAborted);
        if (frame is null)
            return Results.Problem(statusCode: StatusCodes.Status502BadGateway, title: "noFrame");
        http.Response.Headers.CacheControl = "no-store";
        return Results.File(frame, "image/jpeg");
    }

    /// <summary>
    /// Die API öffnet nur bekannte Kameras. Der Benutzer braucht eine Freigabe für die Kamera.
    /// So kann niemand fremde Kameras oder beliebige go2rtc-Streams öffnen.
    /// </summary>
    private static async Task<string?> StreamNameAsync(Guid id, bool? hd, ClaimsPrincipal user, CameraAccessService access, LittleSisterDbContext db)
    {
        var camera = await access.VisibleCameras(user).Where(c => c.Id == id).Select(c => new { c.SubStreamUrl }).FirstOrDefaultAsync();
        if (camera is null)
            return null;
        return hd == true && camera.SubStreamUrl is not null ? LiveStreams.HdName(id) : LiveStreams.Name(id);
    }
}

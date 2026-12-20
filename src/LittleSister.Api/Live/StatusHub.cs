using System.Threading.Channels;
using LittleSister.Api.Endpoints;
using LittleSister.Api.Security;
using LittleSister.Infrastructure.Ai;
using LittleSister.Infrastructure.Recording;
using Microsoft.AspNetCore.SignalR;

namespace LittleSister.Api.Live;

/// <summary>
/// Meldet Kamera-Status sofort an Oberflächen, die die Kamera sehen dürfen.
/// Nachricht "status": Kamera-ID und neuer Status (null = Kamera gelöscht).
/// Nachricht "detections": Kamera-ID und KI-Rahmen. Nur Oberflächen mit offenem Live-Bild bekommen das (WatchAi).
/// Nachricht "permissionsChanged": Die Kamera-Rechte haben sich geändert. Die Oberfläche lädt neu.
/// </summary>
internal sealed class StatusHub(AiLiveDetections live, CameraAccessService access, CameraHubConnections connections) : Hub
{
    /// <summary>Admins sehen alle Kameras und bekommen alle Status-Meldungen.</summary>
    internal const string AdminGroup = "admins";

    /// <summary>Status-Gruppe für eine Kamera. Mitglieder werden beim Verbinden und bei Rechte-Änderungen angepasst.</summary>
    internal static string CameraGroup(Guid cameraId) => $"camera:{cameraId}";

    internal static string AiGroup(Guid cameraId) => $"ai:{cameraId}";

    public override async Task OnConnectedAsync()
    {
        if (Context.User is { } user && access.UserId(user) is { } userId)
        {
            connections.Add(userId, Context.ConnectionId);
            try
            {
                if (access.IsAdmin(user))
                    await Groups.AddToGroupAsync(Context.ConnectionId, AdminGroup, Context.ConnectionAborted);
                else
                {
                    var initial = await access.AllowedCameraIdsAsync(user, Context.ConnectionAborted);
                    foreach (var cameraId in initial)
                        await Groups.AddToGroupAsync(Context.ConnectionId, CameraGroup(cameraId), Context.ConnectionAborted);
                    // Während des Verbindens können sich die Rechte geändert haben. Darum mit dem aktuellen Stand abgleichen.
                    var current = await access.AllowedCameraIdsAsync(user, Context.ConnectionAborted);
                    foreach (var cameraId in initial.Except(current))
                        await Groups.RemoveFromGroupAsync(Context.ConnectionId, CameraGroup(cameraId), Context.ConnectionAborted);
                    foreach (var cameraId in current.Except(initial))
                        await Groups.AddToGroupAsync(Context.ConnectionId, CameraGroup(cameraId), Context.ConnectionAborted);
                }
            }
            catch
            {
                connections.Remove(userId, Context.ConnectionId);
                throw;
            }
        }
        await base.OnConnectedAsync();
    }

    /// <summary>
    /// Live-Bild geöffnet: Rahmen dieser Kamera senden. In der Einzelansicht (<paramref name="focused"/>) prüft die KI
    /// auch ohne Bewegung; in der Übersicht nur, wenn sie ohnehin läuft. Erneuter Aufruf ändert nur die Ansicht.
    /// </summary>
    public async Task WatchAi(Guid cameraId, bool focused)
    {
        // Admins dürfen jede Kamera beobachten. Betrachter nur ihre eigenen Kameras.
        if (Context.User is not { } user || (!access.IsAdmin(user) && !await access.CanViewAsync(user, cameraId, Context.ConnectionAborted)))
            throw new HubException("forbidden");
        await Groups.AddToGroupAsync(Context.ConnectionId, AiGroup(cameraId), Context.ConnectionAborted);
        live.Watch(Context.ConnectionId, cameraId, focused);
        // Wurde der Zugriff zwischen Prüfung und Anmeldung entzogen? Dann die Beobachtung sofort zurücknehmen.
        if (!access.IsAdmin(user) && !await access.CanViewAsync(user, cameraId, Context.ConnectionAborted))
        {
            live.Unwatch(Context.ConnectionId, cameraId);
            await Groups.RemoveFromGroupAsync(Context.ConnectionId, AiGroup(cameraId), Context.ConnectionAborted);
            throw new HubException("forbidden");
        }
    }

    /// <summary>Live-Bild geschlossen.</summary>
    public async Task UnwatchAi(Guid cameraId)
    {
        live.Unwatch(Context.ConnectionId, cameraId);
        await Groups.RemoveFromGroupAsync(Context.ConnectionId, AiGroup(cameraId));
    }

    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        live.UnwatchAll(Context.ConnectionId);
        if (Context.User is { } user && access.UserId(user) is { } userId)
            connections.Remove(userId, Context.ConnectionId);
        await base.OnDisconnectedAsync(exception);
    }
}

/// <summary>Leitet Rahmen der KI an die Oberflächen weiter, die das Live-Bild der Kamera zeigen.</summary>
internal sealed class AiLiveBroadcaster(AiLiveDetections live, IHubContext<StatusHub> hub, ILogger<AiLiveBroadcaster> logger)
    : BackgroundService
{
    // Nur das neueste Ergebnis zählt: bei langsamer Verbindung ältere verwerfen
    private readonly Channel<(Guid Id, AiLiveFrame Frame)> queue = Channel.CreateBounded<(Guid, AiLiveFrame)>(
        new BoundedChannelOptions(32) { FullMode = BoundedChannelFullMode.DropOldest });

    public override Task StartAsync(CancellationToken cancellationToken)
    {
        live.Detected += OnDetected;
        return base.StartAsync(cancellationToken);
    }

    public override Task StopAsync(CancellationToken cancellationToken)
    {
        live.Detected -= OnDetected;
        return base.StopAsync(cancellationToken);
    }

    private void OnDetected(Guid id, AiLiveFrame frame) => queue.Writer.TryWrite((id, frame));

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await foreach (var (id, frame) in queue.Reader.ReadAllAsync(stoppingToken))
            {
                try
                {
                    await hub.Clients.Group(StatusHub.AiGroup(id)).SendAsync("detections", id, frame, stoppingToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogDebug(ex, "KI-Rahmen für {Camera} nicht gesendet", id);
                }
            }
        }
        catch (OperationCanceledException) { }
    }
}

/// <summary>Leitet Änderungen aus der <see cref="CameraStatusRegistry"/> der Reihe nach an den Hub weiter.</summary>
internal sealed class StatusBroadcaster(CameraStatusRegistry statuses, IHubContext<StatusHub> hub, ILogger<StatusBroadcaster> logger)
    : BackgroundService
{
    private readonly Channel<(Guid Id, CameraStatus? Status)> queue = Channel.CreateUnbounded<(Guid, CameraStatus?)>();

    public override Task StartAsync(CancellationToken cancellationToken)
    {
        statuses.Changed += OnChanged;
        return base.StartAsync(cancellationToken);
    }

    public override Task StopAsync(CancellationToken cancellationToken)
    {
        statuses.Changed -= OnChanged;
        return base.StopAsync(cancellationToken);
    }

    private void OnChanged(Guid id, CameraStatus? status) => queue.Writer.TryWrite((id, status));

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await foreach (var (id, status) in queue.Reader.ReadAllAsync(stoppingToken))
            {
                try
                {
                    // Admins bekommen alle Details. Betrachter bekommen nur die Meldung ohne interne Fehlertexte.
                    var adminStatus = status is null ? null : CameraEndpoints.CameraStatusDto.From(status);
                    await hub.Clients.Group(StatusHub.AdminGroup).SendAsync("status", id, adminStatus, stoppingToken);
                    var viewerStatus = status is null ? null : CameraEndpoints.CameraStatusDto.From(status, includeErrorDetails: false);
                    await hub.Clients.Group(StatusHub.CameraGroup(id)).SendAsync("status", id, viewerStatus, stoppingToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogWarning(ex, "Statusmeldung für {Camera} nicht gesendet", id);
                }
            }
        }
        catch (OperationCanceledException) { }
    }
}

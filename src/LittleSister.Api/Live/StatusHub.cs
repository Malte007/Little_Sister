using System.Threading.Channels;
using LittleSister.Api.Endpoints;
using LittleSister.Infrastructure.Ai;
using LittleSister.Infrastructure.Recording;
using Microsoft.AspNetCore.SignalR;

namespace LittleSister.Api.Live;

/// <summary>
/// Meldet Statusänderungen der Kameras sofort an alle angemeldeten Oberflächen.
/// Nachricht "status": Kamera-Id und neuer Status (null = Kamera gelöscht).
/// Nachricht "detections": Kamera-Id und Rahmen der KI, nur an Oberflächen, die das Live-Bild dieser Kamera zeigen (WatchAi).
/// </summary>
internal sealed class StatusHub(AiLiveDetections live) : Hub
{
    internal static string AiGroup(Guid cameraId) => $"ai:{cameraId}";

    /// <summary>
    /// Live-Bild geöffnet: Rahmen dieser Kamera senden. In der Einzelansicht (<paramref name="focused"/>) prüft die KI
    /// auch ohne Bewegung; in der Übersicht nur, wenn sie ohnehin läuft. Erneuter Aufruf ändert nur die Ansicht.
    /// </summary>
    public async Task WatchAi(Guid cameraId, bool focused)
    {
        await Groups.AddToGroupAsync(Context.ConnectionId, AiGroup(cameraId));
        live.Watch(Context.ConnectionId, cameraId, focused);
    }

    /// <summary>Live-Bild geschlossen.</summary>
    public async Task UnwatchAi(Guid cameraId)
    {
        live.Unwatch(Context.ConnectionId, cameraId);
        await Groups.RemoveFromGroupAsync(Context.ConnectionId, AiGroup(cameraId));
    }

    public override Task OnDisconnectedAsync(Exception? exception)
    {
        live.UnwatchAll(Context.ConnectionId);
        return base.OnDisconnectedAsync(exception);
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
                    await hub.Clients.All.SendAsync("status", id, status is null ? null : CameraEndpoints.CameraStatusDto.From(status), stoppingToken);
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

using System.Collections.Concurrent;
using System.Threading.Channels;
using LittleSister.Api.Endpoints;
using LittleSister.Core.Security;
using LittleSister.Infrastructure.Ai;
using LittleSister.Infrastructure.Faults;
using LittleSister.Infrastructure.Recording;
using LittleSister.Infrastructure.Security;
using Microsoft.AspNetCore.SignalR;

namespace LittleSister.Api.Live;

/// <summary>
/// Meldet Statusänderungen der Kameras sofort an alle angemeldeten Oberflächen, die die Kamera sehen dürfen.
/// Nachricht "status": Kamera-Id und neuer Status (null = Kamera gelöscht).
/// Nachricht "detections": Kamera-Id und Rahmen der KI, nur an Oberflächen, die das Live-Bild dieser Kamera zeigen (WatchAi).
/// Nachricht "access": Kamerarechte geändert; die Oberfläche lädt neu. Nötig, weil WebRTC-Bilder nach dem
/// Verbindungsaufbau direkt von go2rtc kommen und go2rtc einzelne Zuschauer nicht trennen kann.
/// Nachricht "faults": nur an Admins und ohne Inhalt; die Oberfläche holt die Störungen dann selbst.
/// </summary>
internal sealed class StatusHub(AiLiveDetections live, HubConnections connections, CameraAccess access) : Hub
{
    /// <summary>Alle außer Admins, denn nur sie können eingeschränkt sein.</summary>
    internal const string Viewers = "viewers";

    internal const string Admins = "admins";

    internal static string AiGroup(Guid cameraId) => $"ai:{cameraId}";

    /// <summary>
    /// Live-Bild geöffnet: Rahmen dieser Kamera senden. In der Einzelansicht (<paramref name="focused"/>) prüft die KI
    /// auch ohne Bewegung; in der Übersicht nur, wenn sie ohnehin läuft. Erneuter Aufruf ändert nur die Ansicht.
    /// </summary>
    public async Task WatchAi(Guid cameraId, bool focused)
    {
        if (Context.User is not { } user || !(await access.ForAsync(user)).CanSee(cameraId))
            return;
        await Groups.AddToGroupAsync(Context.ConnectionId, AiGroup(cameraId));
        live.Watch(Context.ConnectionId, cameraId, focused);
    }

    /// <summary>Live-Bild geschlossen.</summary>
    public async Task UnwatchAi(Guid cameraId)
    {
        live.Unwatch(Context.ConnectionId, cameraId);
        await Groups.RemoveFromGroupAsync(Context.ConnectionId, AiGroup(cameraId));
    }

    public override async Task OnConnectedAsync()
    {
        connections.Add(Context.ConnectionId, CameraAccess.UserId(Context.User));
        await Groups.AddToGroupAsync(Context.ConnectionId, Context.User?.IsInRole(Roles.Admin) == true ? Admins : Viewers);
        await base.OnConnectedAsync();
    }

    public override Task OnDisconnectedAsync(Exception? exception)
    {
        connections.Remove(Context.ConnectionId);
        live.UnwatchAll(Context.ConnectionId);
        return base.OnDisconnectedAsync(exception);
    }
}

/// <summary>Welche offene Verbindung zu welchem Benutzer gehört, um Meldungen gesperrter Kameras auszulassen.</summary>
internal sealed class HubConnections(CameraAccess access)
{
    private readonly ConcurrentDictionary<string, Guid?> users = new();

    public void Add(string connectionId, Guid? userId) => users[connectionId] = userId;

    public void Remove(string connectionId) => users.TryRemove(connectionId, out _);

    /// <summary>Verbindungen von Benutzern, für die diese Kamera unsichtbar ist.</summary>
    public async ValueTask<IReadOnlyList<string>> HiddenForAsync(Guid cameraId, CancellationToken ct)
    {
        var hidden = await access.HiddenForAsync(cameraId, ct);
        return hidden.Count == 0 ? [] : [.. users.Where(c => c.Value is { } id && hidden.Contains(id)).Select(c => c.Key)];
    }
}

/// <summary>Leitet Rahmen der KI an die Oberflächen weiter, die das Live-Bild der Kamera zeigen.</summary>
internal sealed class AiLiveBroadcaster(
    AiLiveDetections live, IHubContext<StatusHub> hub, HubConnections connections, ILogger<AiLiveBroadcaster> logger)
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
                    await hub.Clients.GroupExcept(StatusHub.AiGroup(id), await connections.HiddenForAsync(id, stoppingToken)).SendAsync("detections", id, frame, stoppingToken);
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
internal sealed class StatusBroadcaster(
    CameraStatusRegistry statuses, IHubContext<StatusHub> hub, HubConnections connections, CameraAccess access, FaultMonitor faults,
    ILogger<StatusBroadcaster> logger)
    : BackgroundService
{
    private readonly Channel<(Guid Id, CameraStatus? Status)> queue = Channel.CreateUnbounded<(Guid, CameraStatus?)>();

    public override Task StartAsync(CancellationToken cancellationToken)
    {
        statuses.Changed += OnChanged;
        access.Changed += OnAccessChanged;
        faults.Changed += OnFaultsChanged;
        return base.StartAsync(cancellationToken);
    }

    public override Task StopAsync(CancellationToken cancellationToken)
    {
        statuses.Changed -= OnChanged;
        access.Changed -= OnAccessChanged;
        faults.Changed -= OnFaultsChanged;
        return base.StopAsync(cancellationToken);
    }

    private void OnAccessChanged() => _ = SendAsync(StatusHub.Viewers, "access");

    private void OnFaultsChanged() => _ = SendAsync(StatusHub.Admins, "faults");

    private async Task SendAsync(string group, string message)
    {
        try
        {
            await hub.Clients.Group(group).SendAsync(message);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Nachricht {Message} nicht an die Oberflächen gesendet", message);
        }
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
                    await hub.Clients.AllExcept(await connections.HiddenForAsync(id, stoppingToken)).SendAsync("status", id, status is null ? null : CameraEndpoints.CameraStatusDto.From(status), stoppingToken);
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

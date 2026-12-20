using LittleSister.Infrastructure.Ai;
using Microsoft.AspNetCore.SignalR;

namespace LittleSister.Api.Live;

/// <summary>
/// Passt offene SignalR-Verbindungen an, wenn sich Kamera-Rechte ändern.
/// Entzogene Kameras verlassen die Status-Gruppe und die KI-Beobachtung.
/// Neue Kameras kommen dazu. Die Oberfläche bekommt "permissionsChanged" und lädt neu.
/// </summary>
internal sealed class CameraAccessHubSync(
    IHubContext<StatusHub> hub, CameraHubConnections connections, AiLiveDetections live, LiveRelayRegistry relays,
    ILogger<CameraAccessHubSync> logger)
{
    public async Task ApplyAsync(
        Guid userId, IReadOnlyCollection<Guid> revoked, IReadOnlyCollection<Guid> granted,
        bool revokeAdmin = false, bool forgetConnections = false)
    {
        // Offene Live-Streams sofort trennen. Das gilt für entzogene Kameras und für gelöschte Benutzer.
        if (forgetConnections)
            relays.AbortUser(userId);
        else
            relays.Abort(userId, revoked);

        // Die Rechte sind schon gespeichert. Ein Abbruch der Admin-Anfrage darf das Anpassen nicht stoppen.
        foreach (var connectionId in connections.ForUser(userId))
        {
            try
            {
                if (revokeAdmin)
                    await hub.Groups.RemoveFromGroupAsync(connectionId, StatusHub.AdminGroup, CancellationToken.None);
                foreach (var cameraId in revoked)
                {
                    await hub.Groups.RemoveFromGroupAsync(connectionId, StatusHub.CameraGroup(cameraId), CancellationToken.None);
                    await hub.Groups.RemoveFromGroupAsync(connectionId, StatusHub.AiGroup(cameraId), CancellationToken.None);
                    live.Unwatch(connectionId, cameraId);
                }
                foreach (var cameraId in granted)
                    await hub.Groups.AddToGroupAsync(connectionId, StatusHub.CameraGroup(cameraId), CancellationToken.None);
                await hub.Clients.Client(connectionId).SendAsync("permissionsChanged", CancellationToken.None);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "SignalR-Verbindung {Connection} konnte nicht aktualisiert werden", connectionId);
            }
        }

        if (forgetConnections)
            connections.RemoveUser(userId);
    }
}

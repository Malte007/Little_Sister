using System.Collections.Frozen;
using System.Security.Claims;
using LittleSister.Core.Security;
using LittleSister.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LittleSister.Infrastructure.Security;

/// <summary>Was ein bestimmter Benutzer sehen darf.</summary>
public readonly struct CameraRights(Guid? userId, bool isAdmin, FrozenDictionary<(Guid User, Guid Camera), bool> limits)
{
    /// <summary>Kamera sichtbar: Live-Bild, Status, Name.</summary>
    public bool CanSee(Guid cameraId) =>
        isAdmin || (userId is { } id && (!limits.TryGetValue((id, cameraId), out var live) || live));

    /// <summary>Aufnahmen, Vorschaubilder, Ereignisse und Export.</summary>
    public bool CanSeeRecordings(Guid cameraId) =>
        isAdmin || (userId is { } id && !limits.ContainsKey((id, cameraId)));
}

/// <summary>
/// Kamerarechte aller Benutzer. Die wenigen Einschränkungen liegen im Speicher, damit nicht jedes
/// Videosegment und jede Statusmeldung eine Datenbankabfrage kostet.
/// </summary>
public sealed class CameraAccess(IServiceScopeFactory scopes) : IDisposable
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private volatile FrozenDictionary<(Guid User, Guid Camera), bool>? limits;

    /// <summary>Rechte haben sich geändert; offene Live-Verbindungen prüfen sich daraufhin neu.</summary>
    public event Action? Changed;

    public async ValueTask<CameraRights> ForAsync(ClaimsPrincipal user, CancellationToken ct = default) =>
        new(UserId(user), user.IsInRole(Roles.Admin), limits ?? await LoadAsync(reload: false, ct));

    /// <summary>Benutzer, für die diese Kamera unsichtbar ist.</summary>
    public async ValueTask<IReadOnlySet<Guid>> HiddenForAsync(Guid cameraId, CancellationToken ct = default) =>
        (limits ?? await LoadAsync(reload: false, ct)).Where(l => l.Key.Camera == cameraId && !l.Value).Select(l => l.Key.User).ToHashSet();

    /// <summary>Nach dem Speichern von Einschränkungen aufrufen.</summary>
    public async Task ReloadAsync()
    {
        // Bewusst ohne Abbruch: Gespeicherte Rechte müssen gelten, auch wenn der Browser die Anfrage schon beendet hat
        await LoadAsync(reload: true, CancellationToken.None);
        Changed?.Invoke();
    }

    public static Guid? UserId(ClaimsPrincipal? user) =>
        Guid.TryParse(user?.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;

    private async Task<FrozenDictionary<(Guid User, Guid Camera), bool>> LoadAsync(bool reload, CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            if (!reload && limits is { } known)
                return known;
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<LittleSisterDbContext>();
            var rows = await db.UserCameraLimits.AsNoTracking().ToListAsync(ct);
            return limits = rows.ToFrozenDictionary(l => (l.UserId, l.CameraId), l => l.Live);
        }
        finally
        {
            gate.Release();
        }
    }

    public void Dispose() => gate.Dispose();
}

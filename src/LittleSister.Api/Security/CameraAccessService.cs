using System.Security.Claims;
using LittleSister.Core.Cameras;
using LittleSister.Core.Security;
using LittleSister.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace LittleSister.Api.Security;

/// <summary>
/// Prüft Kamera-Rechte für die aktuelle Anfrage. Admins sehen immer alle Kameras.
/// Betrachter sehen nur Kameras aus <see cref="Infrastructure.Identity.UserCameraAccess"/>.
/// Die Rechte kommen bei jedem Aufruf aus der Datenbank. Sie gelten darum sofort.
/// </summary>
internal sealed class CameraAccessService(LittleSisterDbContext db)
{
    public bool IsAdmin(ClaimsPrincipal user) => user.IsInRole(Roles.Admin);

    public Guid? UserId(ClaimsPrincipal user) =>
        Guid.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;

    /// <summary>Kameras, die der Benutzer sehen darf. Unbekannte und fremde Kameras fehlen in der Liste.</summary>
    public IQueryable<Camera> VisibleCameras(ClaimsPrincipal user)
    {
        IQueryable<Camera> query = db.Cameras.AsNoTracking();
        if (IsAdmin(user))
            return query;

        if (UserId(user) is not { } userId)
            return query.Where(_ => false);

        return query.Where(c => db.UserCameraAccess.Any(a => a.UserId == userId && a.CameraId == c.Id));
    }

    public async Task<bool> CanViewAsync(ClaimsPrincipal user, Guid cameraId, CancellationToken ct = default)
    {
        if (IsAdmin(user))
            return await db.Cameras.AsNoTracking().AnyAsync(c => c.Id == cameraId, ct);

        if (UserId(user) is not { } userId)
            return false;

        // Der Fremdschlüssel zeigt auf Cameras. Eine Freigabe gehört also immer zu einer vorhandenen Kamera.
        return await db.UserCameraAccess.AsNoTracking().AnyAsync(a => a.UserId == userId && a.CameraId == cameraId, ct);
    }

    public async Task<IReadOnlySet<Guid>> AllowedCameraIdsAsync(ClaimsPrincipal user, CancellationToken ct = default)
    {
        if (IsAdmin(user))
            return (await db.Cameras.AsNoTracking().Select(c => c.Id).ToListAsync(ct)).ToHashSet();

        if (UserId(user) is not { } userId)
            return new HashSet<Guid>();

        return (await db.UserCameraAccess.AsNoTracking().Where(a => a.UserId == userId).Select(a => a.CameraId).ToListAsync(ct)).ToHashSet();
    }

    /// <summary>Kameras mit Aufnahme-Recht: Schlüssel ist die Kamera-ID, Wert sagt Ja oder Nein.</summary>
    public async Task<IReadOnlyDictionary<Guid, bool>> AllowedCameraRecordingsAsync(ClaimsPrincipal user, CancellationToken ct = default)
    {
        if (IsAdmin(user))
            return await db.Cameras.AsNoTracking().ToDictionaryAsync(c => c.Id, _ => true, ct);

        if (UserId(user) is not { } userId)
            return new Dictionary<Guid, bool>();

        return await db.UserCameraAccess.AsNoTracking().Where(a => a.UserId == userId)
            .ToDictionaryAsync(a => a.CameraId, a => a.CanViewRecordings, ct);
    }

    /// <summary>Darf der Benutzer Aufnahmen von dieser Kamera sehen? Admins immer, Betrachter nur mit Freigabe.</summary>
    public async Task<bool> CanViewRecordingsAsync(ClaimsPrincipal user, Guid cameraId, CancellationToken ct = default)
    {
        if (IsAdmin(user))
            return await db.Cameras.AsNoTracking().AnyAsync(c => c.Id == cameraId, ct);

        if (UserId(user) is not { } userId)
            return false;

        return await db.UserCameraAccess.AsNoTracking()
            .AnyAsync(a => a.UserId == userId && a.CameraId == cameraId && a.CanViewRecordings, ct);
    }
}

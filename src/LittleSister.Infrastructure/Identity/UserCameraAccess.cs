namespace LittleSister.Infrastructure.Identity;

/// <summary>Eine Kamera für einen Betrachter. Admins sehen immer alle Kameras.</summary>
public sealed class UserCameraAccess
{
    public Guid UserId { get; set; }
    public Guid CameraId { get; set; }

    /// <summary>Darf der Betrachter für diese Kamera auch Aufnahmen sehen?</summary>
    public bool CanViewRecordings { get; set; }
}

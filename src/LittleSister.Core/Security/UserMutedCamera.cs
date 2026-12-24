namespace LittleSister.Core.Security;

/// <summary>Kamera, von der ein Benutzer keine Mails möchte; ohne Eintrag bekommt er sie.</summary>
public sealed class UserMutedCamera
{
    public Guid UserId { get; set; }
    public Guid CameraId { get; set; }
}

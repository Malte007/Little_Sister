namespace LittleSister.Core.Security;

/// <summary>
/// Einschränkung eines Betrachters für eine Kamera. Ohne Eintrag darf er alles ansehen: Neue Benutzer und neue
/// Kameras sind deshalb ohne weiteres Zutun freigegeben. Für Admins gelten keine Einschränkungen.
/// </summary>
public sealed class UserCameraLimit
{
    public Guid UserId { get; set; }

    public Guid CameraId { get; set; }

    /// <summary>true: Live-Bild erlaubt, nur die Aufnahmen sind gesperrt. false: Die Kamera ist unsichtbar.</summary>
    public bool Live { get; set; }
}

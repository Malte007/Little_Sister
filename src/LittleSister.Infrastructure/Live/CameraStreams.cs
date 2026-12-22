using LittleSister.Core.Cameras;
using LittleSister.Infrastructure.Security;
using Microsoft.Extensions.Options;

namespace LittleSister.Infrastructure.Live;

/// <summary>
/// Liefert die Adresse, über die Aufnahme, Bild- und KI-Erkennung einen Kamerastream lesen.
/// Mit <see cref="Camera.SingleConnection"/> holen alle das Bild bei go2rtc ab (RTSP nur auf 127.0.0.1),
/// sodass zur Kamera je Stream nur eine Verbindung besteht (Issue #59). Sonst direkt von der Kamera.
/// </summary>
public sealed class CameraStreams(
    CameraCredentialProtector credentials, Go2rtcCredentials go2rtc, LiveStatus status, IOptions<LittleSisterOptions> options)
{
    /// <summary>Adresse samt Zugangsdaten; <paramref name="main"/> = Hauptstream, sonst Substream (ersatzweise Hauptstream).</summary>
    public string Url(Camera camera, bool main)
    {
        if (UsesRelay(camera))
        {
            var (relay, username, password) = Relay(camera, main);
            return StreamUrl.WithCredentials(relay, username, password);
        }
        var url = main || camera.SubStreamUrl is null ? camera.MainStreamUrl : camera.SubStreamUrl;
        return StreamUrl.WithCredentials(url, camera.Username, credentials.Unprotect(camera.ProtectedPassword));
    }

    /// <summary>
    /// Über go2rtc, wenn eingestellt. Lässt go2rtc sich nicht nutzen (fehlt, startet nicht, Port belegt), wird direkt
    /// verbunden, damit die Aufnahme trotzdem läuft.
    /// Fällt go2rtc nur kurz aus, bleibt es beim Umweg: sonst hielte die Aufnahme die einzige Verbindung fest.
    /// </summary>
    public bool UsesRelay(Camera camera) => camera.SingleConnection && status.RelayAvailable;

    /// <summary>go2rtc-Adresse ohne Zugangsdaten plus Anmeldung, z. B. für die Stream-Prüfung im Kameraformular.</summary>
    public (string Url, string Username, string Password) Relay(Camera camera, bool main) =>
        (RelayUrl(options.Value.Live.RtspPort, camera, main), go2rtc.Username, go2rtc.Password);

    /// <summary>RTSP-Adresse des passenden go2rtc-Streams (ohne Zugangsdaten), Namen wie in <see cref="LiveSupervisor"/>.</summary>
    public static string RelayUrl(int port, Camera camera, bool main) =>
        $"rtsp://127.0.0.1:{port}/{(main && camera.SubStreamUrl is not null ? LiveStreams.HdName(camera.Id) : LiveStreams.Name(camera.Id))}";
}

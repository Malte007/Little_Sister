using LittleSister.Core.Cameras;
using LittleSister.Infrastructure.Live;

namespace LittleSister.Infrastructure.Recording;

/// <summary>Liefert die ffmpeg-Eingabeparameter für eine Kamera.</summary>
public interface ICameraInputFactory
{
    IReadOnlyList<string> CreateInputArguments(Camera camera);
}

/// <summary>Standard: Hauptstream per RTSP über TCP (stabiler als UDP im WLAN) mit Zeitlimit bei Verbindungsabbruch, direkt oder über go2rtc.</summary>
public sealed class RtspInputFactory(CameraStreams streams) : ICameraInputFactory
{
    public IReadOnlyList<string> CreateInputArguments(Camera camera) =>
    [
        "-rtsp_transport", "tcp",
        // Nach 10 s ohne Daten bricht ffmpeg ab, der Recorder startet neu (Angabe in Mikrosekunden)
        "-timeout", "10000000",
        "-i", streams.Url(camera, main: true),
    ];
}

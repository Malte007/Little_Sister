namespace LittleSister.Infrastructure.Live;

/// <summary>Ob die Live-Ansicht gerade bereitsteht; Fehler als Code für die Oberfläche.</summary>
public sealed record LiveState(bool Available, string? Error = null);

public sealed class LiveStatus
{
    private volatile LiveState state = new(false, "starting");

    private volatile bool relayAvailable = true;

    public LiveState Current => state;

    /// <summary>
    /// Ob Aufnahme und Erkennung ihr Bild bei go2rtc holen können. Erst false, wenn go2rtc sich nicht starten lässt
    /// oder sein RTSP-Port belegt ist; ein kurzer Ausfall (Absturz mit Neustart) ändert nichts.
    /// </summary>
    public bool RelayAvailable
    {
        get => relayAvailable;
        set => relayAvailable = value;
    }

    public void Set(LiveState value) => state = value;
}

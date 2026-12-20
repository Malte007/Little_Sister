namespace LittleSister.Core.Cameras;

/// <summary>Eine eingebundene Kamera mit Stream-Adressen und Speicherregeln.</summary>
public sealed class Camera
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public string Name { get; set; } = "";

    /// <summary>Hauptstream (volle Auflösung) für die Aufnahme, ohne Zugangsdaten in der URL.</summary>
    public string MainStreamUrl { get; set; } = "";

    /// <summary>Substream (geringe Auflösung) für Live-Kacheln und Vorschaubilder; optional.</summary>
    public string? SubStreamUrl { get; set; }

    public string? Username { get; set; }

    /// <summary>Passwort, verschlüsselt per Data Protection; nie im Klartext gespeichert oder ausgeliefert.</summary>
    public string? ProtectedPassword { get; set; }

    /// <summary>ONVIF-Geräteadresse, falls die Kamera per ONVIF eingebunden wurde.</summary>
    public string? OnvifAddress { get; set; }

    public string? Manufacturer { get; set; }

    public string? Model { get; set; }

    /// <summary>Aus, dauernd oder nur bei Bewegung.</summary>
    public RecordingMode RecordingMode { get; set; } = RecordingMode.Continuous;

    /// <summary>Woher die Bewegung kommt: aus dem Bild (Little Sister) oder als ONVIF-Ereignis der Kamera.</summary>
    public MotionDetection MotionDetection { get; set; } = MotionDetection.Video;

    /// <summary>Empfindlichkeit der Bilderkennung, 1 (grob) bis 100 (sehr empfindlich).</summary>
    public int MotionSensitivity { get; set; } = 50;

    /// <summary>Erkennungsbereiche für die Bilderkennung (siehe <see cref="Cameras.MotionZones"/>); null = ganzes Bild.</summary>
    public string? MotionZones { get; set; }

    /// <summary>
    /// ONVIF: nur Objektmeldungen der Kamera-KI auslösen lassen (Gruppen kommagetrennt, siehe <see cref="OnvifObjects"/>);
    /// leer = jede Bewegungsmeldung wie bisher.
    /// </summary>
    public string OnvifObjects { get; set; } = "";

    /// <summary>KI-Erkennung: Objektarten (COCO-Namen, kommagetrennt), die eine Aufnahme auslösen.</summary>
    public string AiObjects { get; set; } = AiDefaults.Objects;

    /// <summary>KI-Erkennung: Mindestsicherheit als Stufe (niedrig/mittel/hoch).</summary>
    public AiSensitivity AiSensitivity { get; set; } = AiSensitivity.Medium;

    /// <summary>KI-Erkennung: geprüfte Bilder pro Sekunde während einer Bewegung.</summary>
    public int AiFramesPerSecond { get; set; } = AiDefaults.FramesPerSecond;

    /// <summary>KI-Erkennung: Mindestanteil (Prozent) des Rahmens, der im Erkennungsbereich liegen muss.</summary>
    public int AiMinOverlapPercent { get; set; } = AiDefaults.MinOverlapPercent;

    /// <summary>KI-Erkennung: Hauptstream statt Substream prüfen (erkennt Kleines besser, kostet mehr).</summary>
    public bool AiUseMainStream { get; set; }

    /// <summary>
    /// Nur eine Verbindung zur Kamera: Aufnahme, Bild- und KI-Erkennung holen das Bild bei go2rtc statt direkt.
    /// Nötig für Kameras, die nur einen Abruf gleichzeitig erlauben; Standard an.
    /// </summary>
    public bool SingleConnection { get; set; } = true;

    /// <summary>Bei Bewegung: so viele Sekunden vor dem Ereignis aufheben.</summary>
    public int PreRollSeconds { get; set; } = 10;

    /// <summary>Bei Bewegung: so viele Sekunden nach dem Ende des Ereignisses aufheben.</summary>
    public int PostRollSeconds { get; set; } = 30;

    /// <summary>Läuft für diese Kamera ein Recorder?</summary>
    public bool RecordingEnabled => RecordingMode != RecordingMode.Off;

    /// <summary>Drehung des Bildes im Uhrzeigersinn (0, 90, 180, 270); wird nur angezeigt, nie umgerechnet.</summary>
    public int Rotation { get; set; }

    /// <summary>Speicherkontingent dieser Kamera in GB.</summary>
    public double QuotaGb { get; set; } = 200;

    /// <summary>Maximale Aufbewahrung in Tagen (Datenschutz); null = nur Kontingent zählt.</summary>
    public int? MaxRetentionDays { get; set; }

    public DateTimeOffset CreatedAtUtc { get; set; }

    /// <summary>Gruppe in der Startansicht; null = ohne Gruppe.</summary>
    public Guid? GroupId { get; set; }

    /// <summary>Position in der Startansicht und in Listen (aufsteigend, bei Gleichstand nach Name).</summary>
    public int SortOrder { get; set; }

    /// <summary>Kachelgröße in der Startansicht.</summary>
    public TileSize TileSize { get; set; } = TileSize.Normal;

    /// <summary>In der Startansicht ausgeblendet; Aufnahme, Live-Einzelansicht und Wiedergabe bleiben.</summary>
    public bool HiddenOnHome { get; set; }

    public long QuotaBytes => (long)(QuotaGb * 1024 * 1024 * 1024);
}

/// <summary>Aufnahmeart einer Kamera.</summary>
public enum RecordingMode
{
    Off,
    Continuous,
    /// <summary>Aufgenommen wird nur bei Bewegung samt Vor- und Nachlauf; ohne Vorlauf läuft der Stream nur während der Bewegung.</summary>
    Motion,
}

/// <summary>Quelle der Bewegungserkennung.</summary>
public enum MotionDetection
{
    /// <summary>Little Sister vergleicht die Bilder des Substreams; geht mit jeder Kamera.</summary>
    Video,
    /// <summary>Die Kamera meldet Bewegung per ONVIF-Ereignis.</summary>
    Onvif,
    /// <summary>Bilderkennung als Vorfilter, danach prüft die KI, ob ein gewähltes Objekt im Bild ist.</summary>
    Ai,
}

/// <summary>Stufen der Mindestsicherheit für die KI-Erkennung.</summary>
public enum AiSensitivity
{
    /// <summary>Nur sehr sichere Erkennungen (70 %): wenige Fehlalarme.</summary>
    Low,
    /// <summary>Ausgewogen (50 %).</summary>
    Medium,
    /// <summary>Auch unsichere Erkennungen (35 %): verpasst weniger, mehr Fehlalarme.</summary>
    High,
}

/// <summary>Startwerte und Grenzen der KI-Einstellungen je Kamera (Pflichtenheft F05–F08).</summary>
public static class AiDefaults
{
    /// <summary>Personen und Fahrzeuge.</summary>
    public const string Objects = "person,car,truck,bus,motorcycle,bicycle";
    public const int FramesPerSecond = 2, MinFramesPerSecond = 1, MaxFramesPerSecond = 10;

    /// <summary>Mindestens so viele Bilder pro Sekunde, solange jemand das Live-Bild ansieht (Rahmen folgen flüssiger).</summary>
    public const int LiveFramesPerSecond = 5;
    public const int MinOverlapPercent = 30;

    /// <summary>Mindestsicherheit (0–1) je Stufe.</summary>
    public static float MinConfidence(AiSensitivity sensitivity) => sensitivity switch
    {
        AiSensitivity.Low => 0.70f,
        AiSensitivity.High => 0.35f,
        _ => 0.50f,
    };

    /// <summary>Zerlegt die gespeicherte Liste in einzelne Objektarten.</summary>
    public static IReadOnlyList<string> ParseObjects(string? objects) =>
        (objects ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct().ToList();
}

/// <summary>
/// Objektmeldungen, die manche Kameras mit eigener KI per ONVIF schicken (z. B. Reolink
/// "tns1:RuleEngine/MyRuleDetector/PeopleDetect"). Zugeordnet wird über Stichwörter im Thema.
/// </summary>
public static class OnvifObjects
{
    /// <summary>Gruppen wie bei der KI-Erkennung, je mit den Stichwörtern im Ereignisthema.</summary>
    public static readonly IReadOnlyDictionary<string, string[]> Groups = new Dictionary<string, string[]>
    {
        ["persons"] = ["People", "Person", "Human", "FaceDetect"],
        ["vehicles"] = ["Vehicle"],
        ["animals"] = ["DogCat", "Animal"],
    };

    /// <summary>Gruppe einer Meldung anhand ihres Themas; null = keine Objektmeldung.</summary>
    public static string? GroupOf(string topic) =>
        Groups.FirstOrDefault(g => g.Value.Any(k => topic.Contains(k, StringComparison.OrdinalIgnoreCase))).Key;

    /// <summary>Zerlegt die gespeicherte Liste; leer = jede Bewegung.</summary>
    public static IReadOnlyList<string> Parse(string? groups) => AiDefaults.ParseObjects(groups);

    /// <summary>Nur bekannte Gruppen sind erlaubt.</summary>
    public static bool IsValid(string? groups) => Parse(groups).All(Groups.ContainsKey);
}

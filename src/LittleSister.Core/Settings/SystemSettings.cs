namespace LittleSister.Core.Settings;

/// <summary>Globale Einstellungen der Installation; es gibt genau einen Datensatz.</summary>
public sealed class SystemSettings
{
    /// <summary>Fester Schlüssel des einzigen Datensatzes.</summary>
    public const int SingletonId = 1;

    public int Id { get; set; } = SingletonId;

    /// <summary>Sprache der Oberfläche, z. B. "de" oder "en".</summary>
    public string Language { get; set; } = SupportedLanguages.Default;

    /// <summary>IANA-Zeitzone für die Anzeige, z. B. "Europe/Berlin". Gespeichert wird immer in UTC.</summary>
    public string TimeZoneId { get; set; } = "UTC";

    /// <summary>Absoluter Pfad, unter dem die Aufnahmen abgelegt werden.</summary>
    public string RecordingsPath { get; set; } = "";

    /// <summary>Globale Freispeichergrenze in GB: wird sie unterschritten, löscht der Ringspeicher die ältesten Aufnahmen.</summary>
    public double MinFreeGb { get; set; } = 10;

    /// <summary>Vorschaubilder für die Zeitleiste erzeugen; ausgeschaltet spart das etwas Rechenzeit.</summary>
    public bool ThumbnailsEnabled { get; set; } = true;

    /// <summary>KI-Erkennung global eingeschaltet; aus = Kameras mit KI nehmen bei jeder Bewegung auf.</summary>
    public bool AiEnabled { get; set; }

    /// <summary>Gewähltes KI-Modell (Kennung im Modellordner); null = noch keins gewählt.</summary>
    public string? AiModelId { get; set; }

    /// <summary>Hardware für die KI: "Auto" (Intel-Grafik, sonst CPU), "GPU" oder "CPU".</summary>
    public string AiDevice { get; set; } = "Auto";

    /// <summary>Wo die KI rechnet: <see cref="AiEngines.Builtin"/> (OpenVINO in Little Sister) oder <see cref="AiEngines.External"/> (KI-Server).</summary>
    public string AiEngine { get; set; } = AiEngines.Builtin;

    /// <summary>Adresse des KI-Servers (Open Inference Protocol / KServe V2), z. B. http://unraid:8000.</summary>
    public string? AiExternalUrl { get; set; }

    /// <summary>Modellname auf dem KI-Server.</summary>
    public string? AiExternalModel { get; set; }

    /// <summary>Spalten der Startansicht: 0 = automatisch, sonst 2, 3 oder 4 (siehe Cameras.HomeColumns).</summary>
    public int HomeColumns { get; set; }

    /// <summary>Ausführliches Protokoll (Stufe Debug) für Little Sister; hat Vorrang vor appsettings/Umgebungsvariablen.</summary>
    public bool DebugLogging { get; set; }

    /// <summary>Hauptschalter für Benachrichtigungen per E-Mail.</summary>
    public bool MailEnabled { get; set; }

    /// <summary>Mailserver (SMTP), z. B. smtp.example.com.</summary>
    public string? SmtpHost { get; set; }

    public int SmtpPort { get; set; } = 587;

    /// <summary>Verschlüsselung zum Mailserver, siehe <see cref="SmtpSecurity"/>.</summary>
    public string SmtpSecurity { get; set; } = Settings.SmtpSecurity.Auto;

    public string? SmtpUsername { get; set; }

    /// <summary>Verschlüsseltes SMTP-Passwort; verlässt den Server nie und gehört nie ins Protokoll.</summary>
    public string? SmtpProtectedPassword { get; set; }

    /// <summary>Absenderadresse der Mails.</summary>
    public string? MailFrom { get; set; }

    /// <summary>So viele Minuten kommt nach einer Mail keine weitere von derselben Kamera.</summary>
    public int MailLockMinutes { get; set; } = 5;

    /// <summary>Größte einstellbare Verzögerung für <see cref="MailPhotoDelaySeconds"/>.</summary>
    public const int MaxMailPhotoDelaySeconds = 60;

    /// <summary>So viele Sekunden nach Beginn der Aufnahme entsteht das Foto (und damit die Mail), auch wenn sie dann schon zu Ende ist.</summary>
    public int MailPhotoDelaySeconds { get; set; }

    /// <summary>KI-Rahmen ins Foto der Mail zeichnen.</summary>
    public bool MailDrawBoxes { get; set; }

    /// <summary>Eine Mail an alle per BCC statt einer eigenen Mail je Benutzer.</summary>
    public bool MailBcc { get; set; } = true;

    /// <summary>Störungen (Kamera offline, Speicher voll …) per Mail an die Admins melden.</summary>
    public bool MailSystemFaults { get; set; } = true;

    /// <summary>Nach so vielen Minuten ohne Verbindung gilt eine Kamera als offline (Mail und Warnzeichen).</summary>
    public int MailOfflineMinutes { get; set; } = 5;

    /// <summary>Zeitpunkt, zu dem die Ersteinrichtung abgeschlossen wurde.</summary>
    public DateTimeOffset SetupCompletedAtUtc { get; set; }
}

/// <summary>Mögliche Werte für <see cref="SystemSettings.SmtpSecurity"/>.</summary>
public static class SmtpSecurity
{
    /// <summary>Port 465 mit TLS, sonst STARTTLS; ohne Verschlüsselung wird kein Passwort gesendet.</summary>
    public const string Auto = "Auto";
    public const string Ssl = "Ssl", StartTls = "StartTls", None = "None";

    public static readonly string[] All = [Auto, Ssl, StartTls, None];
}

/// <summary>Mögliche Werte für <see cref="SystemSettings.AiEngine"/>.</summary>
public static class AiEngines
{
    public const string Builtin = "Builtin", External = "External";

    public static readonly string[] All = [Builtin, External];
}

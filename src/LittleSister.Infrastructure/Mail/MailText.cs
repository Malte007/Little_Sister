using System.Globalization;
using System.Net;
using LittleSister.Infrastructure.Ai;
using LittleSister.Infrastructure.Faults;
using LittleSister.Infrastructure.Storage;

namespace LittleSister.Infrastructure.Mail;

/// <summary>Betreff und Text der Mails in der Sprache der Installation.</summary>
public sealed record MailText(string Subject, string Plain, string Html)
{
    /// <summary>Kennung des Fotos im HTML-Teil.</summary>
    public const string PhotoId = "foto";

    // Dieselben Objektarten, die auch die Oberfläche übersetzt; andere erscheinen mit ihrer englischen Bezeichnung
    private static readonly Dictionary<string, string> GermanLabels = new(StringComparer.OrdinalIgnoreCase)
    {
        ["person"] = "Person", ["car"] = "Auto", ["truck"] = "Lkw", ["bus"] = "Bus", ["motorcycle"] = "Motorrad",
        ["bicycle"] = "Fahrrad", ["cat"] = "Katze", ["dog"] = "Hund", ["bird"] = "Vogel",
    };

    /// <summary>Mail zu einer beginnenden Aufnahme; <paramref name="match"/> null = einfache Bewegung.</summary>
    public static MailText Recording(string language, string camera, DateTimeOffset localTime, AiMatch? match, bool photo)
    {
        var german = IsGerman(language);
        // Je Objektart die sicherste auslösende Erkennung
        var found = match?.Boxes.Where(b => b.Counts).GroupBy(b => b.Label)
            .Select(g => (Name: Label(g.Key, german), Confidence: g.Max(b => b.Confidence)))
            .OrderByDescending(f => f.Confidence).ToList() ?? [];

        var motion = german ? "Bewegung" : "Motion";
        var what = found.Count == 0 ? motion : string.Join(", ", found.Select(f => $"{f.Name} ({Math.Round(f.Confidence * 100)} %)"));
        var subject = $"{(found.Count == 0 ? motion : found[0].Name)} {(german ? "erkannt" : "detected")} – {camera}";
        var time = Time(localTime, german, ":ss");
        (string Name, string Value)[] lines = german
            ? [("Kamera", camera), ("Zeit", time), ("Erkannt", what)]
            : [("Camera", camera), ("Time", time), ("Detected", what)];
        var footer = german
            ? "Mails abbestellen: in Little Sister unter Einstellungen, Benachrichtigung."
            : "Unsubscribe: in Little Sister under Settings, Notifications.";
        return Build(subject, lines, footer, photo);
    }

    /// <summary>Mail an die Admins: Eine Störung hat begonnen.</summary>
    public static MailText FaultBegan(string language, Fault fault, DateTimeOffset localSince, string recordingsPath, StorageShortage? shortage)
    {
        var german = IsGerman(language);
        string T(string de, string en) => german ? de : en;
        (string, string) since = (T("Seit", "Since"), Time(localSince, german));
        return fault.Kind switch
        {
            FaultKind.CameraOffline => Build(T($"Kamera offline – {fault.Camera}", $"Camera offline – {fault.Camera}"),
                [(T("Kamera", "Camera"), fault.Camera ?? ""), since, (T("Grund", "Reason"), Reason(fault.Reason, german) ?? T("Keine Verbindung zur Kamera", "No connection to the camera"))],
                SystemFooter(german), false),
            FaultKind.RecordingsUnavailable => Build(T("Aufnahmeordner nicht erreichbar", "Recordings folder unavailable"),
                [(T("Ordner", "Folder"), recordingsPath), since, (T("Folge", "Effect"), T("Es wird gerade nichts aufgenommen.", "Nothing is being recorded."))],
                SystemFooter(german), false),
            FaultKind.StorageFull => Build(T("Speicher voll", "Storage full"),
                shortage is null
                    ? [since, (T("Folge", "Effect"), T("Es wird gerade nichts aufgenommen.", "Nothing is being recorded."))]
                    : [since, (T("Frei", "Free"), Gigabytes(shortage.FreeBytes, german)), (T("Grenze", "Limit"), Gigabytes(shortage.RequiredBytes, german)),
                        (T("Hinweis", "Note"), T("Es gibt keine alten Aufnahmen mehr zum Löschen.", "There are no old recordings left to delete."))],
                SystemFooter(german), false),
            _ => Build(T("KI ausgefallen", "AI detection failed"),
                [since, (T("Grund", "Reason"), Reason(fault.Reason, german) ?? T("Fehler bei der Erkennung", "Detection error")),
                    (T("Folge", "Effect"), T("Kameras mit KI nehmen bei jeder Bewegung auf.", "Cameras with AI record on any motion."))],
                SystemFooter(german), false),
        };
    }

    /// <summary>Mail an die Admins: Die Störung ist vorbei.</summary>
    public static MailText FaultOver(string language, Fault fault, DateTimeOffset localSince, TimeSpan duration)
    {
        var german = IsGerman(language);
        string T(string de, string en) => german ? de : en;
        var subject = fault.Kind switch
        {
            FaultKind.CameraOffline => T($"Kamera wieder online – {fault.Camera}", $"Camera online again – {fault.Camera}"),
            FaultKind.RecordingsUnavailable => T("Aufnahmeordner wieder erreichbar", "Recordings folder available again"),
            FaultKind.StorageFull => T("Wieder genug Speicher frei", "Enough storage again"),
            _ => T("KI läuft wieder", "AI detection works again"),
        };
        List<(string, string)> lines = [(T("Seit", "Since"), Time(localSince, german)), (T("Ausfall", "Outage"), Duration(duration, german))];
        if (fault.Camera is { } camera)
            lines.Insert(0, (T("Kamera", "Camera"), camera));
        return Build(subject, [.. lines], SystemFooter(german), false);
    }

    private static string SystemFooter(bool german) => german
        ? "Systemmeldungen abschalten: in Little Sister unter Einstellungen, Benachrichtigung, Mailserver und Versand."
        : "Turn off system messages: in Little Sister under Settings, Notifications, Mail server and delivery.";

    /// <summary>Bekannte Gründe in Worten; null = nichts Genaueres bekannt.</summary>
    private static string? Reason(string? code, bool german) => code switch
    {
        "cameraUnauthorized" => german ? "Die Kamera lehnt Benutzername oder Passwort ab" : "The camera rejects the user name or password",
        "aiNoModel" => german ? "Es ist kein Modell installiert" : "No model is installed",
        "aiLoadFailed" => german ? "Das Modell lässt sich nicht laden" : "The model cannot be loaded",
        "aiRuntimeMissing" => german ? "Die KI-Laufzeit (OpenVINO) fehlt" : "The AI runtime (OpenVINO) is missing",
        "aiExternalUnreachable" => german ? "Der KI-Server ist nicht erreichbar" : "The AI server is unreachable",
        "aiExternalModelMissing" => german ? "Der KI-Server kennt das Modell nicht" : "The AI server does not know the model",
        _ => null,
    };

    private static string Time(DateTimeOffset local, bool german, string seconds = "") =>
        local.ToString((german ? "dd.MM.yyyy, HH:mm" : "yyyy-MM-dd, HH:mm") + seconds, CultureInfo.InvariantCulture);

    private static string Gigabytes(long bytes, bool german) =>
        (bytes / (1024.0 * 1024 * 1024)).ToString("0.#", CultureInfo.GetCultureInfo(german ? "de-DE" : "en-US")) + " GB";

    /// <summary>Dauer in den zwei größten Einheiten, z. B. „2 Stunden 5 Minuten“.</summary>
    internal static string Duration(TimeSpan duration, bool german)
    {
        var minutes = Math.Max(1, (int)Math.Round(duration.TotalMinutes));
        var (days, hours, rest) = (minutes / 1440, minutes / 60 % 24, minutes % 60);
        string Part(int n, string one, string many) => n == 0 ? "" : $"{n} {(n == 1 ? one : many)} ";
        var text = Part(days, german ? "Tag" : "day", german ? "Tage" : "days") + Part(hours, german ? "Stunde" : "hour", german ? "Stunden" : "hours")
            + (days > 0 ? "" : Part(rest, german ? "Minute" : "minute", german ? "Minuten" : "minutes"));
        return text.TrimEnd();
    }

    public static MailText Test(string language) => IsGerman(language)
        ? Build("Testmail von Little Sister", [("Ergebnis", "Der Mailversand funktioniert.")], null, false)
        : Build("Test mail from Little Sister", [("Result", "Sending mail works.")], null, false);

    private static bool IsGerman(string language) => language.StartsWith("de", StringComparison.OrdinalIgnoreCase);

    private static string Label(string label, bool german) =>
        german && GermanLabels.TryGetValue(label, out var name) ? name
        : label.Length > 0 ? char.ToUpperInvariant(label[0]) + label[1..] : label;

    private static MailText Build(string subject, (string Name, string Value)[] lines, string? footer, bool photo)
    {
        var plain = string.Join("\n", lines.Select(l => $"{l.Name}: {l.Value}")) + (footer is null ? "" : $"\n\n{footer}");
        // Kameranamen sind frei wählbar, deshalb alles kodieren
        var html = $"<p>{string.Join("<br>", lines.Select(l => $"{WebUtility.HtmlEncode(l.Name)}: <strong>{WebUtility.HtmlEncode(l.Value)}</strong>"))}</p>"
            + (photo ? $"""<p><img src="cid:{PhotoId}" alt="" style="max-width:100%"></p>""" : "")
            + (footer is null ? "" : $"""<p style="color:#555b6b;font-size:14px">{WebUtility.HtmlEncode(footer)}</p>""");
        return new MailText(subject, plain, html);
    }
}

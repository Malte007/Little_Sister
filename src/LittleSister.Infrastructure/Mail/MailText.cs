using System.Globalization;
using System.Net;
using LittleSister.Infrastructure.Ai;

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
        var time = localTime.ToString(german ? "dd.MM.yyyy, HH:mm:ss" : "yyyy-MM-dd, HH:mm:ss", CultureInfo.InvariantCulture);
        (string Name, string Value)[] lines = german
            ? [("Kamera", camera), ("Zeit", time), ("Erkannt", what)]
            : [("Camera", camera), ("Time", time), ("Detected", what)];
        var footer = german
            ? "Mails abbestellen: in Little Sister unter Einstellungen, Benachrichtigung."
            : "Unsubscribe: in Little Sister under Settings, Notifications.";
        return Build(subject, lines, footer, photo);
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

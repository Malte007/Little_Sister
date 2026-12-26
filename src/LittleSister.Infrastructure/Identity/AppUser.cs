using Microsoft.AspNetCore.Identity;

namespace LittleSister.Infrastructure.Identity;

/// <summary>Benutzerkonto; Passwörter speichert ASP.NET Identity nur als Hash.</summary>
public sealed class AppUser : IdentityUser<Guid>
{
    public DateTimeOffset CreatedAtUtc { get; set; }

    /// <summary>Vom Admin erlaubt; aus = der Benutzer bekommt keine Mails und kann nichts daran ändern.</summary>
    public bool MailAllowed { get; set; } = true;

    /// <summary>Vom Benutzer selbst gewählt; wirkt erst mit eingetragener Adresse (<c>Email</c>).</summary>
    public bool MailEnabled { get; set; } = true;

    /// <summary>Ruhezeiten als JSON, siehe <see cref="Core.Settings.QuietTime"/>; null = keine.</summary>
    public string? MailQuietTimes { get; set; }

    /// <summary>Sprache der Mails; null = Sprache aus der Einrichtung.</summary>
    public string? MailLanguage { get; set; }
}

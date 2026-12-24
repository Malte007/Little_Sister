using Microsoft.AspNetCore.DataProtection;

namespace LittleSister.Infrastructure.Security;

/// <summary>Verschlüsselt das SMTP-Passwort für die Datenbank, wie <see cref="CameraCredentialProtector"/> die Kamera-Passwörter.</summary>
public sealed class SmtpPasswordProtector(IDataProtectionProvider provider)
{
    private readonly IDataProtector protector = provider.CreateProtector("LittleSister.SmtpPassword.v1");

    public string? Protect(string? password) => string.IsNullOrEmpty(password) ? null : protector.Protect(password);

    public string? Unprotect(string? protectedPassword) =>
        string.IsNullOrEmpty(protectedPassword) ? null : protector.Unprotect(protectedPassword);
}

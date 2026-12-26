using Microsoft.Extensions.Configuration;

namespace LittleSister.Infrastructure.Logging;

/// <summary>
/// Schaltet die Protokollstufe von Little Sister zur Laufzeit zwischen "Information" und "Debug" um.
/// Als zuletzt eingehängte Konfigurationsquelle hat sie Vorrang vor appsettings und Umgebungsvariablen;
/// das Logging übernimmt Änderungen sofort, ohne Neustart.
/// </summary>
public sealed class LogLevelSwitch : ConfigurationProvider, IConfigurationSource
{
    /// <summary>Gilt für alle eigenen Klassen (Namensraum LittleSister.*).</summary>
    public const string Key = "Logging:LogLevel:LittleSister";

    /// <summary>null = noch nicht gesetzt, dann gilt die Konfiguration (appsettings/Umgebung).</summary>
    public bool? Debug { get; private set; }

    public void Set(bool debug)
    {
        Debug = debug;
        Data[Key] = debug ? "Debug" : "Information";
        OnReload();
    }

    public IConfigurationProvider Build(IConfigurationBuilder builder) => this;
}

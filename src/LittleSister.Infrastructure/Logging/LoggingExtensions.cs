using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace LittleSister.Infrastructure.Logging;

public static class LoggingExtensions
{
    /// <summary>Hängt Protokollspeicher und Debug-Schalter ein; muss vor dem Bauen der App aufgerufen werden.</summary>
    public static IHostApplicationBuilder AddLittleSisterLogging(this IHostApplicationBuilder builder)
    {
        var levelSwitch = new LogLevelSwitch();
        builder.Configuration.Sources.Add(levelSwitch);
        builder.Services.AddSingleton(levelSwitch);

        var log = new ServerLog();
        builder.Services.AddSingleton(log);
        builder.Logging.AddProvider(new ServerLogProvider(log));
        return builder;
    }
}

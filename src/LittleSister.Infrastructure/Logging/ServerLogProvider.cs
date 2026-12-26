using Microsoft.Extensions.Logging;

namespace LittleSister.Infrastructure.Logging;

/// <summary>Schreibt alle Meldungen, die die Protokollstufe durchlässt, zusätzlich in den <see cref="ServerLog"/>.</summary>
[ProviderAlias("ServerLog")]
public sealed class ServerLogProvider(ServerLog log) : ILoggerProvider
{
    public ILogger CreateLogger(string categoryName) => new Logger(log, categoryName);

    public void Dispose()
    {
    }

    private sealed class Logger(ServerLog log, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        // Gefiltert wird vorher durch die Logging-Regeln (appsettings, Umgebung, Debug-Schalter)
        public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel))
                return;
            var message = formatter(state, exception);
            if (exception is not null)
                message = string.IsNullOrEmpty(message) ? exception.ToString() : $"{message}\n{exception}";
            log.Add(logLevel, category, message);
        }
    }
}

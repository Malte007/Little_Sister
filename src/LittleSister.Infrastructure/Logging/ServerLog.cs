using System.Text.RegularExpressions;
using LittleSister.Core.Cameras;
using Microsoft.Extensions.Logging;

namespace LittleSister.Infrastructure.Logging;

/// <summary>Ein Eintrag im Server-Protokoll, Zugangsdaten sind bereits entfernt.</summary>
/// <param name="Id">Fortlaufende Nummer; die Oberfläche holt nur Einträge nach der zuletzt gesehenen.</param>
public sealed record ServerLogEntry(long Id, DateTimeOffset Time, LogLevel Level, string Category, string Message);

/// <summary>
/// Hält die letzten Protokolleinträge seit dem Start im Speicher, damit Admins sie in der Oberfläche
/// sehen können – unabhängig davon, ob Little Sister als Dienst (journald) oder in Docker läuft.
/// </summary>
public sealed partial class ServerLog(int capacity = ServerLog.DefaultCapacity)
{
    public const int DefaultCapacity = 5000;

    private readonly ServerLogEntry?[] _ring = new ServerLogEntry?[capacity];
    private readonly Lock _lock = new();
    private long _nextId = 1;

    public int Capacity => _ring.Length;

    /// <summary>Nimmt einen Eintrag auf; der älteste fällt heraus, wenn der Speicher voll ist.</summary>
    public void Add(LogLevel level, string category, string message)
    {
        var text = Redact(message);
        lock (_lock)
        {
            var entry = new ServerLogEntry(_nextId, DateTimeOffset.UtcNow, level, category, text);
            _ring[_nextId % _ring.Length] = entry;
            _nextId++;
        }
    }

    /// <summary>Alle gespeicherten Einträge nach <paramref name="afterId"/>, älteste zuerst.</summary>
    public IReadOnlyList<ServerLogEntry> Since(long afterId = 0)
    {
        lock (_lock)
        {
            var first = Math.Max(afterId + 1, _nextId - _ring.Length);
            var result = new List<ServerLogEntry>((int)Math.Max(0, _nextId - first));
            for (var id = first; id < _nextId; id++)
                result.Add(_ring[id % _ring.Length]!);
            return result;
        }
    }

    /// <summary>
    /// Entfernt Zugangsdaten: Benutzer/Passwort in Adressen (rtsp://user:pw@…) und Passwörter als
    /// Adressparameter (…?user=admin&amp;password=…), wie sie manche Kameras verwenden.
    /// </summary>
    public static string Redact(string text) =>
        string.IsNullOrEmpty(text) ? text : PasswordParameter().Replace(StreamUrl.Redact(text), "$1=***");

    [GeneratedRegex(@"\b(password|passwd|pwd|pass)=[^&\s'""]+", RegexOptions.IgnoreCase)]
    private static partial Regex PasswordParameter();
}

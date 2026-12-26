using System.Globalization;
using System.Text.Json;

namespace LittleSister.Core.Settings;

/// <summary>Ruhezeit eines Benutzers: In dieser Zeit bekommt er keine Mails.</summary>
/// <param name="Days">Wochentage, an denen sie beginnt: 0 = Montag … 6 = Sonntag.</param>
/// <param name="From">Beginn als "HH:mm" in der Zeitzone der Installation.</param>
/// <param name="To">Ende als "HH:mm"; vor dem Beginn = am nächsten Tag, gleich dem Beginn = ganzer Tag.</param>
public sealed record QuietTime(IReadOnlyList<int>? Days, string? From, string? To)
{
    /// <summary>Mehr Einträge je Benutzer braucht niemand; begrenzt, was gespeichert wird.</summary>
    public const int MaxCount = 20;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public bool IsValid => Days is { Count: > 0 and <= 7 } && Days.All(d => d is >= 0 and <= 6) && Time(From) is not null && Time(To) is not null;

    /// <summary>Fällt die Ortszeit in diese Ruhezeit?</summary>
    public bool Covers(DateTime local)
    {
        if (Days is null || Time(From) is not { } from || Time(To) is not { } to)
            return false;
        var today = ((int)local.DayOfWeek + 6) % 7; // .NET zählt ab Sonntag
        var now = TimeOnly.FromDateTime(local);
        if (from == to)
            return Days.Contains(today);
        return from < to
            ? Days.Contains(today) && now >= from && now < to
            : Days.Contains(today) && now >= from || Days.Contains((today + 6) % 7) && now < to;
    }

    /// <summary>Gespeicherte Ruhezeiten lesen; leer = keine.</summary>
    public static IReadOnlyList<QuietTime> Parse(string? stored) =>
        string.IsNullOrEmpty(stored) ? [] : JsonSerializer.Deserialize<List<QuietTime>>(stored, Json) ?? [];

    public static string? Serialize(IReadOnlyList<QuietTime> times) => times.Count == 0 ? null : JsonSerializer.Serialize(times, Json);

    private static TimeOnly? Time(string? value) =>
        TimeOnly.TryParseExact(value, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var time) ? time : null;
}

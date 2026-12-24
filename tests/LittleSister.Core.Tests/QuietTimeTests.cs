using LittleSister.Core.Settings;

namespace LittleSister.Core.Tests;

public class QuietTimeTests
{
    // 21.12.2026 ist ein Montag
    private static DateTime At(int day, int hour, int minute = 0) => new(2026, 12, 20 + day, hour, minute, 0);

    [Theory]
    [InlineData(1, 21, 59, false)]
    [InlineData(1, 22, 0, true)]
    [InlineData(2, 5, 59, true)]
    [InlineData(2, 6, 0, false)]
    [InlineData(1, 3, 0, false)]  // Montag früh gehört zum Sonntag
    [InlineData(6, 3, 0, true)]   // Nacht von Freitag auf Samstag
    [InlineData(6, 23, 0, false)]
    public void UeberMitternacht_ZaehltDerTagDesBeginns(int day, int hour, int minute, bool quiet) =>
        Assert.Equal(quiet, new QuietTime([0, 1, 2, 3, 4], "22:00", "06:00").Covers(At(day, hour, minute)));

    [Fact]
    public void TagsueberUndGanzerTag()
    {
        var noon = new QuietTime([6], "12:00", "14:30");
        Assert.True(noon.Covers(At(7, 14, 29)));
        Assert.False(noon.Covers(At(7, 14, 30)));
        Assert.False(noon.Covers(At(6, 13)));
        var weekend = new QuietTime([5, 6], "00:00", "00:00");
        Assert.True(weekend.Covers(At(6, 0)));
        Assert.True(weekend.Covers(At(7, 23, 59)));
        Assert.False(weekend.Covers(At(8, 0)));
    }

    [Fact]
    public void Pruefung_UndSpeichern()
    {
        Assert.False(new QuietTime([], "22:00", "06:00").IsValid);
        Assert.False(new QuietTime([7], "22:00", "06:00").IsValid);
        Assert.False(new QuietTime([1], "", "06:00").IsValid);
        Assert.False(new QuietTime(null, null, null).IsValid);
        var stored = QuietTime.Serialize([new QuietTime([0, 6], "22:00", "06:00")]);
        var read = Assert.Single(QuietTime.Parse(stored));
        Assert.True(read.IsValid);
        Assert.Equal([0, 6], read.Days!);
        Assert.Null(QuietTime.Serialize([]));
        Assert.Empty(QuietTime.Parse(null));
    }
}

using LittleSister.Infrastructure.Logging;
using Microsoft.Extensions.Logging;

namespace LittleSister.Infrastructure.Tests;

public class ServerLogTests
{
    [Fact]
    public void Voll_AeltesteFallenHeraus_NachIdAbrufbar()
    {
        var log = new ServerLog(3);
        for (var i = 1; i <= 5; i++)
            log.Add(LogLevel.Information, "Test", $"Zeile {i}");

        Assert.Equal(["Zeile 3", "Zeile 4", "Zeile 5"], log.Since().Select(e => e.Message));
        Assert.Equal(["Zeile 5"], log.Since(4).Select(e => e.Message));
        Assert.Empty(log.Since(5));
    }

    [Theory]
    [InlineData("ffmpeg: rtsp://admin:geheim@192.168.0.160:554/11 failed", "ffmpeg: rtsp://***@192.168.0.160:554/11 failed")]
    [InlineData("http://cam/snap.cgi?user=admin&password=geheim&x=1", "http://cam/snap.cgi?user=admin&password=***&x=1")]
    [InlineData("rtsp://cam/live?pwd=geheim 'x'", "rtsp://cam/live?pwd=*** 'x'")]
    public void Zugangsdaten_WerdenEntfernt(string input, string expected)
    {
        var log = new ServerLog();
        log.Add(LogLevel.Warning, "Test", input);
        Assert.Equal(expected, log.Since().Single().Message);
    }
}

using System.Diagnostics;
using System.Globalization;
using LittleSister.Infrastructure.Recording;
using Microsoft.Extensions.Logging.Abstractions;

namespace LittleSister.Infrastructure.Tests;

public class StreamClockTests
{
    [Theory]
    [InlineData("[segment @ 0x5] Non-monotonic DTS in output stream 0:0; previous: 215090662, current: 193104458; changing to 215090663.", true)]
    [InlineData("[segment @ 0x5] Non-monotonous DTS in output stream 0:0; previous: 215090662, current: 193104458; changing to 215090663.", true)]
    [InlineData("[segment @ 0x5] Non-monotonic DTS in output stream 0:0; previous: 9000, current: 8990; changing to 9001.", false)] // nur ein unruhiger Takt
    [InlineData("[rtsp @ 0x5] RTP: PT=61: bad cseq 00d2 expected=0f1a", false)]
    public void Ruecksprung_WirdAusDerMeldungGelesen(string line, bool expected) => Assert.Equal(expected, StreamClock.IsBackwardJump(line));

    [Fact]
    public void NeueVerbindung_WirdAmPaketzaehlerErkannt()
    {
        Assert.True(StreamClock.IsNewConnection("[rtsp @ 0x5] RTP: PT=61: bad cseq 00d2 expected=0f1a"));
        Assert.False(StreamClock.IsNewConnection("[rtsp @ 0x5] RTP: missed 3 packets")); // Verlust im WLAN, keine neue Verbindung
    }

    [Fact]
    public void Segment_SchliesstNichtAn()
    {
        var clock = new StreamClock();
        Assert.False(clock.Jumped(100, 105)); // das erste hat kein vorheriges
        Assert.False(clock.Jumped(104.99, 110));
        Assert.True(clock.Jumped(13985, 13988));
        Assert.False(clock.Jumped(13988, 13993));
    }

    private static async Task<List<double>> RunAsync(string program, params string[] args)
    {
        var psi = new ProcessStartInfo(program) { RedirectStandardOutput = true };
        foreach (var a in args)
            psi.ArgumentList.Add(a);
        using var process = Process.Start(psi)!;
        var text = await process.StandardOutput.ReadToEndAsync();
        await process.WaitForExitAsync();
        Assert.Equal(0, process.ExitCode);
        return [.. text.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => double.Parse(l.Trim().TrimEnd(','), CultureInfo.InvariantCulture))];
    }

    [Fact]
    public async Task CloseGaps_BilderNachDemSprungSchliessenAn()
    {
        var dir = Directory.CreateTempSubdirectory("ls-clock-").FullName;
        try
        {
            // Wie nach einem Abbruch: erstes Bild bei 0, alle weiteren 1000 s später
            var file = Path.Combine(dir, "a.mp4");
            await RunAsync("ffmpeg", "-loglevel", "error", "-f", "lavfi", "-i", "testsrc=size=320x240:rate=10:duration=3",
                "-vf", "setpts=PTS+gt(N\\,0)*1000/TB", "-fps_mode", "passthrough", "-c:v", "libx264", "-bf", "0", "-pix_fmt", "yuv420p",
                "-movflags", CameraRecorder.Mp4Flags, file);

            var start = new RecordingStart(new RecordingOptions { FfmpegPath = "ffmpeg", FfprobePath = "ffprobe" }, NullLogger.Instance);
            Assert.Equal(3, (await start.CloseGapsAsync(file, TimeSpan.FromSeconds(3))).TotalSeconds);

            var times = await RunAsync("ffprobe", "-v", "error", "-select_streams", "v", "-show_entries", "packet=pts_time", "-of", "csv=p=0", file);
            Assert.Equal(30, times.Count); // kein Bild verloren
            Assert.InRange(times[^1], 2.7, 3);
            Assert.Equal([file], Directory.GetFiles(dir));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Theory]
    [InlineData(1000)]  // Sprung vor: „fps“ füllte die Lücke mit tausenden Wiederholungen
    [InlineData(-1000)] // Sprung zurück: „fps“ und „select“ lieferten nichts mehr
    public async Task Filter_ErkennungBekommtWeiterBilder(int jump)
    {
        foreach (var rate in new[] { "fps=5", LittleSister.Infrastructure.Ai.FfmpegAiFrameSource.SelectFilter(5) })
        {
            var frames = await RunAsync("ffprobe", "-v", "error", "-f", "lavfi", "-i",
                $"testsrc=size=80x60:rate=10:duration=6,setpts=PTS+2000/TB+gt(N\\,29)*{jump}/TB,{StreamClock.Filter},{rate}",
                "-show_entries", "frame=pts_time", "-of", "csv=p=0");
            Assert.InRange(frames.Count, 28, 32);
        }
    }
}

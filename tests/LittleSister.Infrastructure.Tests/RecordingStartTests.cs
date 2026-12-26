using System.Diagnostics;
using System.Globalization;
using LittleSister.Infrastructure.Recording;
using Microsoft.Extensions.Logging.Abstractions;

namespace LittleSister.Infrastructure.Tests;

public class RecordingStartTests
{
    [Theory]
    // Mit Ton: Erstes Bild steht 6 s, danach alle 0,1 s ein Bild
    [InlineData("video,0.0,6.1\naudio,0.0,0.1\nvideo,6.1,0.1\nvideo,6.2,0.1\n", 10, 6, 4)]
    [InlineData("video,0.0,0.1\naudio,0.0,0.1\nvideo,0.1,0.1\nvideo,0.2,0.1\n", 10, 0, 10)]
    // Ohne Ton: Bilder liegen richtig, aber die gemeldete Länge enthält die Wartezeit
    [InlineData("video,0.0,0.1\nvideo,0.1,0.1\nvideo,0.2,0.1\n", 5, 0, 0.3)]
    [InlineData("video,0.0,0.1\nvideo,0.1,0.1\nvideo,0.2,0.1\n", 0.4, 0, 0.4)]
    [InlineData("", 10, 0, 10)]
    public void Measure_ErkenntStehendesErstesBild(string packets, double duration, double still, double length)
    {
        var result = RecordingStart.Measure(packets, duration);
        Assert.Equal(still, result.Still, 3);
        Assert.Equal(length, result.Length, 3);
    }

    [Fact]
    public async Task Trim_DateiBeginntMitLaufendemBild()
    {
        var dir = Directory.CreateTempSubdirectory("ls-start-").FullName;
        try
        {
            // Wie bei einer Kamera, bei der ffmpeg 3 s vor dem nächsten Vollbild einsteigt: 3 s nur Ton, dann Bild und Ton
            var file = Path.Combine(dir, "a0.mp4");
            await FfmpegAsync("-f", "lavfi", "-i", "testsrc=size=320x240:rate=10:duration=4", "-f", "lavfi", "-i", "sine=duration=7",
                "-filter_complex", "[0:v]setpts=PTS+3/TB[v]", "-map", "[v]", "-map", "1:a", "-fps_mode", "passthrough",
                "-c:v", "libx264", "-preset", "ultrafast", "-bf", "0", "-pix_fmt", "yuv420p", "-c:a", "aac",
                "-f", "segment", "-segment_time", "60", "-segment_format", "mp4",
                "-segment_format_options", $"movflags={CameraRecorder.Mp4Flags}", "-reset_timestamps", "1", Path.Combine(dir, "a%d.mp4"));
            Assert.InRange(await SecondFrameAsync(file), 2.5, 3.5); // Fehlerbild: Das erste Bild steht rund 3 s

            var start = new RecordingStart(new RecordingOptions { FfmpegPath = "ffmpeg", FfprobePath = "ffprobe" }, NullLogger.Instance);
            var length = await start.TrimAsync(file, TimeSpan.FromSeconds(7));

            Assert.InRange(length.TotalSeconds, 3.8, 4.2);
            Assert.InRange(await SecondFrameAsync(file), 0.05, 0.2);
            Assert.NotNull(Mp4Boxes.FindInitSize(file)); // weiterhin per HLS abspielbar
            Assert.Equal([file], Directory.GetFiles(dir));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Theory]
    [InlineData(4.5, 4)] // letztes Vollbild davor bei 4 s
    [InlineData(1.5, 0)] // erstes Vollbild ist das einzige davor: nichts zu tun
    public async Task Cut_BeginntMitDemLetztenVollbildVorDerStelle(double at, double removed)
    {
        var dir = Directory.CreateTempSubdirectory("ls-cut-").FullName;
        try
        {
            // Alle 2 s ein Vollbild, mit B-Bildern (Anzeige- und Dekodierreihenfolge weichen ab) und Ton
            var file = Path.Combine(dir, "a.mp4");
            await FfmpegAsync("-f", "lavfi", "-i", "testsrc=size=320x240:rate=10:duration=8", "-f", "lavfi", "-i", "sine=duration=8",
                "-c:v", "libx264", "-g", "20", "-keyint_min", "20", "-sc_threshold", "0", "-bf", "2", "-pix_fmt", "yuv420p", "-c:a", "aac",
                "-movflags", CameraRecorder.Mp4Flags, file);
            var start = new RecordingStart(new RecordingOptions { FfmpegPath = "ffmpeg", FfprobePath = "ffprobe" }, NullLogger.Instance);

            var length = await start.CutAsync(file, TimeSpan.FromSeconds(at), TimeSpan.FromSeconds(8));

            Assert.InRange(length.TotalSeconds, 8 - removed - 0.2, 8 - removed + 0.2);
            var frames = await RunAsync("ffprobe", "-v", "error", "-select_streams", "v", "-show_entries", "frame=key_frame", "-of", "csv=p=0", file);
            var lines = frames.Split('\n', StringSplitOptions.RemoveEmptyEntries);
            Assert.StartsWith("1", lines[0]); // beginnt mit einem Vollbild
            Assert.Equal(80 - (int)(removed * 10), lines.Length); // kein Bild zu viel oder zu wenig
            Assert.NotNull(Mp4Boxes.FindInitSize(file));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task Trim_UnlesbareDateiBleibtWieSieIst()
    {
        var file = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(file, "kaputt");
            var start = new RecordingStart(new RecordingOptions { FfmpegPath = "ffmpeg", FfprobePath = "ffprobe" }, NullLogger.Instance);
            Assert.Equal(TimeSpan.FromSeconds(7), await start.TrimAsync(file, TimeSpan.FromSeconds(7)));
            Assert.Equal("kaputt", await File.ReadAllTextAsync(file));
        }
        finally
        {
            File.Delete(file);
        }
    }

    /// <summary>Zeitpunkt des zweiten Bilds in Sekunden.</summary>
    private static async Task<double> SecondFrameAsync(string file)
    {
        var lines = await RunAsync("ffprobe", "-v", "error", "-select_streams", "v", "-show_entries", "packet=dts_time", "-of", "csv=p=0", file);
        return double.Parse(lines.Split('\n')[1].Trim().TrimEnd(','), CultureInfo.InvariantCulture);
    }

    private static Task<string> FfmpegAsync(params string[] arguments) => RunAsync("ffmpeg", ["-v", "error", "-y", .. arguments]);

    private static async Task<string> RunAsync(string program, params string[] arguments)
    {
        using var process = Process.Start(new ProcessStartInfo(program, arguments) { RedirectStandardOutput = true, RedirectStandardError = true })!;
        var error = process.StandardError.ReadToEndAsync();
        var output = await process.StandardOutput.ReadToEndAsync();
        await process.WaitForExitAsync();
        Assert.True(process.ExitCode == 0, await error);
        return output;
    }
}

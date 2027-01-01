using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using LittleSister.Core.Cameras;
using LittleSister.Core.Recording;
using LittleSister.Infrastructure.Data;
using LittleSister.Infrastructure.Recording;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LittleSister.Api.Tests;

/// <summary>Kamera bricht hinter go2rtc kurz ab und kommt mit anderer Zeitrechnung zurück, während die Aufnahme läuft.</summary>
public class ReconnectTests
{
    private sealed class RelayInput(int port) : ICameraInputFactory
    {
        public IReadOnlyList<string> CreateInputArguments(Camera camera) =>
            ["-rtsp_transport", "tcp", "-timeout", "10000000", "-i", $"rtsp://127.0.0.1:{port}/cam"];
    }

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    /// <summary>go2rtc mit einer „Kamera“, deren Prozess der Test beendet; ffmpeg beginnt jede Verbindung mit einer zufälligen Zeit.</summary>
    private static Process StartRelay(string directory, int port)
    {
        Directory.CreateDirectory(directory);
        var script = Path.Combine(directory, "kamera.sh");
        File.WriteAllText(script, $"""
            #!/bin/sh
            echo $$ > {directory}/pid
            exec ffmpeg -loglevel error -re -f lavfi -i testsrc=size=320x240:rate=10 -f lavfi -i sine=sample_rate=8000 \
              -c:v libx264 -preset ultrafast -tune zerolatency -g 10 -pix_fmt yuv420p -c:a pcm_alaw \
              -rtsp_transport tcp -f rtsp "$1"
            """);
        var config = JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["api"] = new { listen = "" },
            ["rtsp"] = new { listen = $"127.0.0.1:{port}" },
            ["webrtc"] = new { listen = "" },
            ["srtp"] = new { listen = "" },
            ["streams"] = new Dictionary<string, string> { ["cam"] = $"exec:sh {script} {{output}}" },
        });
        var psi = new ProcessStartInfo("go2rtc") { RedirectStandardOutput = true };
        psi.ArgumentList.Add("-config");
        psi.ArgumentList.Add(config);
        var process = Process.Start(psi)!;
        _ = process.StandardOutput.ReadToEndAsync();
        return process;
    }

    private static async Task<List<Segment>> SegmentsAsync(LittleSisterFactory factory)
    {
        using var scope = factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<LittleSisterDbContext>().Segments.OrderBy(s => s.StartUtc).ToListAsync();
    }

    private static async Task<List<double>> FrameTimesAsync(string file)
    {
        var psi = new ProcessStartInfo("ffprobe") { RedirectStandardOutput = true };
        foreach (var a in new[] { "-v", "error", "-select_streams", "v", "-show_entries", "packet=pts_time", "-of", "csv=p=0", file })
            psi.ArgumentList.Add(a);
        using var process = Process.Start(psi)!;
        var text = await process.StandardOutput.ReadToEndAsync();
        return [.. text.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => double.Parse(l.Trim().TrimEnd(','), CultureInfo.InvariantCulture))];
    }

    [Fact]
    public async Task KameraVerbindetNeu_AufnahmenBehaltenIhrenTakt()
    {
        using var factory = new LittleSisterFactory();
        var port = FreePort();
        var directory = Path.Combine(factory.DataPath, "relay");
        using var relay = StartRelay(directory, port);
        try
        {
            factory.Settings["LittleSister:Recording:FfmpegPath"] = "ffmpeg";
            factory.Settings["LittleSister:Recording:SegmentSeconds"] = "2";
            factory.ConfigureServices = s => s.AddSingleton<ICameraInputFactory>(new RelayInput(port));
            var admin = await factory.CreateAdminClientAsync();
            (await admin.PostAsJsonAsync("/api/cameras", new { name = "Hof", mainStreamUrl = "rtsp://127.0.0.1/test", recordingMode = "Continuous", quotaGb = 10 }))
                .EnsureSuccessStatusCode();

            async Task<List<Segment>> WaitForMoreAsync(int count)
            {
                var wanted = (await SegmentsAsync(factory)).Count + count;
                var deadline = DateTime.UtcNow.AddSeconds(30);
                while (true)
                {
                    var current = await SegmentsAsync(factory);
                    if (current.Count >= wanted)
                        return current;
                    Assert.True(DateTime.UtcNow < deadline, "Keine weiteren Aufnahmen");
                    await Task.Delay(250);
                }
            }

            await WaitForMoreAsync(2);
            for (var i = 0; i < 2; i++)
            {
                using (var camera = Process.GetProcessById(int.Parse(File.ReadAllText(Path.Combine(directory, "pid")), CultureInfo.InvariantCulture)))
                    camera.Kill();
                await WaitForMoreAsync(4);
            }

            var segments = await SegmentsAsync(factory);
            foreach (var segment in segments)
            {
                var times = await FrameTimesAsync(segment.FullPath);
                if (times.Count < 2)
                    continue; // beim Verbindungsaufbau können zwei Dateien in dieselbe Sekunde fallen, dann bleibt eine leer
                // Kein Bild Stunden später (Sprung vor) …
                Assert.True(times[^1] - times[0] < 5, $"{segment.RelativePath}: {times[^1] - times[0]:0.0} s lang");
                // … und nicht alle auf einem Zeitpunkt (Sprung zurück); nur das Segment des Abbruchs darf gemischt sein
                if (segment.StartUtc > segments[^1].StartUtc.AddSeconds(-4))
                    Assert.InRange((times[^1] - times[0]) / (times.Count - 1), 0.08, 0.12);
            }
        }
        finally
        {
            relay.Kill(entireProcessTree: true);
        }
    }
}

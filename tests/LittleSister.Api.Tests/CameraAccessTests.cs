using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using LittleSister.Core.Recording;
using LittleSister.Infrastructure.Ai;
using LittleSister.Infrastructure.Data;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;

namespace LittleSister.Api.Tests;

/// <summary>Kamerafreigaben je Benutzer: greifen im Server, nicht nur in der Oberfläche.</summary>
public class CameraAccessTests
{
    private const string Password = "noch-geheimer-456";

    private static async Task<Guid> AddCameraAsync(HttpClient admin, string name, object? userLimits = null)
    {
        var response = await admin.PostAsJsonAsync("/api/cameras",
            new { name, mainStreamUrl = "rtsp://cam/1", quotaGb = 1, recordingMode = "Off", userLimits });
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private static async Task<Guid> UserIdAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<JsonElement>("/api/auth/me")).GetProperty("id").GetGuid();

    private static async Task<string[]> NamesAsync(HttpClient client) =>
        [.. (await client.GetFromJsonAsync<JsonElement>("/api/cameras")).EnumerateArray().Select(c => c.GetProperty("name").GetString()!)];

    private static async Task LimitAsync(HttpClient admin, Guid user, params object[] limits) =>
        (await admin.PutAsJsonAsync($"/api/users/{user}/cameras", limits)).EnsureSuccessStatusCode();

    private static async Task<long> AddSegmentAsync(LittleSisterFactory factory, Guid camera)
    {
        var file = Path.Combine(factory.RecordingsPath, $"{camera}.mp4");
        Directory.CreateDirectory(factory.RecordingsPath);
        await File.WriteAllBytesAsync(file, new byte[100]);
        await File.WriteAllBytesAsync(Path.ChangeExtension(file, ".jpg"), new byte[10]);
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<LittleSisterDbContext>();
        var segment = new Segment
        {
            CameraId = camera, StorageRoot = factory.RecordingsPath, RelativePath = $"{camera}.mp4", InitBytes = 10, SizeBytes = 100,
            StartUtc = DateTimeOffset.UtcNow.AddMinutes(-2), EndUtc = DateTimeOffset.UtcNow.AddMinutes(-1),
        };
        db.Segments.Add(segment);
        await db.SaveChangesAsync();
        return segment.Id;
    }

    [Fact]
    public async Task NeueKameraUndNeuerBenutzer_SindOhneZutunFreigegeben()
    {
        using var factory = new LittleSisterFactory();
        var admin = await factory.CreateAdminClientAsync();
        await AddCameraAsync(admin, "Hof");
        var viewer = await factory.CreateUserClientAsync(admin, "anna", "Viewer");
        await AddCameraAsync(admin, "Garten");

        var cameras = (await viewer.GetFromJsonAsync<JsonElement>("/api/cameras")).EnumerateArray().ToArray();
        Assert.Equal(2, cameras.Length);
        Assert.All(cameras, c => Assert.True(c.GetProperty("canViewRecordings").GetBoolean()));
    }

    [Fact]
    public async Task GesperrteKamera_IstUeberKeinenWegErreichbar()
    {
        using var factory = new LittleSisterFactory();
        var admin = await factory.CreateAdminClientAsync();
        var hof = await AddCameraAsync(admin, "Hof");
        var flur = await AddCameraAsync(admin, "Flur");
        var segment = await AddSegmentAsync(factory, flur);
        var viewer = await factory.CreateUserClientAsync(admin, "anna", "Viewer");
        (await admin.PutAsJsonAsync("/api/layout", new
        {
            columns = 0,
            groups = new[] { new { name = "Innen" }, new { name = "Außen" } },
            tiles = new[] { new { cameraId = flur, group = 0 }, new { cameraId = hof, group = 1 } },
        })).EnsureSuccessStatusCode();

        var from = Uri.EscapeDataString(DateTimeOffset.UtcNow.AddMinutes(-5).ToString("O"));
        var to = Uri.EscapeDataString(DateTimeOffset.UtcNow.ToString("O"));
        var date = DateTime.UtcNow.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        string[] recordings =
        [
            $"/api/recordings/{flur}/day", $"/api/recordings/{flur}/day/{date}/index.m3u8", $"/api/recordings/segments/{segment}.mp4",
            $"/api/recordings/segments/{segment}/thumbnails.jpg", $"/api/recordings/{flur}/export?fromUtc={from}&toUtc={to}",
            $"/api/recordings/{flur}/detections?fromUtc={from}&toUtc={to}",
        ];
        // Vorher erreichbar, sonst sagt der Test unten nichts aus (der Export scheitert hier nur an ffmpeg)
        foreach (var url in recordings)
            Assert.NotEqual(HttpStatusCode.NotFound, (await viewer.GetAsync(url)).StatusCode);

        // Nur Live: Kamera sichtbar, Aufnahmen nicht
        await LimitAsync(admin, await UserIdAsync(viewer), new { cameraId = flur, live = true, recordings = false });
        Assert.Equal(["Flur", "Hof"], await NamesAsync(viewer));
        Assert.False((await viewer.GetFromJsonAsync<JsonElement>($"/api/cameras/{flur}")).GetProperty("canViewRecordings").GetBoolean());
        Assert.NotEqual(HttpStatusCode.NotFound, (await viewer.GetAsync($"/api/live/{flur}/snapshot")).StatusCode);
        foreach (var url in recordings)
            Assert.Equal(HttpStatusCode.NotFound, (await viewer.GetAsync(url)).StatusCode);

        // Ganz gesperrt; Aufnahmen ohne Live gibt es nicht
        await LimitAsync(admin, await UserIdAsync(viewer), new { cameraId = flur, live = false, recordings = true });
        Assert.Equal(["Hof"], await NamesAsync(viewer));
        foreach (var url in recordings.Concat([$"/api/cameras/{flur}", $"/api/live/{flur}/snapshot"]))
            Assert.Equal(HttpStatusCode.NotFound, (await viewer.GetAsync(url)).StatusCode);
        var groups = (await viewer.GetFromJsonAsync<JsonElement>("/api/layout")).GetProperty("groups").EnumerateArray();
        Assert.Equal(["Außen"], groups.Select(g => g.GetProperty("name").GetString()));

        // Der Admin sieht weiter alles, und nach der Freigabe auch der Betrachter wieder
        Assert.Equal(["Flur", "Hof"], await NamesAsync(admin));
        await LimitAsync(admin, await UserIdAsync(viewer));
        Assert.Equal(["Flur", "Hof"], await NamesAsync(viewer));
        Assert.Equal(HttpStatusCode.OK, (await viewer.GetAsync(recordings[2])).StatusCode);
    }

    [Fact]
    public async Task AuswahlBeimAnlegen_GiltSofort()
    {
        using var factory = new LittleSisterFactory();
        var admin = await factory.CreateAdminClientAsync();
        var anna = await factory.CreateUserClientAsync(admin, "anna", "Viewer");
        var hof = await AddCameraAsync(admin, "Hof", new[] { new { userId = await UserIdAsync(anna), live = false, recordings = false } });
        await AddCameraAsync(admin, "Garten");
        Assert.Equal(["Garten"], await NamesAsync(anna));

        var created = await admin.PostAsJsonAsync("/api/users", new
        {
            userName = "paul", password = Password, role = "Viewer",
            limits = new[] { new { cameraId = hof, live = true, recordings = false }, new { cameraId = Guid.NewGuid(), live = false, recordings = false } },
        });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var limit = Assert.Single((await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("limits").EnumerateArray());
        Assert.Equal(hof, limit.GetProperty("cameraId").GetGuid());

        // Einschränkungen sind kein Teil der Exportdatei
        Assert.DoesNotContain("userLimits", await admin.GetStringAsync("/api/cameras/export"));

        // Kamera löschen entfernt auch ihre Einschränkungen
        (await admin.DeleteAsync($"/api/cameras/{hof}")).EnsureSuccessStatusCode();
        var users = (await admin.GetFromJsonAsync<JsonElement>("/api/users")).EnumerateArray();
        Assert.All(users, u => Assert.Equal(0, u.GetProperty("limits").GetArrayLength()));
    }

    [Fact]
    public async Task NurAdmins_AendernFreigaben_UndAdminsSindNichtEinschraenkbar()
    {
        using var factory = new LittleSisterFactory();
        var admin = await factory.CreateAdminClientAsync();
        var viewer = await factory.CreateUserClientAsync(admin, "anna", "Viewer");
        var none = Array.Empty<object>();

        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.PutAsJsonAsync($"/api/users/{await UserIdAsync(viewer)}/cameras", none)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PutAsJsonAsync($"/api/users/{await UserIdAsync(admin)}/cameras", none)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.PutAsJsonAsync($"/api/users/{Guid.NewGuid()}/cameras", none)).StatusCode);
    }

    [Fact]
    public async Task Hub_MeldetGesperrteKamerasNicht()
    {
        using var factory = new LittleSisterFactory();
        var admin = await factory.CreateAdminClientAsync();
        var viewer = await factory.CreateUserClientAsync(admin, "anna", "Viewer");
        var id = await UserIdAsync(viewer);
        var hof = await AddCameraAsync(admin, "Hof");
        var login = await factory.CreateClient().PostAsJsonAsync("/api/auth/login?useTokens=true", new { userName = "anna", password = Password });
        var token = (await login.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString();

        await using var hub = new HubConnectionBuilder()
            .WithUrl(new Uri(factory.Server.BaseAddress, "/api/hubs/status"), o =>
            {
                o.HttpMessageHandlerFactory = _ => factory.Server.CreateHandler();
                o.Transports = HttpTransportType.LongPolling;
                o.AccessTokenProvider = () => Task.FromResult(token);
            })
            .Build();
        var seen = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var marker = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var garten = Guid.Empty;
        hub.On<Guid, JsonElement>("detections", (camera, _) =>
        {
            seen.Enqueue($"detections {camera}");
            if (camera == garten)
                marker.TrySetResult();
        });
        hub.On<Guid, JsonElement?>("status", (camera, _) => seen.Enqueue($"status {camera}"));
        await hub.StartAsync();

        // Erst beobachten, dann sperren: Die offene Verbindung bekommt nichts mehr
        await hub.InvokeAsync("WatchAi", hof, true);
        garten = await AddCameraAsync(admin, "Garten");
        await hub.InvokeAsync("WatchAi", garten, true);
        await LimitAsync(admin, id, new { cameraId = hof, live = false, recordings = false });
        seen.Clear();

        var live = factory.Services.GetRequiredService<AiLiveDetections>();
        var frame = new AiLiveFrame(DateTimeOffset.UtcNow, [new AiLiveBox("person", 0.9f, 0, 0, 1, 1, true)]);
        (await admin.DeleteAsync($"/api/cameras/{hof}")).EnsureSuccessStatusCode();
        live.Publish(hof, frame);
        live.Publish(garten, frame);
        await marker.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.DoesNotContain(seen, s => s.EndsWith(hof.ToString(), StringComparison.Ordinal));

        // Neu beobachten geht bei gesperrter Kamera ebenfalls nicht
        var flur = await AddCameraAsync(admin, "Flur", new[] { new { userId = id, live = false, recordings = false } });
        await hub.InvokeAsync("WatchAi", flur, true);
        Assert.False(live.IsWatched(flur));
    }
}

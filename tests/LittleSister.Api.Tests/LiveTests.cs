using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using LittleSister.Infrastructure;
using LittleSister.Infrastructure.Live;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LittleSister.Api.Tests;

/// <summary>Live-Ansicht über go2rtc und Statusmeldungen per SignalR.</summary>
public class LiveTests
{
    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    /// <summary>Ein zweites go2rtc spielt eine Kamera: Testbild per ffmpeg als RTSP-Stream.</summary>
    private sealed class FakeCamera : IDisposable
    {
        private readonly Process process;

        public FakeCamera()
        {
            RtspPort = FreePort();
            ApiPort = FreePort();
            var config = JsonSerializer.Serialize(new Dictionary<string, object>
            {
                // API nur, um im Test die Verbindungen zur „Kamera“ zu zählen
                ["api"] = new { listen = $"127.0.0.1:{ApiPort}" },
                ["rtsp"] = new { listen = $"127.0.0.1:{RtspPort}" },
                ["webrtc"] = new { listen = "" },
                ["srtp"] = new { listen = "" },
                ["streams"] = new Dictionary<string, string>
                {
                    ["cam"] = "exec:ffmpeg -hide_banner -loglevel error -re -f lavfi -i testsrc=size=320x240:rate=10 " +
                              "-c:v libx264 -preset ultrafast -tune zerolatency -g 10 -pix_fmt yuv420p -f rtsp {output}",
                },
            });
            var psi = new ProcessStartInfo("go2rtc") { RedirectStandardOutput = true };
            psi.ArgumentList.Add("-config");
            psi.ArgumentList.Add(config);
            process = Process.Start(psi)!;
            _ = process.StandardOutput.ReadToEndAsync();
        }

        public int RtspPort { get; }

        public int ApiPort { get; }

        /// <summary>Anzahl offener Verbindungen, die gerade Bild von der „Kamera“ holen.</summary>
        public async Task<int> ConnectionsAsync()
        {
            using var http = new HttpClient();
            try
            {
                var streams = await http.GetFromJsonAsync<JsonElement>($"http://127.0.0.1:{ApiPort}/api/streams");
                return streams.GetProperty("cam").TryGetProperty("consumers", out var c) && c.ValueKind == JsonValueKind.Array ? c.GetArrayLength() : 0;
            }
            catch (HttpRequestException) { return -1; }
        }

        public string Url => $"rtsp://127.0.0.1:{RtspPort}/cam";

        public void Dispose()
        {
            process.Kill(entireProcessTree: true);
            process.Dispose();
        }
    }

    private static LittleSisterFactory CreateFactoryWithGo2rtc()
    {
        var factory = new LittleSisterFactory();
        factory.Settings["LittleSister:Recording:FfmpegPath"] = "ffmpeg";
        factory.Settings["LittleSister:Live:Go2rtcPath"] = "go2rtc";
        factory.Settings["LittleSister:Live:ApiPort"] = FreePort().ToString();
        factory.Settings["LittleSister:Live:WebRtcPort"] = FreePort().ToString();
        factory.Settings["LittleSister:Live:RtspPort"] = FreePort().ToString();
        return factory;
    }

    private static async Task<Guid> CreateCameraAsync(HttpClient admin, string url)
    {
        var created = await admin.PostAsJsonAsync("/api/cameras", new { name = "Testbild", mainStreamUrl = url, recordingEnabled = false, quotaGb = 1 });
        created.EnsureSuccessStatusCode();
        return (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    /// <summary>Wiederholt eine Prüfung bis zu <paramref name="seconds"/> Sekunden.</summary>
    private static async Task<T> EventuallyAsync<T>(Func<Task<T>> get, Func<T, bool> ok, int seconds = 20)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        T value;
        while (!ok(value = await get()) && DateTime.UtcNow < deadline)
            await Task.Delay(250);
        return value;
    }

    [Fact]
    public async Task OhneGo2rtc_IstLiveNichtVerfuegbar_AufnahmeApiLaeuftWeiter()
    {
        using var factory = new LittleSisterFactory();
        var admin = await factory.CreateAdminClientAsync();
        var id = await CreateCameraAsync(admin, "rtsp://127.0.0.1:9/nichts");

        var state = await EventuallyAsync(
            () => admin.GetFromJsonAsync<JsonElement>("/api/live"),
            s => s.GetProperty("error").GetString() == "go2rtcMissing");
        Assert.False(state.GetProperty("available").GetBoolean());
        Assert.Equal("go2rtcMissing", state.GetProperty("error").GetString());
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await admin.GetAsync($"/api/live/{id}/snapshot")).StatusCode);
    }

    [Fact]
    public async Task Live_NurAngemeldetUndNurFuerBekannteKameras()
    {
        using var factory = new LittleSisterFactory();
        var admin = await factory.CreateAdminClientAsync();
        var viewer = await factory.CreateUserClientAsync(admin, "betrachter", "Viewer");
        var id = await CreateCameraAsync(admin, "rtsp://127.0.0.1:9/nichts");

        Assert.Equal(HttpStatusCode.Unauthorized, (await factory.CreateClient().GetAsync("/api/live")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await factory.CreateClient().GetAsync($"/api/live/{id}/snapshot")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await viewer.GetAsync("/api/live")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await viewer.GetAsync($"/api/live/{Guid.NewGuid()}/snapshot")).StatusCode);
    }

    [Fact]
    public async Task MitGo2rtc_LiefertStandbildUndVideoUeberWebSocket()
    {
        using var camera = new FakeCamera();
        using var factory = CreateFactoryWithGo2rtc();
        var admin = await factory.CreateAdminClientAsync();
        var id = await CreateCameraAsync(admin, camera.Url);

        var live = await EventuallyAsync(() => admin.GetFromJsonAsync<JsonElement>("/api/live"), s => s.GetProperty("available").GetBoolean());
        Assert.True(live.GetProperty("available").GetBoolean(), live.ToString());

        // Standbild: go2rtc holt einen Keyframe von der Kamera und wandelt ihn in JPEG
        var snapshot = await EventuallyAsync(() => admin.GetAsync($"/api/live/{id}/snapshot"), r => r.IsSuccessStatusCode, 30);
        Assert.Equal(HttpStatusCode.OK, snapshot.StatusCode);
        Assert.Equal("image/jpeg", snapshot.Content.Headers.ContentType?.MediaType);
        var jpeg = await snapshot.Content.ReadAsByteArrayAsync();
        Assert.True(jpeg is [0xFF, 0xD8, ..], "Kein JPEG");

        // Player-Verbindung wie im Browser: MSE anfragen, Codec-Antwort und Videodaten erwarten
        var token = await factory.LoginTokenAsync();
        var ws = factory.Server.CreateWebSocketClient();
        ws.ConfigureRequest = r => r.Headers.Authorization = $"Bearer {token}";
        using var socket = await ws.ConnectAsync(new Uri(factory.Server.BaseAddress, $"/api/live/{id}/ws"), CancellationToken.None);
        await socket.SendAsync(Encoding.UTF8.GetBytes("""{"type":"mse","value":"avc1.640029,avc1.64002A,avc1.640033,mp4a.40.2"}"""),
            WebSocketMessageType.Text, true, CancellationToken.None);

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var buffer = new byte[256 * 1024];
        var text = await socket.ReceiveAsync(buffer, timeout.Token);
        Assert.Equal(WebSocketMessageType.Text, text.MessageType);
        var answer = JsonDocument.Parse(buffer.AsMemory(0, text.Count)).RootElement;
        Assert.Equal("mse", answer.GetProperty("type").GetString());
        Assert.Contains("avc1", answer.GetProperty("value").GetString());

        var data = await socket.ReceiveAsync(buffer, timeout.Token);
        Assert.Equal(WebSocketMessageType.Binary, data.MessageType);
        Assert.True(data.Count > 0);
    }

    [Fact]
    public async Task MitGo2rtc_EntzogeneFreigabeBeendetLaufendesLiveBild()
    {
        using var camera = new FakeCamera();
        using var factory = CreateFactoryWithGo2rtc();
        var admin = await factory.CreateAdminClientAsync();
        var id = await CreateCameraAsync(admin, camera.Url);
        var viewer = await factory.CreateUserClientAsync(admin, "anna", "Viewer");
        var user = (await viewer.GetFromJsonAsync<JsonElement>("/api/auth/me")).GetProperty("id").GetGuid();
        await EventuallyAsync(() => admin.GetFromJsonAsync<JsonElement>("/api/live"), s => s.GetProperty("available").GetBoolean());

        var login = await factory.CreateClient().PostAsJsonAsync("/api/auth/login?useTokens=true", new { userName = "anna", password = "noch-geheimer-456" });
        var token = (await login.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString();
        var ws = factory.Server.CreateWebSocketClient();
        ws.ConfigureRequest = r => r.Headers.Authorization = $"Bearer {token}";
        var uri = new Uri(factory.Server.BaseAddress, $"/api/live/{id}/ws");
        using var socket = await ws.ConnectAsync(uri, CancellationToken.None);

        // Nur die Aufnahmen zu sperren lässt das Live-Bild laufen
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var receive = socket.ReceiveAsync(new byte[1024], timeout.Token);
        (await admin.PutAsJsonAsync($"/api/users/{user}/cameras", new[] { new { cameraId = id, live = true, recordings = false } })).EnsureSuccessStatusCode();
        await Task.Delay(500);
        Assert.False(receive.IsCompleted);

        (await admin.PutAsJsonAsync($"/api/users/{user}/cameras", new[] { new { cameraId = id, live = false, recordings = false } })).EnsureSuccessStatusCode();
        try
        {
            Assert.Equal(WebSocketMessageType.Close, (await receive).MessageType);
        }
        catch (Exception ex) when (ex is WebSocketException or IOException) { /* Hart getrennt ist ebenso in Ordnung */ }
        Assert.False(timeout.IsCancellationRequested);
        await Assert.ThrowsAnyAsync<Exception>(() => ws.ConnectAsync(uri, CancellationToken.None));
    }

    [Fact]
    public async Task MitGo2rtc_GeloeschteKameraVerschwindetAusGo2rtc()
    {
        using var factory = CreateFactoryWithGo2rtc();
        var admin = await factory.CreateAdminClientAsync();
        var id = await CreateCameraAsync(admin, "rtsp://127.0.0.1:9/nichts");
        var go2rtc = (Go2rtcClient)factory.Services.GetService(typeof(Go2rtcClient))!;

        var streams = await EventuallyAsync(() => SafeStreamsAsync(go2rtc), s => s.ContainsKey(LiveStreams.Name(id)));
        Assert.Contains(LiveStreams.Name(id), streams.Keys);
        Assert.EndsWith("#backchannel=0", streams[LiveStreams.Name(id)]);

        (await admin.DeleteAsync($"/api/cameras/{id}")).EnsureSuccessStatusCode();
        streams = await EventuallyAsync(() => SafeStreamsAsync(go2rtc), s => !s.ContainsKey(LiveStreams.Name(id)));
        Assert.DoesNotContain(LiveStreams.Name(id), streams.Keys);
    }

    /// <summary>ffprobe auf eine Adresse; liefert den Videocodec oder null, wenn die Verbindung scheitert.</summary>
    private static async Task<string?> ProbeCodecAsync(string url)
    {
        var psi = new ProcessStartInfo("ffprobe") { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in new[] { "-v", "error", "-rtsp_transport", "tcp", "-timeout", "8000000", "-select_streams", "v:0",
                     "-show_entries", "stream=codec_name", "-of", "csv=p=0", url })
            psi.ArgumentList.Add(arg);
        using var process = Process.Start(psi)!;
        var output = process.StandardOutput.ReadToEndAsync();
        _ = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        return process.ExitCode == 0 ? (await output).Trim() : null;
    }

    [Fact]
    public async Task NurEineVerbindung_AufnahmeUndErkennungHolenBildUeberGo2rtc()
    {
        using var camera = new FakeCamera();
        using var factory = CreateFactoryWithGo2rtc();
        var admin = await factory.CreateAdminClientAsync();
        var id = await CreateCameraAsync(admin, camera.Url);
        await EventuallyAsync(() => admin.GetFromJsonAsync<JsonElement>("/api/live"), s => s.GetProperty("available").GetBoolean());

        // Standard für neue Kameras: an
        var dto = await admin.GetFromJsonAsync<JsonElement>($"/api/cameras/{id}");
        Assert.True(dto.GetProperty("singleConnection").GetBoolean());

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<LittleSister.Infrastructure.Data.LittleSisterDbContext>();
        var saved = await db.Cameras.FindAsync(id);
        var streams = factory.Services.GetRequiredService<CameraStreams>();
        var port = factory.Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<LittleSisterOptions>>().Value.Live.RtspPort;

        // Aufnahme (Hauptstream) und Bilderkennung (Substream, hier ersatzweise Hauptstream) zeigen auf go2rtc
        var url = streams.Url(saved!, main: true);
        Assert.StartsWith("rtsp://littlesister:", url);
        Assert.EndsWith($"@127.0.0.1:{port}/{LiveStreams.Name(id)}", url);
        Assert.Equal(url, streams.Url(saved!, main: false));
        Assert.Equal("h264", await EventuallyAsync(() => ProbeCodecAsync(url), c => c is not null, 30));

        // Hinweis: go2rtc 1.9.14 prüft das RTSP-Passwort bei Verbindungen von 127.0.0.1 nicht (siehe LiveSupervisor.BuildConfig)

        // Stream-Prüfung im Formular geht bei gespeicherten Kameras ebenfalls über go2rtc
        var probe = await admin.PostAsJsonAsync("/api/cameras/test-stream", new { url = camera.Url, cameraId = id });
        Assert.True((await probe.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("success").GetBoolean());

        // Ausgeschaltet: wie bisher direkt zur Kamera
        saved!.SingleConnection = false;
        Assert.Equal(camera.Url, streams.Url(saved, main: true));
    }

    /// <summary>Aufnahme mit Vorlauf und Bilderkennung zugleich: bei der Kamera kommt nur eine Verbindung an (Issue #59).</summary>
    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 2)]
    public async Task NurEineVerbindung_AufnahmeUndBewegungTeilenSichEineVerbindung(bool singleConnection, int expected)
    {
        using var camera = new FakeCamera();
        using var factory = CreateFactoryWithGo2rtc();
        factory.Settings["LittleSister:Recording:SegmentSeconds"] = "1";
        var admin = await factory.CreateAdminClientAsync();
        await EventuallyAsync(() => admin.GetFromJsonAsync<JsonElement>("/api/live"), s => s.GetProperty("available").GetBoolean());
        var created = await admin.PostAsJsonAsync("/api/cameras", new
        {
            name = "Eine Verbindung", mainStreamUrl = camera.Url, recordingEnabled = true, recordingMode = "Motion",
            preRollSeconds = 5, motionDetection = "Video", quotaGb = 1, singleConnection,
        });
        created.EnsureSuccessStatusCode();
        var id = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        // Bilderkennung meldet sich erst nach dem ersten Bild; dann laufen Zwischenspeicher und Erkennung
        var status = await EventuallyAsync(() => admin.GetFromJsonAsync<JsonElement>($"/api/cameras/{id}"),
            c => c.GetProperty("status").GetProperty("events").GetString() == "Connected", 30);
        Assert.Equal("Connected", status.GetProperty("status").GetProperty("events").GetString());
        var connections = await EventuallyAsync(camera.ConnectionsAsync, n => n == expected, 15);
        Assert.Equal(expected, connections);
        // Und es bleibt dabei
        await Task.Delay(2000);
        Assert.Equal(expected, await camera.ConnectionsAsync());
    }

    /// <summary>
    /// Der regelmäßige Abgleich darf laufende Streams nicht neu anlegen: go2rtc behielte die alte Verbindung,
    /// und jeder neue Zuschauer öffnete eine weitere zur Kamera.
    /// </summary>
    [Fact]
    public async Task Abgleich_LaesstLaufendeStreamsInRuhe_UndOeffnetKeineWeiterenVerbindungen()
    {
        using var camera = new FakeCamera();
        using var factory = CreateFactoryWithGo2rtc();
        var admin = await factory.CreateAdminClientAsync();
        await EventuallyAsync(() => admin.GetFromJsonAsync<JsonElement>("/api/live"), s => s.GetProperty("available").GetBoolean());
        var created = await admin.PostAsJsonAsync("/api/cameras", new { name = "Dauer", mainStreamUrl = camera.Url, recordingEnabled = true, quotaGb = 1 });
        var id = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        Assert.Equal(1, await EventuallyAsync(camera.ConnectionsAsync, n => n == 1, 30));

        var go2rtc = factory.Services.GetRequiredService<Go2rtcClient>();
        for (var i = 0; i < 3; i++)
        {
            // Eine weitere Kamera löst den Abgleich sofort aus; sie taucht in go2rtc auf, sobald er durch ist
            var other = await CreateCameraAsync(admin, $"rtsp://127.0.0.1:9/nichts{i}");
            var streams = await EventuallyAsync(() => SafeStreamsAsync(go2rtc), s => s.ContainsKey(LiveStreams.Name(other)));
            Assert.Contains(LiveStreams.Name(other), streams.Keys);

            // Neuer Zuschauer: hängt sich an die vorhandene Verbindung
            var snapshot = await EventuallyAsync(() => admin.GetAsync($"/api/live/{id}/snapshot"), r => r.IsSuccessStatusCode, 30);
            Assert.Equal(HttpStatusCode.OK, snapshot.StatusCode);
            using var viewer = Process.Start(new ProcessStartInfo("ffmpeg",
                $"-loglevel quiet -nostdin -rtsp_transport tcp -i {factory.Services.GetRequiredService<CameraStreams>().Url(new LittleSister.Core.Cameras.Camera { Id = id }, main: true)} -t 2 -c copy -f null -"))!;
            await Task.Delay(1500);
            Assert.Equal(1, await camera.ConnectionsAsync());
            await viewer.WaitForExitAsync();
        }
    }

    [Fact]
    public async Task NurEineVerbindung_DaueraufnahmeUeberGo2rtcSchreibtSegmente()
    {
        using var camera = new FakeCamera();
        using var factory = CreateFactoryWithGo2rtc();
        factory.Settings["LittleSister:Recording:SegmentSeconds"] = "1";
        var admin = await factory.CreateAdminClientAsync();
        await EventuallyAsync(() => admin.GetFromJsonAsync<JsonElement>("/api/live"), s => s.GetProperty("available").GetBoolean());
        var created = await admin.PostAsJsonAsync("/api/cameras", new { name = "Dauer", mainStreamUrl = camera.Url, recordingEnabled = true, quotaGb = 1 });
        var id = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        var count = await EventuallyAsync(async () =>
        {
            using var scope = factory.Services.CreateScope();
            return await scope.ServiceProvider.GetRequiredService<LittleSister.Infrastructure.Data.LittleSisterDbContext>()
                .Segments.CountAsync(s => s.CameraId == id);
        }, n => n >= 3, 30);
        Assert.True(count >= 3, $"Nur {count} Segmente über go2rtc aufgenommen");
        Assert.Equal(1, await camera.ConnectionsAsync());
    }

    [Fact]
    public async Task NurEineVerbindung_OhneGo2rtc_DirektZurKamera()
    {
        using var factory = new LittleSisterFactory();
        var admin = await factory.CreateAdminClientAsync();
        await EventuallyAsync(() => admin.GetFromJsonAsync<JsonElement>("/api/live"), s => s.GetProperty("error").GetString() == "go2rtcMissing");
        var streams = factory.Services.GetRequiredService<CameraStreams>();
        var camera = new LittleSister.Core.Cameras.Camera { MainStreamUrl = "rtsp://10.0.0.5/main", SubStreamUrl = "rtsp://10.0.0.5/sub" };
        Assert.False(streams.UsesRelay(camera));
        Assert.Equal("rtsp://10.0.0.5/sub", streams.Url(camera, main: false));
    }

    /// <summary>Lehnt go2rtc die Quelle einer Kamera ab, müssen die übrigen Kameras trotzdem ankommen.</summary>
    [Fact]
    public async Task Abgleich_AbgelehnteQuelleHaeltAndereKamerasNichtAuf()
    {
        using var root = CreateFactoryWithGo2rtc();
        using var factory = root.WithWebHostBuilder(b => b.ConfigureServices(s => s.AddSingleton<ILiveSourceFactory, RejectedSourceFactory>()));
        var go2rtc = factory.Services.GetRequiredService<Go2rtcClient>();
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<LittleSister.Infrastructure.Data.LittleSisterDbContext>();
        // Die abgelehnte Kamera zuerst, damit die anderen im Abgleich nach ihr kommen
        var cameras = Enumerable.Range(0, 3).Select(i => new LittleSister.Core.Cameras.Camera
        {
            Name = i == 0 ? "abgelehnt" : $"gut{i}", MainStreamUrl = "rtsp://127.0.0.1:9/nichts",
        }).ToList();
        foreach (var camera in cameras)
        {
            db.Cameras.Add(camera);
            await db.SaveChangesAsync();
        }
        factory.Services.GetRequiredService<CameraChanges>().Notify();

        var names = await EventuallyAsync(() => SafeStreamsAsync(go2rtc), s => s.Count == 2);
        Assert.Equal(cameras.Skip(1).Select(c => LiveStreams.Name(c.Id)).Order(), names.Keys.Order());
    }

    private sealed class RejectedSourceFactory : ILiveSourceFactory
    {
        // exec-Quellen nimmt go2rtc über die API nicht an („insecure producer“)
        public string CreateSource(LittleSister.Core.Cameras.Camera camera, string url) => camera.Name == "abgelehnt" ? "exec:true" : url;
    }

    [Fact]
    public void NurEineVerbindung_HauptUndSubstreamHabenEigeneGo2rtcStreams()
    {
        var camera = new LittleSister.Core.Cameras.Camera { MainStreamUrl = "rtsp://k/main", SubStreamUrl = "rtsp://k/sub" };
        Assert.Equal($"rtsp://127.0.0.1:18554/{LiveStreams.HdName(camera.Id)}", CameraStreams.RelayUrl(18554, camera, main: true));
        Assert.Equal($"rtsp://127.0.0.1:18554/{LiveStreams.Name(camera.Id)}", CameraStreams.RelayUrl(18554, camera, main: false));
    }

    private static async Task<Dictionary<string, string?>> SafeStreamsAsync(Go2rtcClient go2rtc)
    {
        try { return await go2rtc.GetStreamsAsync(CancellationToken.None); }
        catch (HttpRequestException) { return []; }
    }

    [Fact]
    public async Task Statusaenderungen_KommenPerSignalR()
    {
        using var factory = new LittleSisterFactory();
        var admin = await factory.CreateAdminClientAsync();
        var token = await factory.LoginTokenAsync();

        var received = new TaskCompletionSource<(Guid Id, JsonElement Status)>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var hub = new HubConnectionBuilder()
            .WithUrl(new Uri(factory.Server.BaseAddress, "/api/hubs/status"), o =>
            {
                o.HttpMessageHandlerFactory = _ => factory.Server.CreateHandler();
                o.Transports = HttpTransportType.LongPolling;
                o.AccessTokenProvider = () => Task.FromResult<string?>(token);
            })
            .Build();
        hub.On<Guid, JsonElement>("status", (id, status) => received.TrySetResult((id, status)));
        await hub.StartAsync();

        // Neue Kamera ohne Aufnahme: der Supervisor meldet sie als "aus"
        var cameraId = await CreateCameraAsync(admin, "rtsp://127.0.0.1:9/nichts");
        var (receivedId, receivedStatus) = await received.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(cameraId, receivedId);
        Assert.Equal("Idle", receivedStatus.GetProperty("state").GetString());
    }

    [Fact]
    public async Task GeaenderteKamerarechte_LassenOberflaecheNeuLaden()
    {
        using var factory = new LittleSisterFactory();
        var admin = await factory.CreateAdminClientAsync();
        var id = await CreateCameraAsync(admin, "rtsp://127.0.0.1:9/nichts");
        var viewer = await factory.CreateUserClientAsync(admin, "anna", "Viewer");
        var user = (await viewer.GetFromJsonAsync<JsonElement>("/api/auth/me")).GetProperty("id").GetGuid();
        var login = await factory.CreateClient().PostAsJsonAsync("/api/auth/login?useTokens=true", new { userName = "anna", password = "noch-geheimer-456" });
        var token = (await login.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString();

        var received = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var hub = new HubConnectionBuilder()
            .WithUrl(new Uri(factory.Server.BaseAddress, "/api/hubs/status"), o =>
            {
                o.HttpMessageHandlerFactory = _ => factory.Server.CreateHandler();
                o.Transports = HttpTransportType.LongPolling;
                o.AccessTokenProvider = () => Task.FromResult(token);
            })
            .Build();
        hub.On("access", () => received.TrySetResult());
        await hub.StartAsync();

        (await admin.PutAsJsonAsync($"/api/users/{user}/cameras", new[] { new { cameraId = id, live = false, recordings = false } })).EnsureSuccessStatusCode();
        await received.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task KiRahmen_NurAnZuschauer_UndAbmeldenBeimTrennen()
    {
        using var factory = new LittleSisterFactory();
        await factory.CreateAdminClientAsync();
        var token = await factory.LoginTokenAsync();
        var live = factory.Services.GetRequiredService<LittleSister.Infrastructure.Ai.AiLiveDetections>();
        var cameraId = Guid.NewGuid();

        var received = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        var hub = new HubConnectionBuilder()
            .WithUrl(new Uri(factory.Server.BaseAddress, "/api/hubs/status"), o =>
            {
                o.HttpMessageHandlerFactory = _ => factory.Server.CreateHandler();
                o.Transports = HttpTransportType.LongPolling;
                o.AccessTokenProvider = () => Task.FromResult<string?>(token);
            })
            .Build();
        hub.On<Guid, JsonElement>("detections", (id, frame) =>
        {
            if (id == cameraId)
                received.TrySetResult(frame);
        });
        await hub.StartAsync();
        await hub.InvokeAsync("WatchAi", cameraId, true);
        Assert.True(live.IsWatched(cameraId));
        Assert.True(live.IsFocused(cameraId));

        live.Publish(cameraId, new LittleSister.Infrastructure.Ai.AiLiveFrame(DateTimeOffset.UtcNow,
            [new LittleSister.Infrastructure.Ai.AiLiveBox("person", 0.87f, 0.1f, 0.2f, 0.3f, 0.4f, true)]));
        var frame = await received.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var box = frame.GetProperty("boxes")[0];
        Assert.Equal("person", box.GetProperty("label").GetString());
        Assert.True(box.GetProperty("counts").GetBoolean());

        // Verbindung weg: Kamera gilt nicht mehr als angesehen
        await hub.DisposeAsync();
        for (var i = 0; i < 50 && live.IsWatched(cameraId); i++)
            await Task.Delay(100);
        Assert.False(live.IsWatched(cameraId));
    }

    [Fact]
    public void Konfiguration_HaeltGo2rtcApiLokalUndOhneFremdeServer()
    {
        var credentials = new Go2rtcCredentials();
        var config = JsonDocument.Parse(LiveSupervisor.BuildConfig(new LiveOptions { ApiPort = 1984, WebRtcPort = 8555, RtspPort = 18554 }, "ffmpeg", credentials)).RootElement;
        var api = config.GetProperty("api");
        Assert.Equal("127.0.0.1:1984", api.GetProperty("listen").GetString());
        // Anmeldung auch von 127.0.0.1 aus, damit andere lokale Prozesse die API nicht nutzen können
        Assert.Equal(credentials.Password, api.GetProperty("password").GetString());
        Assert.True(api.GetProperty("local_auth").GetBoolean());
        Assert.Equal(48, credentials.Password.Length);
        Assert.NotEqual(credentials.Password, new Go2rtcCredentials().Password);
        // Keine Module für beliebige Befehle (echo/expr) und exec nur für ffmpeg
        var modules = config.GetProperty("app").GetProperty("modules").EnumerateArray().Select(m => m.GetString()).ToList();
        Assert.DoesNotContain("echo", modules);
        Assert.DoesNotContain("expr", modules);
        Assert.Equal(["ffmpeg"], config.GetProperty("exec").GetProperty("allow_paths").EnumerateArray().Select(m => m.GetString()));
        // RTSP-Restream nur intern und nur mit Anmeldung
        var rtsp = config.GetProperty("rtsp");
        Assert.Equal("127.0.0.1:18554", rtsp.GetProperty("listen").GetString());
        Assert.Equal(credentials.Username, rtsp.GetProperty("username").GetString());
        Assert.Equal(credentials.Password, rtsp.GetProperty("password").GetString());
        Assert.Equal(0, config.GetProperty("webrtc").GetProperty("ice_servers").GetArrayLength());
    }
}

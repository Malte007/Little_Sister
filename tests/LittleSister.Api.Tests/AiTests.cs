using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace LittleSister.Api.Tests;

/// <summary>KI-Erkennung einrichten und je Kamera einstellen.</summary>
public class AiTests
{
    private static readonly string? OpenVino = Environment.GetEnvironmentVariable("LITTLESISTER_TEST_OPENVINO");
    private static readonly string? Yolox = Environment.GetEnvironmentVariable("LITTLESISTER_TEST_YOLOX");

    [Fact]
    public async Task AbWerk_KiAus_UndEinschaltenBrauchtModell()
    {
        using var factory = new LittleSisterFactory();
        var admin = await factory.CreateAdminClientAsync();

        var raw = await admin.GetAsync("/api/ai");
        Assert.True(raw.IsSuccessStatusCode, await raw.Content.ReadAsStringAsync());
        var overview = await raw.Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(overview.GetProperty("settings").GetProperty("enabled").GetBoolean());
        Assert.Equal("Auto", overview.GetProperty("settings").GetProperty("device").GetString());
        Assert.Equal("Off", overview.GetProperty("status").GetProperty("state").GetString());

        var noModel = await admin.PutAsJsonAsync("/api/ai/settings", new { enabled = true, modelId = (string?)null, device = "Auto" });
        Assert.Equal(HttpStatusCode.BadRequest, noModel.StatusCode);
        Assert.Contains("aiNoModel", await noModel.Content.ReadAsStringAsync());

        var unknown = await admin.PutAsJsonAsync("/api/ai/settings", new { enabled = true, modelId = "dfine-s", device = "Radar" });
        var body = await unknown.Content.ReadAsStringAsync();
        Assert.Contains("aiModelNotInstalled", body);
        Assert.Contains("invalidAiDevice", body);
    }

    [Fact]
    public async Task NurAdmin_DarfKiEinrichten()
    {
        using var factory = new LittleSisterFactory();
        var admin = await factory.CreateAdminClientAsync();
        var viewer = await factory.CreateUserClientAsync(admin, "gast", "Viewer");
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.GetAsync("/api/ai")).StatusCode);
    }

    [Fact]
    public async Task Modellliste_ZeigtKatalogMitZustand()
    {
        using var factory = new LittleSisterFactory();
        var admin = await factory.CreateAdminClientAsync();
        var models = await admin.GetFromJsonAsync<JsonElement>("/api/ai/models");
        var ids = models.EnumerateArray().Select(m => m.GetProperty("id").GetString()).ToList();
        Assert.Equal(["dfine-n", "dfine-s", "dfine-m", "dfine-l", "yolox-nano", "yolox-tiny", "yolox-s", "yolox-m", "yolox-l"], ids);
        Assert.True(models[1].GetProperty("recommended").GetBoolean());
        // Ohne Internet „Offline“, sonst „Available“; installiert ist ab Werk nichts
        Assert.All(models.EnumerateArray(), m => Assert.Contains(m.GetProperty("state").GetString(), new[] { "Available", "Offline" }));
    }

    [Fact]
    public async Task Upload_KeineOnnxDatei_Abgelehnt()
    {
        using var factory = new LittleSisterFactory();
        var admin = await factory.CreateAdminClientAsync();
        using var form = new MultipartFormDataContent { { new ByteArrayContent([1, 2, 3]), "file", "bild.jpg" } };
        var response = await admin.PostAsync("/api/ai/models/upload", form);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("aiOnnxRequired", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Kamera_MitKiErkennung_SpeichertEinstellungenUndExportiertSie()
    {
        using var factory = new LittleSisterFactory();
        var admin = await factory.CreateAdminClientAsync();
        var response = await admin.PostAsJsonAsync("/api/cameras", new
        {
            name = "Hof", mainStreamUrl = "rtsp://cam/1", quotaGb = 1, recordingMode = "Motion", motionDetection = "Ai",
            aiObjects = new[] { "person", "dog" }, aiSensitivity = "High", aiFramesPerSecond = 4, aiMinOverlapPercent = 50, aiUseMainStream = true,
        });
        response.EnsureSuccessStatusCode();
        var camera = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Ai", camera.GetProperty("motionDetection").GetString());
        Assert.Equal(["person", "dog"], camera.GetProperty("aiObjects").EnumerateArray().Select(o => o.GetString()));
        Assert.Equal("High", camera.GetProperty("aiSensitivity").GetString());
        Assert.Equal(4, camera.GetProperty("aiFramesPerSecond").GetInt32());
        Assert.Equal(50, camera.GetProperty("aiMinOverlapPercent").GetInt32());
        Assert.True(camera.GetProperty("aiUseMainStream").GetBoolean());

        var file = await admin.GetFromJsonAsync<JsonElement>("/api/cameras/export");
        Assert.Equal(2, file.GetProperty("version").GetInt32());
        Assert.Equal("High", file.GetProperty("cameras")[0].GetProperty("aiSensitivity").GetString());

        // Ältere Exportdatei ohne KI-Felder: Startwerte (Personen und Fahrzeuge, mittel, 2 Bilder/s, 30 %)
        var old = await admin.PostAsJsonAsync("/api/cameras/import", new
        {
            format = "little-sister-cameras", version = 1, exportedAtUtc = DateTimeOffset.UtcNow,
            cameras = new[] { new { name = "Alt", mainStreamUrl = "rtsp://cam/2", recordingEnabled = true, quotaGb = 1.0 } },
        });
        old.EnsureSuccessStatusCode();
        var id = (await old.Content.ReadFromJsonAsync<JsonElement>())[0].GetProperty("id").GetGuid();
        var imported = await admin.GetFromJsonAsync<JsonElement>($"/api/cameras/{id}");
        Assert.Contains("car", imported.GetProperty("aiObjects").EnumerateArray().Select(o => o.GetString()));
        Assert.Equal("Medium", imported.GetProperty("aiSensitivity").GetString());
        Assert.Equal(2, imported.GetProperty("aiFramesPerSecond").GetInt32());
        Assert.Equal(30, imported.GetProperty("aiMinOverlapPercent").GetInt32());
    }

    [Fact]
    public async Task Kamera_KiWerteAusserhalbDerGrenzen_400()
    {
        using var factory = new LittleSisterFactory();
        var admin = await factory.CreateAdminClientAsync();
        var response = await admin.PostAsJsonAsync("/api/cameras", new
        {
            name = "Hof", mainStreamUrl = "rtsp://cam/1", quotaGb = 1, recordingMode = "Motion", motionDetection = "Ai",
            aiObjects = Array.Empty<string>(), aiSensitivity = "Extrem", aiFramesPerSecond = 11, aiMinOverlapPercent = 0,
        });
        var body = await response.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        foreach (var code in new[] { "invalidAiObjects", "invalidAiSensitivity", "aiFramesPerSecond", "aiMinOverlapPercent" })
            Assert.Contains(code, body);
    }

    /// <summary>
    /// Echter Ablauf mit OpenVINO: Modell hochladen, wird automatisch erkannt, KI einschalten, Status „Ready“ auf der CPU.
    /// Nur mit LITTLESISTER_TEST_OPENVINO und LITTLESISTER_TEST_YOLOX, sonst endet der Test sofort.
    /// </summary>
    [Fact]
    public async Task MitOpenVino_UploadUndEinschalten_KiBereit()
    {
        if (OpenVino is null || Yolox is null)
            return;
        using var factory = new LittleSisterFactory();
        factory.Settings["LittleSister:Ai:OpenVinoPath"] = OpenVino;
        var admin = await factory.CreateAdminClientAsync();

        using var form = new MultipartFormDataContent();
        var file = new StreamContent(File.OpenRead(Yolox));
        file.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        form.Add(file, "file", "yolox_s.onnx");
        var upload = await admin.PostAsync("/api/ai/models/upload", form);
        Assert.Equal(HttpStatusCode.OK, upload.StatusCode);
        var model = await upload.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Yolox", model.GetProperty("family").GetString());
        var id = model.GetProperty("id").GetString();
        // Erstes Modell wird gleich ausgewählt
        var overview = await admin.GetFromJsonAsync<JsonElement>("/api/ai");
        Assert.Equal(id, overview.GetProperty("settings").GetProperty("modelId").GetString());

        (await admin.PutAsJsonAsync("/api/ai/settings", new { enabled = true, modelId = id, device = "Auto" })).EnsureSuccessStatusCode();
        JsonElement status = default;
        for (var i = 0; i < 100; i++)
        {
            status = (await admin.GetFromJsonAsync<JsonElement>("/api/ai")).GetProperty("status");
            if (status.GetProperty("state").GetString() is "Ready" or "Unavailable")
                break;
            await Task.Delay(200);
        }
        Assert.Equal("Ready", status.GetProperty("state").GetString());
        Assert.Equal("CPU", status.GetProperty("device").GetString());
        Assert.False(string.IsNullOrEmpty(status.GetProperty("deviceName").GetString()));

        var models = await admin.GetFromJsonAsync<JsonElement>("/api/ai/models");
        Assert.Contains(models.EnumerateArray(), m => m.GetProperty("id").GetString() == id && m.GetProperty("state").GetString() == "Installed");
    }

    [Fact]
    public async Task ExternerServer_BrauchtAdresseUndModell()
    {
        using var factory = new LittleSisterFactory();
        var admin = await factory.CreateAdminClientAsync();

        var missing = await admin.PutAsJsonAsync("/api/ai/settings", new { enabled = true, modelId = (string?)null, device = "Auto", engine = "External" });
        var body = await missing.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
        Assert.Contains("aiExternalUrlRequired", body);
        Assert.Contains("aiExternalModelRequired", body);
        Assert.DoesNotContain("aiNoModel", body);

        var invalid = await admin.PutAsJsonAsync("/api/ai/settings",
            new { enabled = false, modelId = (string?)null, device = "Auto", engine = "Wolke", externalUrl = "ftp://x" });
        body = await invalid.Content.ReadAsStringAsync();
        Assert.Contains("invalidAiEngine", body);
        Assert.Contains("aiExternalUrlInvalid", body);
    }

    [Fact]
    public async Task ExternerServer_WirdBereit_UndMeldetAusfall()
    {
        using var server = FakeKServe.Start();
        using var factory = new LittleSisterFactory();
        var admin = await factory.CreateAdminClientAsync();

        var saved = await admin.PutAsJsonAsync("/api/ai/settings", new
        {
            enabled = true, modelId = (string?)null, device = "Auto", engine = "External", externalUrl = server.Url, externalModel = "yolox_s",
        });
        Assert.True(saved.IsSuccessStatusCode, await saved.Content.ReadAsStringAsync());
        var status = await WaitSettledAsync(admin);
        Assert.Equal("Ready", status.GetProperty("state").GetString());
        Assert.Equal("External", status.GetProperty("device").GetString());
        Assert.Equal("/v2/models/yolox_s", server.LastPath);
        var settings = (await admin.GetFromJsonAsync<JsonElement>("/api/ai")).GetProperty("settings");
        Assert.Equal("External", settings.GetProperty("engine").GetString());

        // Falscher Modellname: Server antwortet 404
        (await admin.PutAsJsonAsync("/api/ai/settings", new
        {
            enabled = true, modelId = (string?)null, device = "Auto", engine = "External", externalUrl = server.Url, externalModel = "gibtsnicht",
        })).EnsureSuccessStatusCode();
        status = await WaitSettledAsync(admin);
        Assert.Equal("Unavailable", status.GetProperty("state").GetString());
        Assert.Equal("aiExternalModelMissing", status.GetProperty("reason").GetString());
    }

    private static async Task<JsonElement> WaitSettledAsync(HttpClient admin)
    {
        JsonElement status = default;
        for (var i = 0; i < 100; i++)
        {
            status = (await admin.GetFromJsonAsync<JsonElement>("/api/ai")).GetProperty("status");
            // Kurz nach dem Speichern steht evtl. noch der alte Zustand: erst nach einem Abgleich zählt Ready/Unavailable
            if (i > 2 && status.GetProperty("state").GetString() is "Ready" or "Unavailable")
                break;
            await Task.Delay(100);
        }
        return status;
    }

    /// <summary>Minimaler KI-Server auf localhost: kennt nur das Modell „yolox_s“ (YOLOX, 64 px).</summary>
    private sealed class FakeKServe : IDisposable
    {
        private readonly HttpListener listener;
        private readonly CancellationTokenSource stop = new();

        public string Url { get; }
        public string? LastPath { get; private set; }

        private FakeKServe(HttpListener listener, string url)
        {
            this.listener = listener;
            Url = url;
            _ = Task.Run(LoopAsync);
        }

        public static FakeKServe Start()
        {
            // Freien Port suchen, dann HttpListener darauf starten
            var probe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            var port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            var url = $"http://127.0.0.1:{port}/";
            var listener = new HttpListener();
            listener.Prefixes.Add(url);
            listener.Start();
            return new FakeKServe(listener, url);
        }

        private async Task LoopAsync()
        {
            while (!stop.IsCancellationRequested)
            {
                HttpListenerContext context;
                try { context = await listener.GetContextAsync(); }
                catch (Exception) { return; }
                LastPath = context.Request.Url!.AbsolutePath;
                var known = LastPath == "/v2/models/yolox_s";
                context.Response.StatusCode = known ? 200 : 404;
                var json = known
                    ? """{"name":"yolox_s","inputs":[{"name":"images","datatype":"FP32","shape":[1,3,64,64]}],"outputs":[{"name":"output","datatype":"FP32","shape":[1,84,85]}]}"""
                    : """{"error":"Model with requested name is not found"}""";
                var bytes = System.Text.Encoding.UTF8.GetBytes(json);
                await context.Response.OutputStream.WriteAsync(bytes);
                context.Response.Close();
            }
        }

        public void Dispose()
        {
            stop.Cancel();
            listener.Close();
        }
    }
}

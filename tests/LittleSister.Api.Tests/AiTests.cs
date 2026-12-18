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
}

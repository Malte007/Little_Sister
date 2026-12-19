using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using LittleSister.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LittleSister.Api.Tests;

public class CameraTests
{
    private static object NewCamera(string name = "Garten", string? password = "kamera-pw") => new
    {
        name,
        mainStreamUrl = "rtsp://192.168.1.20:554/h264Preview_01_main",
        subStreamUrl = "rtsp://192.168.1.20:554/h264Preview_01_sub",
        username = "admin",
        password,
        recordingEnabled = true,
        quotaGb = 200,
        maxRetentionDays = 14,
    };

    [Fact]
    public async Task Admin_LegtKameraAn_PasswortWirdNieAusgeliefert()
    {
        using var factory = new LittleSisterFactory();
        var admin = await factory.CreateAdminClientAsync();

        var created = await admin.PostAsJsonAsync("/api/cameras", NewCamera());
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var json = await created.Content.ReadAsStringAsync();
        Assert.DoesNotContain("kamera-pw", json);
        Assert.Contains("\"hasPassword\":true", json);

        var list = await admin.GetStringAsync("/api/cameras");
        Assert.Contains("Garten", list);
        Assert.DoesNotContain("kamera-pw", list);
    }

    [Fact]
    public async Task Drehung_WirdGespeichert_UngueltigeWirdAbgelehnt()
    {
        using var factory = new LittleSisterFactory();
        var admin = await factory.CreateAdminClientAsync();

        var created = await admin.PostAsJsonAsync("/api/cameras", new { name = "Flur", mainStreamUrl = "rtsp://cam/1", quotaGb = 1, rotation = 90 });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.Equal(90, (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("rotation").GetInt32());

        var invalid = await admin.PostAsJsonAsync("/api/cameras", new { name = "Flur", mainStreamUrl = "rtsp://cam/1", quotaGb = 1, rotation = 45 });
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        Assert.Contains("invalidRotation", await invalid.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Aufnahmemodus_BewegungBrauchtOnvifUndGueltigeZeiten()
    {
        using var factory = new LittleSisterFactory();
        var admin = await factory.CreateAdminClientAsync();

        var created = await admin.PostAsJsonAsync("/api/cameras", new
        {
            name = "Hof", mainStreamUrl = "rtsp://cam/1", quotaGb = 1, onvifAddress = "http://cam:8080",
            recordingMode = "motion", preRollSeconds = 0, postRollSeconds = 2,
        });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var camera = await created.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Motion", camera.GetProperty("recordingMode").GetString());
        // Nur IP und Port eingegeben: Pfad zum Gerätedienst wird ergänzt
        Assert.Equal("http://cam:8080/onvif/device_service", camera.GetProperty("onvifAddress").GetString());
        Assert.Equal(0, camera.GetProperty("preRollSeconds").GetInt32());
        Assert.Equal(2, camera.GetProperty("postRollSeconds").GetInt32());
        Assert.True(camera.GetProperty("recordingEnabled").GetBoolean());

        var noOnvif = await admin.PostAsJsonAsync("/api/cameras", new { name = "Hof", mainStreamUrl = "rtsp://cam/1", quotaGb = 1, recordingMode = "Motion", motionDetection = "Onvif" });
        Assert.Contains("motionNeedsOnvif", await noOnvif.Content.ReadAsStringAsync());

        // Standard ist die Bilderkennung; sie braucht keine ONVIF-Adresse
        var video = await admin.PostAsJsonAsync("/api/cameras", new { name = "Hof", mainStreamUrl = "rtsp://cam/1", quotaGb = 1, recordingMode = "Motion", motionSensitivity = 70 });
        Assert.Equal(HttpStatusCode.Created, video.StatusCode);
        var videoCamera = await video.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Video", videoCamera.GetProperty("motionDetection").GetString());
        Assert.Equal(70, videoCamera.GetProperty("motionSensitivity").GetInt32());

        // Erkennungsbereiche: werden gespeichert; alle Felder aktiv heißt ganzes Bild
        var zones = string.Concat(Enumerable.Repeat(new string('1', 8) + new string('0', 8), 12));
        var zoned = await admin.PostAsJsonAsync("/api/cameras", new { name = "Hof", mainStreamUrl = "rtsp://cam/1", quotaGb = 1, recordingMode = "Motion", motionZones = zones });
        Assert.Equal(zones, (await zoned.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("motionZones").GetString());
        var full = await admin.PostAsJsonAsync("/api/cameras", new { name = "Hof", mainStreamUrl = "rtsp://cam/1", quotaGb = 1, motionZones = new string('1', 192) });
        Assert.Equal(JsonValueKind.Null, (await full.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("motionZones").ValueKind);
        var empty = await admin.PostAsJsonAsync("/api/cameras", new { name = "Hof", mainStreamUrl = "rtsp://cam/1", quotaGb = 1, motionZones = new string('0', 192) });
        Assert.Contains("invalidZones", await empty.Content.ReadAsStringAsync());

        var badDetection = await admin.PostAsJsonAsync("/api/cameras", new { name = "Hof", mainStreamUrl = "rtsp://cam/1", quotaGb = 1, motionDetection = "Radar", motionSensitivity = 0 });
        var detectionErrors = await badDetection.Content.ReadAsStringAsync();
        Assert.Contains("invalidMotionDetection", detectionErrors);
        Assert.Contains("motionSensitivity", detectionErrors);

        var invalid = await admin.PostAsJsonAsync("/api/cameras", new { name = "Hof", mainStreamUrl = "rtsp://cam/1", quotaGb = 1, recordingMode = "Immer", preRollSeconds = -1 });
        var errors = await invalid.Content.ReadAsStringAsync();
        Assert.Contains("invalidRecordingMode", errors);
        Assert.Contains("preRollSeconds", errors);
    }

    [Fact]
    public async Task Passwort_LiegtVerschluesseltInDerDatenbank()
    {
        using var factory = new LittleSisterFactory();
        var admin = await factory.CreateAdminClientAsync();
        await admin.PostAsJsonAsync("/api/cameras", NewCamera());

        using var scope = factory.Services.CreateScope();
        var camera = await scope.ServiceProvider.GetRequiredService<LittleSisterDbContext>().Cameras.SingleAsync();
        Assert.NotNull(camera.ProtectedPassword);
        Assert.NotEqual("kamera-pw", camera.ProtectedPassword);
    }

    [Fact]
    public async Task ZugangsdatenInDerUrl_WerdenAbgetrennt()
    {
        using var factory = new LittleSisterFactory();
        var admin = await factory.CreateAdminClientAsync();

        var response = await admin.PostAsJsonAsync("/api/cameras", new
        {
            name = "Einfahrt", mainStreamUrl = "rtsp://admin:p%40ss@192.168.1.21/stream", recordingEnabled = false, quotaGb = 50,
        });
        var camera = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("rtsp://192.168.1.21/stream", camera.GetProperty("mainStreamUrl").GetString());
        Assert.Equal("admin", camera.GetProperty("username").GetString());
        Assert.True(camera.GetProperty("hasPassword").GetBoolean());
    }

    [Fact]
    public async Task Aendern_OhnePasswort_BehaeltAltesPasswort()
    {
        using var factory = new LittleSisterFactory();
        var admin = await factory.CreateAdminClientAsync();
        var created = await (await admin.PostAsJsonAsync("/api/cameras", NewCamera())).Content.ReadFromJsonAsync<JsonElement>();
        var id = created.GetProperty("id").GetGuid();

        var updated = await admin.PutAsJsonAsync($"/api/cameras/{id}", NewCamera("Garten hinten", password: null));
        updated.EnsureSuccessStatusCode();
        var camera = await updated.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Garten hinten", camera.GetProperty("name").GetString());
        Assert.True(camera.GetProperty("hasPassword").GetBoolean());
    }

    [Fact]
    public async Task UngueltigeDaten_ValidationProblem()
    {
        using var factory = new LittleSisterFactory();
        var admin = await factory.CreateAdminClientAsync();

        var response = await admin.PostAsJsonAsync("/api/cameras", new { name = "", mainStreamUrl = "http://x", quotaGb = 0 });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains("rtspUrlRequired", body);
    }

    [Fact]
    public async Task Betrachter_DarfAnsehenAberNichtAnlegen()
    {
        using var factory = new LittleSisterFactory();
        var admin = await factory.CreateAdminClientAsync();
        var viewer = await factory.CreateUserClientAsync(admin, "oma", "Viewer");

        Assert.Equal(HttpStatusCode.OK, (await viewer.GetAsync("/api/cameras")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.PostAsJsonAsync("/api/cameras", NewCamera())).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.PostAsync("/api/onvif/discover", null)).StatusCode);
    }

    [Fact]
    public async Task Loeschen_EntferntKamera()
    {
        using var factory = new LittleSisterFactory();
        var admin = await factory.CreateAdminClientAsync();
        var created = await (await admin.PostAsJsonAsync("/api/cameras", NewCamera())).Content.ReadFromJsonAsync<JsonElement>();
        var id = created.GetProperty("id").GetGuid();

        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/cameras/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"/api/cameras/{id}")).StatusCode);
    }

    [Fact]
    public async Task OnvifProbe_UnerreichbaresGeraet_422()
    {
        using var factory = new LittleSisterFactory();
        var admin = await factory.CreateAdminClientAsync();

        // Port 9 (discard) auf localhost ist praktisch nie offen
        var response = await admin.PostAsJsonAsync("/api/onvif/probe", new { address = "127.0.0.1:9" });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Contains("onvifUnreachable", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task OnvifObjektgruppen_UnerreichbarOhneMeldungen_422_MitGelerntenMeldungen_Gruppen()
    {
        using var factory = new LittleSisterFactory();
        var admin = await factory.CreateAdminClientAsync();
        var cameraId = Guid.NewGuid();

        var none = await admin.PostAsJsonAsync("/api/onvif/object-groups", new { address = "127.0.0.1:9", cameraId });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, none.StatusCode);

        // Die Kamera hat schon Objektmeldungen geschickt (z. B. Reolink nennt sie nicht in GetEventProperties)
        var seen = factory.Services.GetRequiredService<LittleSister.Infrastructure.Events.OnvifObjectGroupsSeen>();
        seen.Add(cameraId, "vehicles");
        seen.Add(cameraId, "persons");
        var learned = await admin.PostAsJsonAsync("/api/onvif/object-groups", new { address = "127.0.0.1:9", cameraId });
        Assert.Equal(HttpStatusCode.OK, learned.StatusCode);
        Assert.Equal(["persons", "vehicles"], await learned.Content.ReadFromJsonAsync<string[]>() ?? []);
    }

    [Fact]
    public async Task Speicher_ZeigtPfadUndGrenze()
    {
        using var factory = new LittleSisterFactory();
        var admin = await factory.CreateAdminClientAsync();

        (await admin.PutAsJsonAsync("/api/storage", new { minFreeGb = 25 })).EnsureSuccessStatusCode();
        var storage = await admin.GetFromJsonAsync<JsonElement>("/api/storage");
        Assert.Equal(factory.RecordingsPath, storage.GetProperty("recordingsPath").GetString());
        Assert.Equal(25, storage.GetProperty("minFreeGb").GetDouble());
        Assert.True(storage.GetProperty("freeBytes").GetInt64() > 0);
    }

    [Fact]
    public async Task Aufnahmeordner_LaesstSichAendern()
    {
        using var factory = new LittleSisterFactory();
        var admin = await factory.CreateAdminClientAsync();
        var newPath = Path.Combine(factory.DataPath, "neue-platte");

        (await admin.PutAsJsonAsync("/api/storage", new { minFreeGb = 10, recordingsPath = newPath })).EnsureSuccessStatusCode();

        var storage = await admin.GetFromJsonAsync<JsonElement>("/api/storage");
        Assert.Equal(newPath, storage.GetProperty("recordingsPath").GetString());
        Assert.True(Directory.Exists(newPath));
    }

    [Fact]
    public async Task Aufnahmeordner_RelativerPfad_WirdAbgelehnt()
    {
        using var factory = new LittleSisterFactory();
        var admin = await factory.CreateAdminClientAsync();
        var viewer = await factory.CreateUserClientAsync(admin, "oma", "Viewer");

        var response = await admin.PutAsJsonAsync("/api/storage", new { minFreeGb = 10, recordingsPath = "relativ/pfad" });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("absolutePathRequired", await response.Content.ReadAsStringAsync());

        var forbidden = await viewer.PutAsJsonAsync("/api/storage", new { minFreeGb = 10, recordingsPath = "/tmp" });
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
    }

    [Fact]
    public async Task Standbild_NurFuerAdminUndNurMitRtspAdresse()
    {
        using var factory = new LittleSisterFactory();
        var admin = await factory.CreateAdminClientAsync();

        var invalid = await admin.PostAsJsonAsync("/api/cameras/snapshot", new { url = "http://kamera/bild.jpg" });
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);

        // Im Test fehlt ffmpeg absichtlich: Fehlercode statt Bild
        var missing = await admin.PostAsJsonAsync("/api/cameras/snapshot", new { url = "rtsp://192.0.2.1/stream" });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, missing.StatusCode);
        Assert.Contains("ffmpegMissing", await missing.Content.ReadAsStringAsync());

        var viewer = await factory.CreateUserClientAsync(admin, "betrachter", "Viewer");
        var forbidden = await viewer.PostAsJsonAsync("/api/cameras/snapshot", new { url = "rtsp://192.0.2.1/stream" });
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
    }
}

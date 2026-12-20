using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace LittleSister.Api.Tests;

public class LayoutTests
{
    private static async Task<string> AddCameraAsync(HttpClient admin, string name)
    {
        var response = await admin.PostAsJsonAsync("/api/cameras", new { name, mainStreamUrl = "rtsp://cam/1", quotaGb = 1, recordingMode = "Off" });
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString()!;
    }

    private static async Task<JsonElement[]> CamerasAsync(HttpClient client) =>
        [.. (await client.GetFromJsonAsync<JsonElement>("/api/cameras")).EnumerateArray()];

    [Fact]
    public async Task NeueKameras_KommenAnsEnde_OhneGruppe()
    {
        using var factory = new LittleSisterFactory();
        var admin = await factory.CreateAdminClientAsync();
        await AddCameraAsync(admin, "Zaun");
        await AddCameraAsync(admin, "Auffahrt");

        var cameras = await CamerasAsync(admin);
        // Reihenfolge des Anlegens, nicht alphabetisch
        Assert.Equal(["Zaun", "Auffahrt"], cameras.Select(c => c.GetProperty("name").GetString()));
        Assert.All(cameras, c => Assert.Equal(JsonValueKind.Null, c.GetProperty("groupId").ValueKind));
        Assert.All(cameras, c => Assert.Equal("Normal", c.GetProperty("tileSize").GetString()));

        var layout = await admin.GetFromJsonAsync<JsonElement>("/api/layout");
        Assert.Equal(0, layout.GetProperty("columns").GetInt32());
        Assert.Equal(0, layout.GetProperty("groups").GetArrayLength());
    }

    [Fact]
    public async Task Admin_SpeichertAnordnung_GiltFuerAlle()
    {
        using var factory = new LittleSisterFactory();
        var admin = await factory.CreateAdminClientAsync();
        var hof = await AddCameraAsync(admin, "Hof");
        var flur = await AddCameraAsync(admin, "Flur");
        var garten = await AddCameraAsync(admin, "Garten");

        var saved = await admin.PutAsJsonAsync("/api/layout", new
        {
            columns = 3,
            groups = new[] { new { id = (Guid?)null, name = " Draußen " }, new { id = (Guid?)null, name = "Innen" } },
            tiles = new object[]
            {
                new { cameraId = garten, group = 0, size = "Large", hidden = false },
                new { cameraId = hof, group = 0, size = "Normal", hidden = false },
                new { cameraId = flur, group = 1, size = "Normal", hidden = true },
            },
        });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var layout = await saved.Content.ReadFromJsonAsync<JsonElement>();
        var groups = layout.GetProperty("groups").EnumerateArray().ToArray();
        Assert.Equal(["Draußen", "Innen"], groups.Select(g => g.GetProperty("name").GetString()));
        Assert.Equal(3, layout.GetProperty("columns").GetInt32());

        // Ein Betrachter mit allen Kameras sieht dieselbe Anordnung.
        var viewer = await factory.CreateUserClientAsync(admin, "gast", "Viewer", [Guid.Parse(hof), Guid.Parse(flur), Guid.Parse(garten)]);
        var cameras = await CamerasAsync(viewer);
        Assert.Equal(["Garten", "Hof", "Flur"], cameras.Select(c => c.GetProperty("name").GetString()));
        Assert.Equal("Large", cameras[0].GetProperty("tileSize").GetString());
        Assert.Equal(groups[0].GetProperty("id").GetString(), cameras[1].GetProperty("groupId").GetString());
        Assert.True(cameras[2].GetProperty("hiddenOnHome").GetBoolean());

        // Betrachter darf nicht ändern
        var forbidden = await viewer.PutAsJsonAsync("/api/layout", new { columns = 2, groups = Array.Empty<object>(), tiles = Array.Empty<object>() });
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);

        // Gruppe "Innen" entfernen, "Draußen" umbenennen: Flur ist danach ohne Gruppe, Id von Draußen bleibt
        var draussen = Guid.Parse(groups[0].GetProperty("id").GetString()!);
        var second = await admin.PutAsJsonAsync("/api/layout", new
        {
            columns = 0,
            groups = new[] { new { id = (Guid?)draussen, name = "Hof & Garten" } },
            tiles = new object[] { new { cameraId = hof, group = 0, size = "Normal", hidden = false } },
        });
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        var after = await second.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(draussen.ToString(), after.GetProperty("groups")[0].GetProperty("id").GetString());

        cameras = await CamerasAsync(admin);
        // Hof zuerst (genannt), die übrigen behalten ihre Reihenfolge dahinter
        Assert.Equal(["Hof", "Garten", "Flur"], cameras.Select(c => c.GetProperty("name").GetString()));
        Assert.Equal(JsonValueKind.Null, cameras[2].GetProperty("groupId").ValueKind);
    }

    [Fact]
    public async Task UngueltigeAnordnung_WirdAbgelehnt()
    {
        using var factory = new LittleSisterFactory();
        var admin = await factory.CreateAdminClientAsync();
        var hof = await AddCameraAsync(admin, "Hof");

        var response = await admin.PutAsJsonAsync("/api/layout", new
        {
            columns = 5,
            groups = new[] { new { id = (Guid?)null, name = "  " } },
            tiles = new object[] { new { cameraId = hof, group = 3, size = "Riesig", hidden = false } },
        });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains("invalidColumns", body);
        Assert.Contains("unknownGroup", body);
        Assert.Contains("invalidSize", body);
        Assert.Contains("required", body);
    }
}

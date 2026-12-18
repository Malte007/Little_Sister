using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace LittleSister.Api.Tests;

public class SystemTests
{
    [Fact]
    public async Task Healthz_OhneAnmeldungErreichbar()
    {
        using var factory = new LittleSisterFactory();
        Assert.Equal(HttpStatusCode.OK, (await factory.CreateClient().GetAsync("/healthz")).StatusCode);
    }

    [Fact]
    public async Task UnbekannterApiPfad_404()
    {
        using var factory = new LittleSisterFactory();
        Assert.Equal(HttpStatusCode.NotFound, (await factory.CreateClient().GetAsync("/api/gibtsnicht")).StatusCode);
    }

    [Fact]
    public async Task Migration_LegtDatenbankImDatenordnerAn()
    {
        using var factory = new LittleSisterFactory();
        await factory.CreateClient().GetAsync("/healthz");
        Assert.True(File.Exists(Path.Combine(factory.DataPath, "littlesister.db")));
        Assert.True(Directory.Exists(Path.Combine(factory.DataPath, "keys")));
    }

    [Fact]
    public async Task Zeitzone_NachEinrichtungAenderbar_NurAdmin()
    {
        using var factory = new LittleSisterFactory();
        var admin = await factory.CreateAdminClientAsync();

        var changed = await admin.PutAsJsonAsync("/api/system/settings", new { timeZoneId = "America/New_York" });
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        var info = await admin.GetFromJsonAsync<JsonElement>("/api/system/info");
        Assert.Equal("America/New_York", info.GetProperty("timeZoneId").GetString());

        var unknown = await admin.PutAsJsonAsync("/api/system/settings", new { timeZoneId = "Mond/Krater" });
        Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);

        var viewer = await factory.CreateUserClientAsync(admin, "gast", "Viewer");
        var forbidden = await viewer.PutAsJsonAsync("/api/system/settings", new { timeZoneId = "UTC" });
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
    }
}

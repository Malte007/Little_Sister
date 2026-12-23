using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using LittleSister.Infrastructure.Logging;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace LittleSister.Api.Tests;

public class LogTests
{
    private static async Task<JsonElement[]> EntriesAsync(HttpClient client) =>
        [.. (await client.GetFromJsonAsync<JsonElement>("/api/system/log")).GetProperty("entries").EnumerateArray()];

    [Fact]
    public async Task Protokoll_NurAdmin()
    {
        using var factory = new LittleSisterFactory();
        var admin = await factory.CreateAdminClientAsync();
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync("/api/system/log")).StatusCode);

        var viewer = await factory.CreateUserClientAsync(admin, "gast", "Viewer");
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.GetAsync("/api/system/log")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.GetAsync("/api/system/log/download")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await viewer.PutAsJsonAsync("/api/system/log/debug", new { enabled = true })).StatusCode);
    }

    [Fact]
    public async Task DebugSchalter_WirktSofort_UndWirdGespeichert()
    {
        using var factory = new LittleSisterFactory();
        var admin = await factory.CreateAdminClientAsync();
        var logger = factory.Services.GetRequiredService<ILogger<LogLevelSwitch>>();

        logger.LogDebug("vorher-debug");
        Assert.DoesNotContain(await EntriesAsync(admin), e => e.GetProperty("message").GetString() == "vorher-debug");

        Assert.Equal(HttpStatusCode.NoContent,
            (await admin.PutAsJsonAsync("/api/system/log/debug", new { enabled = true })).StatusCode);
        logger.LogDebug("nachher-debug rtsp://admin:geheim@cam/11");

        var log = await admin.GetFromJsonAsync<JsonElement>("/api/system/log");
        Assert.True(log.GetProperty("debug").GetBoolean());
        var entry = log.GetProperty("entries").EnumerateArray()
            .Single(e => e.GetProperty("message").GetString()!.StartsWith("nachher-debug"));
        Assert.Equal("Debug", entry.GetProperty("level").GetString());
        Assert.Equal("nachher-debug rtsp://***@cam/11", entry.GetProperty("message").GetString());

        // Nur neue Einträge nach der zuletzt gesehenen Nummer
        var id = entry.GetProperty("id").GetInt64();
        var newer = await admin.GetFromJsonAsync<JsonElement>($"/api/system/log?after={id}");
        Assert.All(newer.GetProperty("entries").EnumerateArray(), e => Assert.True(e.GetProperty("id").GetInt64() > id));

        var text = await admin.GetStringAsync("/api/system/log/download");
        Assert.Contains("[Debug] LittleSister.Infrastructure.Logging.LogLevelSwitch: nachher-debug rtsp://***@cam/11", text);
        Assert.DoesNotContain("geheim", text);

        await admin.PutAsJsonAsync("/api/system/log/debug", new { enabled = false });
        logger.LogDebug("aus-debug");
        Assert.DoesNotContain(await EntriesAsync(admin), e => e.GetProperty("message").GetString() == "aus-debug");
    }
}

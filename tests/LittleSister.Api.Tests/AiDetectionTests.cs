using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using LittleSister.Core.Events;
using LittleSister.Infrastructure.Ai;
using LittleSister.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LittleSister.Api.Tests;

/// <summary>Gespeicherte KI-Erkennungen (Pflichtenheft F14/F15): speichern, am Ereignis vermerken, abrufen, löschen.</summary>
public class AiDetectionTests
{
    [Fact]
    public async Task Erkennungen_WerdenGespeichert_UndSindInDerWiedergabeAbrufbar()
    {
        using var factory = new LittleSisterFactory();
        var admin = await factory.CreateAdminClientAsync();
        var response = await admin.PostAsJsonAsync("/api/cameras", new { name = "Hof", mainStreamUrl = "rtsp://192.168.1.20/s", recordingEnabled = false, quotaGb = 10 });
        var id = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var start = DateTimeOffset.UtcNow.AddMinutes(-5);
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<LittleSisterDbContext>();
            db.Events.Add(new CameraEvent { CameraId = id, Kind = CameraEvent.Motion, StartUtc = start, EndUtc = start.AddSeconds(20) });
            await db.SaveChangesAsync();
        }

        // Zwei Bilder während der Bewegung: Person (löst aus), Auto außerhalb des Bereichs (löst nicht aus)
        var recorder = factory.Services.GetRequiredService<AiDetectionRecorder>();
        recorder.Add(id, new AiLiveFrame(start.AddSeconds(2), [new AiLiveBox("person", 0.9f, 0.1f, 0.2f, 0.3f, 0.4f, true)]));
        recorder.Add(id, new AiLiveFrame(start.AddSeconds(3), [
            new AiLiveBox("person", 0.8f, 0.1f, 0.2f, 0.3f, 0.4f, true),
            new AiLiveBox("car", 0.7f, 0.5f, 0.5f, 0.2f, 0.2f, false)]));
        recorder.Add(id, new AiLiveFrame(start.AddSeconds(4), []));
        await recorder.FlushAsync(CancellationToken.None);

        var query = $"fromUtc={Uri.EscapeDataString(start.ToString("O"))}&toUtc={Uri.EscapeDataString(start.AddMinutes(1).ToString("O"))}";
        var frames = await admin.GetFromJsonAsync<JsonElement>($"/api/recordings/{id}/detections?{query}");
        // Leere Bilder werden nicht gespeichert
        Assert.Equal(2, frames.GetArrayLength());
        Assert.Equal(2, frames[1].GetProperty("boxes").GetArrayLength());
        Assert.False(frames[1].GetProperty("boxes")[1].GetProperty("counts").GetBoolean());

        // Nur auslösende Objekte stehen am Ereignis
        var day = await admin.GetFromJsonAsync<JsonElement>($"/api/recordings/{id}/day");
        var ev = day.GetProperty("events").EnumerateArray().Single();
        Assert.Equal("person", Assert.Single(ev.GetProperty("objects").EnumerateArray()).GetString());

        // Zu langer Zeitraum wird abgelehnt
        var tooLong = $"fromUtc={Uri.EscapeDataString(start.ToString("O"))}&toUtc={Uri.EscapeDataString(start.AddHours(1).ToString("O"))}";
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.GetAsync($"/api/recordings/{id}/detections?{tooLong}")).StatusCode);

        // „Alle Aufnahmen löschen“ entfernt auch die Rahmen
        var deleted = await admin.DeleteAsync($"/api/cameras/{id}/recordings");
        Assert.True(deleted.IsSuccessStatusCode, await deleted.Content.ReadAsStringAsync());
        using (var scope = factory.Services.CreateScope())
            Assert.Empty(await scope.ServiceProvider.GetRequiredService<LittleSisterDbContext>().AiDetections.ToListAsync());
    }

    [Fact]
    public async Task Testknopf_OhneBereiteKi_MeldetGrund()
    {
        using var factory = new LittleSisterFactory();
        var admin = await factory.CreateAdminClientAsync();
        var response = await admin.PostAsJsonAsync("/api/cameras", new { name = "Hof", mainStreamUrl = "rtsp://192.168.1.20/s", recordingEnabled = false, quotaGb = 10 });
        var id = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        var result = await admin.PostAsync($"/api/ai/test/{id}", null);
        Assert.Equal(HttpStatusCode.Conflict, result.StatusCode);
        Assert.Contains("aiDisabled", await result.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.NotFound, (await admin.PostAsync($"/api/ai/test/{Guid.NewGuid()}", null)).StatusCode);
    }
}

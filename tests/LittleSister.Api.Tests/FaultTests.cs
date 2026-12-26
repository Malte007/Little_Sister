using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using LittleSister.Core.Cameras;
using LittleSister.Core.Settings;
using LittleSister.Infrastructure.Data;
using LittleSister.Infrastructure.Faults;
using LittleSister.Infrastructure.Recording;
using LittleSister.Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LittleSister.Api.Tests;

/// <summary>Störungen: Warnzeichen für Admins und Mails zu Beginn und Ende.</summary>
public class FaultTests
{
    private sealed class FakeFreeSpace : IFreeSpaceProvider
    {
        public long? Available { get; set; } = long.MaxValue;
        public long? GetAvailableBytes(string path) => Available;
    }

    private static async Task EnableMailAsync(HttpClient admin, int port, bool systemFaults = true, int offlineMinutes = 5)
    {
        (await admin.PutAsJsonAsync("/api/mail", new
        {
            enabled = true, host = "127.0.0.1", port, security = "None", from = "kamera@example.com", lockMinutes = 0, photoDelaySeconds = 0,
            bcc = false, systemFaults, offlineMinutes,
        })).EnsureSuccessStatusCode();
        // Ruhezeit rund um die Uhr: Störungen kommen trotzdem
        (await admin.PutAsJsonAsync("/api/notifications", new
        {
            enabled = true, email = "malte@example.com", quietTimes = new[] { new { days = new[] { 0, 1, 2, 3, 4, 5, 6 }, from = "00:00", to = "00:00" } },
        })).EnsureSuccessStatusCode();
    }

    /// <summary>Kamera direkt anlegen; der Recorder scheitert im Test am fehlenden ffmpeg und gilt damit als ohne Verbindung.</summary>
    private static async Task<Guid> AddCameraAsync(HttpClient admin, string name, string recordingMode = "Continuous", string motionDetection = "Video")
    {
        var response = await admin.PostAsJsonAsync("/api/cameras", new { name, mainStreamUrl = "rtsp://127.0.0.1:9/x", recordingMode, motionDetection, quotaGb = 1 });
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private static async Task WaitForAsync(Func<bool> condition)
    {
        for (var i = 0; i < 200 && !condition(); i++)
            await Task.Delay(50);
        Assert.True(condition());
    }

    private static async Task<string[]> FaultsAsync(HttpClient client) =>
        [.. (await client.GetFromJsonAsync<JsonElement>("/api/system/faults")).EnumerateArray().Select(f => $"{f.GetProperty("kind")} {f.GetProperty("camera")}".Trim())];

    [Fact]
    public async Task KameraOffline_WirdNachDerEingestelltenZeitEinmalGemeldet_UndWennSieWiederDaIst()
    {
        using var smtp = new FakeSmtpServer();
        using var factory = new LittleSisterFactory();
        var admin = await factory.CreateAdminClientAsync();
        await EnableMailAsync(admin, smtp.Port, offlineMinutes: 5);
        var anna = await factory.CreateUserClientAsync(admin, "anna", "Viewer");
        (await anna.PutAsJsonAsync("/api/notifications", new { enabled = true, email = "anna@example.com" })).EnsureSuccessStatusCode();
        var id = await AddCameraAsync(admin, "Garten");
        var statuses = factory.Services.GetRequiredService<CameraStatusRegistry>();
        var monitor = factory.Services.GetRequiredService<FaultMonitor>();
        await WaitForAsync(() => statuses.Get(id).State is CameraState.Error);

        // Der Zustand wechselt bei jedem Versuch zwischen Fehler und Verbindungsaufbau; gezählt wird trotzdem durchgehend
        var start = DateTimeOffset.UtcNow;
        await monitor.CheckAsync(start, default);
        await monitor.CheckAsync(start.AddMinutes(4), default);
        Assert.Empty(await FaultsAsync(admin));
        await monitor.CheckAsync(start.AddMinutes(5.5), default);
        await monitor.CheckAsync(start.AddMinutes(9), default);
        Assert.Equal(["CameraOffline Garten"], await FaultsAsync(admin));
        var began = Assert.Single(await smtp.WaitAsync(1));
        Assert.Equal(["malte@example.com"], began.Recipients); // anna ist kein Admin
        Assert.Equal("Kamera offline – Garten", began.Message.Subject);
        Assert.Contains("Grund: Keine Verbindung zur Kamera", began.Message.TextBody);
        Assert.Equal(HttpStatusCode.Forbidden, (await anna.GetAsync("/api/system/faults")).StatusCode);

        // Wieder da: erst nach einer Minute ohne neuen Abbruch
        await RecordAsync(start.AddMinutes(40));
        Assert.Single(await FaultsAsync(admin));
        await RecordAsync(start.AddMinutes(41.5));
        Assert.Empty(await FaultsAsync(admin));
        var over = (await smtp.WaitAsync(2)).Last();
        Assert.Equal("Kamera wieder online – Garten", over.Message.Subject);
        Assert.Contains("Ausfall: 40 Minuten", over.Message.TextBody);
        Assert.Equal(2, smtp.Mails.Count);

        // Der echte Recorder schreibt den Zustand ständig neu: setzen und sofort prüfen, bis er nicht dazwischenkam
        async Task RecordAsync(DateTimeOffset now)
        {
            (await admin.PutAsJsonAsync("/api/storage", new { minFreeGb = 0 })).EnsureSuccessStatusCode();
            for (var i = 0; i < 20; i++)
            {
                statuses.Update(id, s => s with { State = CameraState.Recording, LastError = null });
                await monitor.CheckAsync(now, default);
                if (statuses.Get(id).State == CameraState.Recording)
                    return;
            }
            Assert.Fail("Zustand ließ sich nicht setzen");
        }
    }

    [Fact]
    public async Task SchalterAus_KeineMail_AberWarnzeichen_UndAusgeschalteteKameraVerschwindetOhneMeldung()
    {
        using var smtp = new FakeSmtpServer();
        using var factory = new LittleSisterFactory();
        var admin = await factory.CreateAdminClientAsync();
        await EnableMailAsync(admin, smtp.Port, systemFaults: false, offlineMinutes: 1);
        var id = await AddCameraAsync(admin, "Garten");
        var monitor = factory.Services.GetRequiredService<FaultMonitor>();
        await WaitForAsync(() => factory.Services.GetRequiredService<CameraStatusRegistry>().Get(id).State is CameraState.Error);
        var changes = 0;
        monitor.Changed += () => changes++;

        var now = DateTimeOffset.UtcNow;
        await monitor.CheckAsync(now, default);
        await monitor.CheckAsync(now.AddMinutes(2), default);
        Assert.Equal(["CameraOffline Garten"], await FaultsAsync(admin));

        using (var scope = factory.Services.CreateScope())
            await scope.ServiceProvider.GetRequiredService<LittleSisterDbContext>().Cameras.ExecuteUpdateAsync(s => s.SetProperty(c => c.RecordingMode, RecordingMode.Off));
        await monitor.CheckAsync(now.AddMinutes(3), default);
        Assert.Empty(await FaultsAsync(admin));
        Assert.Equal(2, changes);
        await Task.Delay(300);
        Assert.Empty(smtp.Mails);
    }

    [Fact]
    public async Task AufnahmeordnerWeg_EineMailStattEinerJeKamera()
    {
        using var smtp = new FakeSmtpServer();
        using var factory = new LittleSisterFactory();
        var admin = await factory.CreateAdminClientAsync();
        await EnableMailAsync(admin, smtp.Port, offlineMinutes: 1);
        await AddCameraAsync(admin, "Hof");
        // Datei statt Ordner: So kann auch kein Recorder den Ordner neu anlegen
        for (var tries = 0; ; tries++)
        {
            try
            {
                Directory.Delete(factory.RecordingsPath, recursive: true);
                await File.WriteAllTextAsync(factory.RecordingsPath, "");
                break;
            }
            catch (Exception e) when (tries < 20 && e is (IOException or UnauthorizedAccessException))
            {
                await Task.Delay(50); // Recorder war schneller und hat ihn gerade wieder angelegt
                Directory.CreateDirectory(factory.RecordingsPath);
            }
        }
        var supervisor = factory.Services.GetRequiredService<RecordingSupervisor>();
        await AddCameraAsync(admin, "Garten"); // stößt den Abgleich an
        await WaitForAsync(() => supervisor.RootMissing);

        var monitor = factory.Services.GetRequiredService<FaultMonitor>();
        var now = DateTimeOffset.UtcNow;
        await monitor.CheckAsync(now, default);
        await monitor.CheckAsync(now.AddMinutes(10), default);
        Assert.Equal(["RecordingsUnavailable"], await FaultsAsync(admin));
        await smtp.WaitAsync(1);
        await Task.Delay(300);
        Assert.Equal("Aufnahmeordner nicht erreichbar", Assert.Single(smtp.Mails).Message.Subject);
    }

    [Fact]
    public async Task SpeicherVoll_NurWennNichtsMehrZuLoeschenIst()
    {
        const long mb = 1024 * 1024, gb = 1024 * mb;
        var space = new FakeFreeSpace();
        using var smtp = new FakeSmtpServer();
        using var factory = new LittleSisterFactory { ConfigureServices = s => s.AddSingleton<IFreeSpaceProvider>(space) };
        var admin = await factory.CreateAdminClientAsync();
        await EnableMailAsync(admin, smtp.Port);
        var response = await admin.PostAsJsonAsync("/api/cameras", new { name = "Hof", mainStreamUrl = "rtsp://127.0.0.1:9/x", recordingEnabled = false, quotaGb = 1 });
        var id = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<LittleSisterDbContext>();
            for (var i = 0; i < 5; i++)
                db.Segments.Add(new() { CameraId = id, StorageRoot = factory.RecordingsPath, RelativePath = $"{i}.mp4", SizeBytes = mb, StartUtc = DateTimeOffset.UtcNow.AddHours(i - 9), EndUtc = DateTimeOffset.UtcNow.AddHours(i - 8) });
            await db.SaveChangesAsync();
        }
        (await admin.PutAsJsonAsync("/api/storage", new { minFreeGb = 20 })).EnsureSuccessStatusCode();
        var retention = factory.Services.GetRequiredService<RetentionService>();
        var monitor = factory.Services.GetRequiredService<FaultMonitor>();
        var now = DateTimeOffset.UtcNow;

        // Ringspeicher voll ist normal: Löschen reicht noch
        space.Available = 20 * gb - 3 * mb;
        Assert.Equal(3, await retention.RunOnceAsync(default));
        await monitor.CheckAsync(now, default);
        Assert.Empty(await FaultsAsync(admin));

        space.Available = 3 * gb;
        await retention.RunOnceAsync(default);
        await monitor.CheckAsync(now, default);
        Assert.Equal(["StorageFull"], await FaultsAsync(admin));
        var mail = Assert.Single(await smtp.WaitAsync(1)).Message;
        Assert.Equal("Speicher voll", mail.Subject);
        Assert.Contains("Frei: 3 GB\nGrenze: 20 GB", mail.TextBody!.ReplaceLineEndings("\n"));

        space.Available = 100 * gb;
        await retention.RunOnceAsync(default);
        await monitor.CheckAsync(now.AddMinutes(1), default);
        await monitor.CheckAsync(now.AddMinutes(7), default);
        Assert.Empty(await FaultsAsync(admin));
        Assert.Equal("Wieder genug Speicher frei", (await smtp.WaitAsync(2)).Last().Message.Subject);
    }

    [Fact]
    public async Task KiAusgefallen_NurWennEineKameraSieNutzt()
    {
        using var smtp = new FakeSmtpServer();
        using var factory = new LittleSisterFactory();
        var admin = await factory.CreateAdminClientAsync();
        await EnableMailAsync(admin, smtp.Port, offlineMinutes: 1440);
        await SetAiAsync(true);
        var detector = factory.Services.GetRequiredService<Infrastructure.Ai.OpenVinoObjectDetector>();
        await WaitForAsync(() => detector.Status.State == "Unavailable");
        var monitor = factory.Services.GetRequiredService<FaultMonitor>();
        var now = DateTimeOffset.UtcNow;

        await monitor.CheckAsync(now, default);
        await monitor.CheckAsync(now.AddMinutes(5), default);
        Assert.Empty(await FaultsAsync(admin));

        await AddCameraAsync(admin, "Hof", "Motion", "Ai");
        await monitor.CheckAsync(now.AddMinutes(6), default);
        Assert.Empty(await FaultsAsync(admin));
        await monitor.CheckAsync(now.AddMinutes(9), default);
        Assert.Equal(["AiFailed"], await FaultsAsync(admin));
        var mail = Assert.Single(await smtp.WaitAsync(1)).Message;
        Assert.Equal("KI ausgefallen", mail.Subject);
        Assert.Contains("Grund: Es ist kein Modell installiert", mail.TextBody);

        // Ausgeschaltet ist keine Störung und auch kein „läuft wieder“
        await SetAiAsync(false);
        await monitor.CheckAsync(now.AddMinutes(12), default);
        Assert.Empty(await FaultsAsync(admin));
        await Task.Delay(300);
        Assert.Single(smtp.Mails);

        async Task SetAiAsync(bool enabled)
        {
            using var scope = factory.Services.CreateScope();
            await scope.ServiceProvider.GetRequiredService<LittleSisterDbContext>().SystemSettings
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.AiEnabled, enabled));
            factory.Services.GetRequiredService<Infrastructure.CameraChanges>().Notify();
        }
    }

    [Fact]
    public async Task Einstellungen_WerdenGespeichertUndGeprueft()
    {
        using var factory = new LittleSisterFactory();
        var admin = await factory.CreateAdminClientAsync();
        var stored = await admin.GetFromJsonAsync<JsonElement>("/api/mail");
        Assert.Equal((true, 5), (stored.GetProperty("systemFaults").GetBoolean(), stored.GetProperty("offlineMinutes").GetInt32()));
        await EnableMailAsync(admin, 25, systemFaults: false, offlineMinutes: 12);
        stored = await admin.GetFromJsonAsync<JsonElement>("/api/mail");
        Assert.Equal((false, 12), (stored.GetProperty("systemFaults").GetBoolean(), stored.GetProperty("offlineMinutes").GetInt32()));
        foreach (var offlineMinutes in new[] { 0, 1441 })
            Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync("/api/mail",
                new { host = "127.0.0.1", port = 25, security = "None", from = "k@example.com", offlineMinutes })).StatusCode);
    }
}

using System.Net;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text.Json;
using LittleSister.Core.Cameras;
using LittleSister.Core.Settings;
using LittleSister.Infrastructure.Ai;
using LittleSister.Infrastructure.Data;
using LittleSister.Infrastructure.Events;
using LittleSister.Infrastructure.Mail;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LittleSister.Api.Tests;

/// <summary>Benachrichtigung per E-Mail: Einstellungen, Empfänger und Versand über einen Test-Mailserver.</summary>
public class MailTests
{
    private const string Secret = "smtp-geheim-789";

    private static object Server(int port, bool enabled = true, string? password = null, string? username = null, int lockMinutes = 0, bool bcc = true,
        string security = "None", bool drawBoxes = false, int photoDelaySeconds = 0) =>
        new { enabled, host = "127.0.0.1", port, security, username, password, from = "kamera@example.com", lockMinutes, photoDelaySeconds, drawBoxes, bcc };

    private static async Task SaveServerAsync(HttpClient admin, object settings) =>
        (await admin.PutAsJsonAsync("/api/mail", settings)).EnsureSuccessStatusCode();

    private static async Task SaveMineAsync(HttpClient client, string? email, bool enabled = true, params Guid[] mutedCameras) =>
        (await client.PutAsJsonAsync("/api/notifications", new { enabled, email, mutedCameras })).EnsureSuccessStatusCode();

    private static async Task<Guid> UserIdAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<JsonElement>("/api/auth/me")).GetProperty("id").GetGuid();

    private static async Task<string?> TitleAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("title").GetString();

    private static async Task<Camera> AddCameraAsync(LittleSisterFactory factory, HttpClient admin, string name)
    {
        var response = await admin.PostAsJsonAsync("/api/cameras", new { name, mainStreamUrl = "rtsp://127.0.0.1:9/x", quotaGb = 1, recordingMode = "Off" });
        response.EnsureSuccessStatusCode();
        var id = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        using var scope = factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<LittleSisterDbContext>().Cameras.AsNoTracking().SingleAsync(c => c.Id == id);
    }

    [Fact]
    public async Task Einstellungen_NurFuerAdmin_PasswortBleibtImServer()
    {
        using var smtp = new FakeSmtpServer { Login = ("kamera", Secret) };
        using var factory = new LittleSisterFactory();
        var admin = await factory.CreateAdminClientAsync();
        var viewer = await factory.CreateUserClientAsync(admin, "anna", "Viewer");
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.GetAsync("/api/mail")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.PutAsJsonAsync("/api/mail", Server(25))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.PostAsJsonAsync("/api/mail/test", Server(25))).StatusCode);

        await SaveServerAsync(admin, Server(smtp.Port, username: "kamera", password: Secret));
        await SaveServerAsync(admin, Server(smtp.Port, username: "kamera", password: "")); // leer = behalten
        var json = await admin.GetStringAsync("/api/mail");
        Assert.DoesNotContain(Secret, json);
        Assert.True(JsonDocument.Parse(json).RootElement.GetProperty("hasPassword").GetBoolean());
        using (var scope = factory.Services.CreateScope())
        {
            var stored = await scope.ServiceProvider.GetRequiredService<LittleSisterDbContext>().SystemSettings.SingleAsync();
            Assert.DoesNotContain(Secret, stored.SmtpProtectedPassword);
        }

        // Testmail mit behaltenem Passwort, danach mit falschem: Fehlercode, und nichts davon im Protokoll
        await SaveMineAsync(admin, "malte@example.com");
        (await admin.PostAsJsonAsync("/api/mail/test", Server(smtp.Port, username: "kamera"))).EnsureSuccessStatusCode();
        Assert.Equal(["malte@example.com"], Assert.Single(smtp.Mails).Recipients);
        var wrong = await admin.PostAsJsonAsync("/api/mail/test", Server(smtp.Port, username: "kamera", password: "falsch-geheim-456"));
        Assert.Equal((HttpStatusCode.BadGateway, "mailAuthFailed"), (wrong.StatusCode, await TitleAsync(wrong)));
        var log = await admin.GetStringAsync("/api/system/log/download");
        Assert.Contains("mailAuthFailed", log);
        Assert.DoesNotContain(Secret, log);
        Assert.DoesNotContain("falsch-geheim-456", log);
    }

    [Fact]
    public async Task Automatisch_SchicktPasswortNieUnverschluesselt()
    {
        using var smtp = new FakeSmtpServer { Login = ("kamera", Secret) };
        using var factory = new LittleSisterFactory();
        var admin = await factory.CreateAdminClientAsync();
        await SaveServerAsync(admin, Server(smtp.Port));
        await SaveMineAsync(admin, "malte@example.com");

        foreach (var security in new[] { "Auto", "StartTls" })
        {
            var response = await admin.PostAsJsonAsync("/api/mail/test", Server(smtp.Port, username: "kamera", password: Secret, security: security));
            Assert.Equal("mailNotEncrypted", await TitleAsync(response));
        }
        Assert.DoesNotContain(smtp.Commands, c => c.StartsWith("AUTH"));
    }

    [Fact]
    public async Task EigeneMails_GesperrtOhneMailserverUndDurchAdmin()
    {
        using var factory = new LittleSisterFactory();
        var admin = await factory.CreateAdminClientAsync();
        var viewer = await factory.CreateUserClientAsync(admin, "anna", "Viewer");

        async Task ExpectBlocked(string reason)
        {
            Assert.Equal(reason, (await viewer.GetFromJsonAsync<JsonElement>("/api/notifications")).GetProperty("blocked").GetString());
            var save = await viewer.PutAsJsonAsync("/api/notifications", new { enabled = true, email = "anna@example.com" });
            Assert.Equal((HttpStatusCode.Conflict, reason), (save.StatusCode, await TitleAsync(save)));
            Assert.Equal(reason, await TitleAsync(await viewer.PostAsync("/api/notifications/test", null)));
        }

        await ExpectBlocked("mailOff");
        await SaveServerAsync(admin, Server(25));
        var mine = await viewer.GetFromJsonAsync<JsonElement>("/api/notifications");
        Assert.Equal(JsonValueKind.Null, mine.GetProperty("blocked").ValueKind);
        Assert.True(mine.GetProperty("enabled").GetBoolean()); // ab Werk an, es fehlt nur die Adresse

        (await admin.PutAsJsonAsync($"/api/users/{await UserIdAsync(viewer)}/mail", new { allowed = false })).EnsureSuccessStatusCode();
        await ExpectBlocked("mailNotAllowed");
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.PutAsJsonAsync($"/api/users/{await UserIdAsync(viewer)}/mail", new { allowed = true })).StatusCode);
    }

    [Theory]
    [InlineData("keine-adresse")]
    [InlineData("a@b.de, c@d.de")]
    [InlineData("Anna <anna@example.com>")]
    [InlineData("a@b.de\r\nBcc: x@y.de")]
    public async Task UngueltigeAdressen_WerdenAbgelehnt(string email)
    {
        using var factory = new LittleSisterFactory();
        var admin = await factory.CreateAdminClientAsync();
        await SaveServerAsync(admin, Server(25));
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync("/api/notifications", new { enabled = true, email })).StatusCode);
    }

    [Fact]
    public async Task Aufnahme_GehtNurAnBerechtigteDieMailsMoechten()
    {
        using var smtp = new FakeSmtpServer();
        using var factory = new LittleSisterFactory();
        var admin = await factory.CreateAdminClientAsync();
        var hof = await AddCameraAsync(factory, admin, "Hof <1>");
        var garten = await AddCameraAsync(factory, admin, "Garten");
        await SaveServerAsync(admin, Server(smtp.Port));
        await SaveMineAsync(admin, "malte@example.com");

        var users = new Dictionary<string, HttpClient>();
        foreach (var name in new[] { "gern", "nurlive", "gesperrt", "abgewaehlt", "aus", "verboten", "ohne" })
        {
            users[name] = await factory.CreateUserClientAsync(admin, name, "Viewer");
            await SaveMineAsync(users[name], name == "ohne" ? null : $"{name}@example.com", name != "aus", name == "abgewaehlt" ? [hof.Id] : []);
        }
        async Task Limit(string name, bool live) => (await admin.PutAsJsonAsync($"/api/users/{await UserIdAsync(users[name])}/cameras",
            new[] { new { cameraId = hof.Id, live, recordings = false } })).EnsureSuccessStatusCode();
        await Limit("nurlive", true);
        await Limit("gesperrt", false);
        (await admin.PutAsJsonAsync($"/api/users/{await UserIdAsync(users["verboten"])}/mail", new { allowed = false })).EnsureSuccessStatusCode();

        var notifier = factory.Services.GetRequiredService<MailNotifier>();
        notifier.RecordingStarted(hof, new DateTimeOffset(2026, 12, 24, 9, 32, 7, TimeSpan.Zero));
        var mail = Assert.Single(await smtp.WaitAsync(1));
        Assert.Equal(["gern@example.com", "malte@example.com", "nurlive@example.com"], mail.Recipients.Order());
        // BCC: keine Adresse eines Empfängers in der Mail
        Assert.DoesNotContain("example.com", mail.Message.ToString().Replace("kamera@example.com", ""));
        Assert.Equal("Bewegung erkannt – Hof <1>", mail.Message.Subject);
        Assert.Contains("Zeit: 24.12.2026, 10:32:07", mail.Message.TextBody); // Zeitzone der Installation
        Assert.Contains("Hof &lt;1&gt;", mail.Message.HtmlBody);

        // Abgewählt war nur der Hof; und wer eigene Mails bekommt, sieht nur seine Adresse
        await SaveServerAsync(admin, Server(smtp.Port, bcc: false));
        notifier.RecordingStarted(garten, DateTimeOffset.UtcNow);
        var single = (await smtp.WaitAsync(6)).Skip(1).ToList();
        Assert.Equal(5, single.Count);
        Assert.All(single, m => Assert.Equal(Assert.Single(m.Recipients), Assert.Single(m.Message.To.Mailboxes).Address));
        Assert.Contains(single, m => m.Recipients[0] == "abgewaehlt@example.com");
    }

    [Fact]
    public async Task Sprache_WaehltJederBenutzerSelbst_EineMailJeSprache()
    {
        using var smtp = new FakeSmtpServer();
        using var factory = new LittleSisterFactory();
        var admin = await factory.CreateAdminClientAsync();
        var hof = await AddCameraAsync(factory, admin, "Hof");
        await SaveServerAsync(admin, Server(smtp.Port));
        await SaveMineAsync(admin, "malte@example.com");
        async Task<string?> LanguageAsync(HttpClient client) =>
            (await client.GetFromJsonAsync<JsonElement>("/api/notifications")).GetProperty("language").GetString();
        foreach (var (name, language) in new[] { ("john", "en"), ("mary", "en"), ("anna", null) })
        {
            var client = await factory.CreateUserClientAsync(admin, name, "Viewer");
            (await client.PutAsJsonAsync("/api/notifications", new { enabled = true, email = $"{name}@example.com", language })).EnsureSuccessStatusCode();
            // Ohne eigene Wahl gilt die Sprache aus der Einrichtung
            Assert.Equal(language ?? "de", await LanguageAsync(client));
        }
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync("/api/notifications", new { enabled = true, language = "fr" })).StatusCode);

        var notifier = factory.Services.GetRequiredService<MailNotifier>();
        notifier.RecordingStarted(hof, DateTimeOffset.UtcNow);
        var mails = (await smtp.WaitAsync(2)).ToDictionary(m => m.Message.Subject!, m => m.Recipients.Order());
        Assert.Equal(["anna@example.com", "malte@example.com"], mails["Bewegung erkannt – Hof"]);
        Assert.Equal(["john@example.com", "mary@example.com"], mails["Motion detected – Hof"]);

        // Auch Testmail und Systemmeldung
        (await admin.PutAsJsonAsync("/api/notifications", new { enabled = true, email = "malte@example.com", language = "en" })).EnsureSuccessStatusCode();
        (await admin.PostAsync("/api/notifications/test", null)).EnsureSuccessStatusCode();
        Assert.Equal(MailText.Test("en").Subject, (await smtp.WaitAsync(3))[2].Message.Subject);
        await notifier.SystemAsync((language, _) => MailText.Test(language), default);
        Assert.Equal(MailText.Test("en").Subject, (await smtp.WaitAsync(4))[3].Message.Subject);
    }

    /// <summary>Meldet sofort eine Bewegung und bleibt dann ruhig.</summary>
    private sealed class OneMotion : IMotionSource
    {
        public async IAsyncEnumerable<bool> WatchAsync(Camera camera, [EnumeratorCancellation] CancellationToken ct)
        {
            yield return false;
            yield return true;
            await Task.Delay(Timeout.Infinite, ct);
        }
    }

    [Fact]
    public async Task NurBeginnendeAufnahmeLoestMailAus_NichtDaueraufnahme()
    {
        using var smtp = new FakeSmtpServer();
        using var factory = new LittleSisterFactory { ConfigureServices = s => s.AddSingleton<IMotionSource, OneMotion>() };
        var admin = await factory.CreateAdminClientAsync();
        await SaveServerAsync(admin, Server(smtp.Port));
        await SaveMineAsync(admin, "malte@example.com");
        foreach (var (name, recordingMode) in new[] { ("Dauer", "Continuous"), ("Hof", "Motion") })
            (await admin.PostAsJsonAsync("/api/cameras", new
            {
                name, recordingMode, mainStreamUrl = "rtsp://127.0.0.1:9/x", onvifAddress = "http://127.0.0.1:9/onvif", motionDetection = "Onvif", quotaGb = 1,
            })).EnsureSuccessStatusCode();

        await smtp.WaitAsync(1);
        // Beide Kameras haben die Bewegung gesehen, aber nur eine beginnt dadurch eine Aufnahme
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<LittleSisterDbContext>();
        for (var i = 0; i < 100 && await db.Events.CountAsync() < 2; i++)
            await Task.Delay(50);
        Assert.Equal(2, await db.Events.CountAsync());
        await Task.Delay(500);
        Assert.Equal("Bewegung erkannt – Hof", Assert.Single(smtp.Mails).Message.Subject);
    }

    [Fact]
    public async Task Sperrzeit_ZaehltJeKamera()
    {
        using var smtp = new FakeSmtpServer();
        using var factory = new LittleSisterFactory();
        var admin = await factory.CreateAdminClientAsync();
        var hof = await AddCameraAsync(factory, admin, "Hof");
        var garten = await AddCameraAsync(factory, admin, "Garten");
        await SaveServerAsync(admin, Server(smtp.Port, lockMinutes: 5));
        await SaveMineAsync(admin, "malte@example.com");

        var notifier = factory.Services.GetRequiredService<MailNotifier>();
        var start = DateTimeOffset.UtcNow;
        notifier.RecordingStarted(hof, start);
        notifier.RecordingStarted(hof, start.AddMinutes(4));
        notifier.RecordingStarted(garten, start.AddMinutes(4));
        notifier.RecordingStarted(hof, start.AddMinutes(5));
        await smtp.WaitAsync(3);
        await Task.Delay(300);
        Assert.Equal(["Bewegung erkannt – Garten", "Bewegung erkannt – Hof", "Bewegung erkannt – Hof"], smtp.Mails.Select(m => m.Message.Subject).Order());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AbgelehnteAdresse_HaeltDieAnderenNichtAuf(bool bcc)
    {
        using var smtp = new FakeSmtpServer { Reject = "weg@example.com" };
        using var factory = new LittleSisterFactory();
        factory.CreateClient();
        var sender = factory.Services.GetRequiredService<MailSender>();
        var server = new MailServer("127.0.0.1", smtp.Port, SmtpSecurity.None, null, null, "kamera@example.com");

        var pending = new List<string> { "weg@example.com", "da@example.com" };
        Assert.Equal(1, await sender.SendAsync(server, MailText.Test("de"), null, "", pending, bcc, default));
        Assert.Empty(pending);
        Assert.Equal(["da@example.com"], Assert.Single(smtp.Mails).Recipients);

        var error = await Assert.ThrowsAsync<MailException>(() => sender.SendAsync(server, MailText.Test("de"), null, "", ["weg@example.com"], bcc, default));
        Assert.Equal("mailRecipientRejected", error.Code);
    }

    [Fact]
    public async Task KiErkennung_SchicktGepruefteBildMitText()
    {
        using var smtp = new FakeSmtpServer();
        using var factory = new LittleSisterFactory();
        factory.Settings["LittleSister:Recording:FfmpegPath"] = "ffmpeg";
        var admin = await factory.CreateAdminClientAsync();
        var hof = await AddCameraAsync(factory, admin, "Einfahrt");
        await SaveServerAsync(admin, Server(smtp.Port, drawBoxes: true));
        await SaveMineAsync(admin, "malte@example.com");

        var now = DateTimeOffset.UtcNow;
        factory.Services.GetRequiredService<AiMatches>().Set(hof.Id, new AiMatch(new RgbFrame(64, 64, new byte[64 * 64 * 3]),
            [new("person", 0.87f, 0.1f, 0.1f, 0.3f, 0.5f, true), new("car", 0.6f, 0.5f, 0.5f, 0.2f, 0.2f, true), new("dog", 0.9f, 0, 0, 0.1f, 0.1f, false)], now));
        factory.Services.GetRequiredService<MailNotifier>().RecordingStarted(hof, now);

        var message = Assert.Single(await smtp.WaitAsync(1)).Message;
        Assert.Equal("Person erkannt – Einfahrt", message.Subject);
        Assert.Contains("Erkannt: Person (87 %), Auto (60 %)", message.TextBody);
        var photo = Assert.Single(message.BodyParts.OfType<MimeKit.MimePart>(), p => p.ContentType.IsMimeType("image", "jpeg"));
        using var jpeg = new MemoryStream();
        await photo.Content!.DecodeToAsync(jpeg);
        Assert.True(jpeg.ToArray() is [0xFF, 0xD8, ..]);
        Assert.Contains($"cid:{photo.ContentId}", message.HtmlBody);
    }

    [Fact]
    public async Task Verzoegerung_FotoUndMailErstNachDerEingestelltenZeit()
    {
        using var smtp = new FakeSmtpServer();
        using var factory = new LittleSisterFactory();
        factory.Settings["LittleSister:Recording:FfmpegPath"] = "ffmpeg";
        var admin = await factory.CreateAdminClientAsync();
        var hof = await AddCameraAsync(factory, admin, "Einfahrt");
        foreach (var invalid in new[] { -1, 61 })
        {
            // Die Antwort nennt den erlaubten Bereich
            var response = await admin.PutAsJsonAsync("/api/mail", Server(smtp.Port, photoDelaySeconds: invalid));
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Contains("outOfRange:0:60", await response.Content.ReadAsStringAsync());
        }
        await SaveServerAsync(admin, Server(smtp.Port, photoDelaySeconds: 3));
        await SaveMineAsync(admin, "malte@example.com");

        // Auslöser: kleines Bild; beim Foto prüft die KI schon ein anderes, größeres
        var matches = factory.Services.GetRequiredService<AiMatches>();
        var now = DateTimeOffset.UtcNow;
        matches.Set(hof.Id, new AiMatch(new RgbFrame(64, 64, new byte[64 * 64 * 3]), [new("person", 0.87f, 0, 0, 1, 1, true)], now));
        factory.Services.GetRequiredService<MailNotifier>().RecordingStarted(hof, now);
        await Task.Delay(2000);
        Assert.Empty(smtp.Mails);
        matches.SetLatest(hof.Id, new AiMatch(new RgbFrame(128, 72, new byte[128 * 72 * 3]), [], DateTimeOffset.UtcNow));

        var message = Assert.Single(await smtp.WaitAsync(1)).Message;
        Assert.True(DateTimeOffset.UtcNow - now >= TimeSpan.FromSeconds(3));
        Assert.Equal("Person erkannt – Einfahrt", message.Subject); // Text nennt weiter den Auslöser
        using var jpeg = new MemoryStream();
        await Assert.Single(message.BodyParts.OfType<MimeKit.MimePart>(), p => p.ContentType.IsMimeType("image", "jpeg")).Content!.DecodeToAsync(jpeg);
        // Bildgröße im JPEG-Kopf (SOF0): Höhe 72, Breite 128
        Assert.True(jpeg.ToArray().AsSpan().IndexOf(new byte[] { 0xFF, 0xC0, 0, 17, 8, 0, 72, 0, 128 }) > 0);
    }

    [Fact]
    public async Task Ruhezeit_GiltJeBenutzerInOrtszeit()
    {
        using var smtp = new FakeSmtpServer();
        using var factory = new LittleSisterFactory();
        var admin = await factory.CreateAdminClientAsync();
        var hof = await AddCameraAsync(factory, admin, "Hof");
        await SaveServerAsync(admin, Server(smtp.Port));
        await SaveMineAsync(admin, "malte@example.com");
        var anna = await factory.CreateUserClientAsync(admin, "anna", "Viewer");
        Task<HttpResponseMessage> Quiet(params object[] quietTimes) =>
            anna.PutAsJsonAsync("/api/notifications", new { enabled = true, email = "anna@example.com", quietTimes });
        Assert.Equal(HttpStatusCode.BadRequest, (await Quiet(new { days = Array.Empty<int>(), from = "22:00", to = "06:00" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Quiet([null!])).StatusCode);
        (await Quiet(new { days = new[] { 3 }, from = "22:00", to = "06:00" })).EnsureSuccessStatusCode();
        var stored = (await anna.GetFromJsonAsync<JsonElement>("/api/notifications")).GetProperty("quietTimes")[0];
        Assert.Equal(("22:00", 3), (stored.GetProperty("from").GetString(), stored.GetProperty("days")[0].GetInt32()));

        // Donnerstag, 24.12.2026: 21:30 UTC ist 22:30 Uhr in Berlin, also Ruhe für Anna; 20:30 UTC noch nicht
        var notifier = factory.Services.GetRequiredService<MailNotifier>();
        notifier.RecordingStarted(hof, new DateTimeOffset(2026, 12, 24, 20, 30, 0, TimeSpan.Zero));
        Assert.Equal(2, Assert.Single(await smtp.WaitAsync(1)).Recipients.Length);
        notifier.RecordingStarted(hof, new DateTimeOffset(2026, 12, 24, 21, 30, 0, TimeSpan.Zero));
        Assert.Equal(["malte@example.com"], (await smtp.WaitAsync(2))[1].Recipients);
    }
}

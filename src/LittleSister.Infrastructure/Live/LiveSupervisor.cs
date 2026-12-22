using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Threading.Channels;
using LittleSister.Core.Cameras;
using LittleSister.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace LittleSister.Infrastructure.Live;

/// <summary>
/// Startet go2rtc als Kindprozess, hält dessen Streams mit den Kameras in Sync
/// und startet es nach einem Absturz neu. Die go2rtc-API lauscht nur auf 127.0.0.1;
/// der Browser erreicht die Streams ausschließlich über die angemeldete Little-Sister-API.
/// </summary>
public sealed class LiveSupervisor(
    IServiceScopeFactory scopes,
    CameraChanges changes,
    ILiveSourceFactory sources,
    Go2rtcClient go2rtc,
    Go2rtcCredentials credentials,
    LiveStatus status,
    IOptions<LittleSisterOptions> options,
    ILogger<LiveSupervisor> logger) : BackgroundService
{
    private static readonly TimeSpan[] Backoff = [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(60)];
    private readonly ChannelReader<bool> reload = changes.Subscribe();

    /// <summary>
    /// Quellen, die im laufenden go2rtc gesetzt sind. Nicht aus der go2rtc-API ablesbar: Sobald eine Kamera verbunden ist,
    /// meldet go2rtc dort die Adresse der Verbindung ohne "#backchannel=0", und jede Kamera sähe geändert aus.
    /// </summary>
    private readonly Dictionary<string, string> applied = [];

    private LiveOptions Live => options.Value.Live;

    private string PidFile => Path.Combine(options.Value.GetFullDataPath(), "go2rtc.pid");

    private string ConfigFile => Path.Combine(options.Value.GetFullDataPath(), "go2rtc.json");

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        KillOrphan();
        var attempt = 0;
        while (!stoppingToken.IsCancellationRequested)
        {
            var started = DateTime.UtcNow;
            try
            {
                await RunOnceAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Win32Exception ex)
            {
                // Programm fehlt: Live-Ansicht aus, Aufnahme läuft unabhängig davon weiter
                status.RelayAvailable = false;
                status.Set(new LiveState(false, "go2rtcMissing"));
                logger.LogWarning("go2rtc nicht gefunden ({Path}), Live-Ansicht ist abgeschaltet: {Message}", Live.Go2rtcPath, ex.Message);
            }
            catch (Exception ex)
            {
                status.Set(new LiveState(false, "go2rtcFailed"));
                logger.LogError(ex, "go2rtc ist ausgefallen");
            }

            if (DateTime.UtcNow - started > TimeSpan.FromMinutes(5))
                attempt = 0;
            try
            {
                await Task.Delay(Backoff[Math.Min(attempt++, Backoff.Length - 1)], stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private async Task RunOnceAsync(CancellationToken ct)
    {
        // Belegt ein fremdes go2rtc (z. B. Frigate) den API-Port, würde der Abgleich sonst dessen Streams ändern
        if (!IsPortFree(Live.ApiPort))
        {
            status.RelayAvailable = false;
            throw new InvalidOperationException($"Port {Live.ApiPort} (go2rtc-API) ist belegt");
        }
        // Ohne RTSP-Port läuft go2rtc trotzdem weiter, nur der Umweg für Aufnahme und Erkennung fehlt
        var relay = IsPortFree(Live.RtspPort);
        if (!relay)
            logger.LogError("Port {RtspPort} (interner RTSP-Port von go2rtc) ist belegt: Aufnahme und Erkennung verbinden sich direkt mit den Kameras. " +
                "Anderer Port: LittleSister__Live__RtspPort", Live.RtspPort);

        var psi = new ProcessStartInfo(Live.Go2rtcPath)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        // Konfiguration als Datei statt als Argument: sie enthält das API-Passwort, und Argumente sieht jeder per "ps".
        // go2rtc liest JSON als YAML; Kamera-Zugangsdaten stehen nicht darin, die Streams kommen über die API.
        WriteConfig(ConfigFile, BuildConfig(Live, options.Value.Recording.FfmpegPath, credentials));
        psi.ArgumentList.Add("-config");
        psi.ArgumentList.Add(ConfigFile);

        applied.Clear(); // ein neues go2rtc kennt noch keine Streams
        using var process = Process.Start(psi)!;
        await File.WriteAllTextAsync(PidFile, process.Id.ToString(), CancellationToken.None);
        var logs = Task.WhenAll(ForwardLogAsync(process.StandardOutput), ForwardLogAsync(process.StandardError));
        try
        {
            try
            {
                await WaitUntilAliveAsync(process, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                status.RelayAvailable = false;
                throw;
            }
            status.RelayAvailable = relay;
            status.Set(new LiveState(true));
            logger.LogInformation("go2rtc gestartet (API 127.0.0.1:{ApiPort}, RTSP 127.0.0.1:{RtspPort}, WebRTC {WebRtcPort})", Live.ApiPort, Live.RtspPort, Live.WebRtcPort);

            var exited = process.WaitForExitAsync(CancellationToken.None);
            while (!exited.IsCompleted)
            {
                try
                {
                    await SyncAsync(ct);
                }
                // Zeitlimit (OperationCanceledException) heißt: go2rtc hängt, dann neu starten. Alles andere, z. B. eine
                // gesperrte Datenbank, darf go2rtc nicht beenden: daran hängt auch die Aufnahme
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogWarning(ex, "Abgleich der Live-Streams fehlgeschlagen");
                }
                await Task.WhenAny(exited, CameraChanges.WaitAsync(reload, TimeSpan.FromSeconds(30), ct));
                ct.ThrowIfCancellationRequested();
            }

            status.Set(new LiveState(false, "go2rtcFailed"));
            logger.LogWarning("go2rtc wurde beendet (Code {Code}), Neustart folgt", process.ExitCode);
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync(CancellationToken.None);
            }
            await logs;
            File.Delete(PidFile);
            File.Delete(ConfigFile);
        }
    }

    /// <summary>Gleicht die go2rtc-Streams mit den Kameras ab: anlegen, ändern, entfernen.</summary>
    private async Task SyncAsync(CancellationToken ct)
    {
        Dictionary<string, string> wanted = [];
        await using (var scope = scopes.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<LittleSisterDbContext>();
            foreach (var camera in await db.Cameras.AsNoTracking().ToListAsync(ct))
            {
                wanted[LiveStreams.Name(camera.Id)] = sources.CreateSource(camera, camera.SubStreamUrl ?? camera.MainStreamUrl);
                if (camera.SubStreamUrl is not null)
                    wanted[LiveStreams.HdName(camera.Id)] = sources.CreateSource(camera, camera.MainStreamUrl);
            }
        }

        var current = await go2rtc.GetStreamsAsync(ct);
        foreach (var (name, source) in wanted.Where(w => !current.ContainsKey(w.Key) || applied.GetValueOrDefault(w.Key) != w.Value))
        {
            // Nur bei echter Änderung löschen und neu anlegen, damit neue Zuschauer die neue Adresse bekommen.
            // Laufende Zuschauer behalten in go2rtc ihre alte Kameraverbindung, bis sie sich trennen:
            // Unnötiges Neuanlegen kostet deshalb jedes Mal eine zusätzliche Verbindung zur Kamera.
            try
            {
                if (current.ContainsKey(name))
                    await go2rtc.DeleteStreamAsync(name, ct);
                await go2rtc.SetStreamAsync(name, source, ct);
                applied[name] = source;
            }
            catch (HttpRequestException ex)
            {
                // Eine abgelehnte Kamera darf die übrigen nicht aufhalten; nächster Versuch beim nächsten Abgleich
                logger.LogWarning("go2rtc hat Stream {Stream} nicht angenommen: {Message}", name, ex.Message);
            }
        }
        foreach (var name in current.Keys.Where(n => !wanted.ContainsKey(n)))
        {
            await go2rtc.DeleteStreamAsync(name, ct);
            applied.Remove(name);
        }
    }

    private static bool IsPortFree(int port)
    {
        try
        {
            using var listener = new TcpListener(IPAddress.Loopback, port);
            listener.Start();
            return true;
        }
        catch (SocketException)
        {
            return false;
        }
    }

    private async Task WaitUntilAliveAsync(Process process, CancellationToken ct)
    {
        for (var i = 0; i < 100; i++)
        {
            if (process.HasExited)
                throw new InvalidOperationException($"go2rtc beim Start beendet (Code {process.ExitCode}), Port {Live.ApiPort}, {Live.RtspPort} oder {Live.WebRtcPort} belegt?");
            if (await go2rtc.IsAliveAsync(ct))
                return;
            await Task.Delay(100, ct);
        }
        throw new TimeoutException("go2rtc antwortet nicht");
    }

    private async Task ForwardLogAsync(StreamReader reader)
    {
        while (await reader.ReadLineAsync(CancellationToken.None) is { } line)
        {
            // Zugangsdaten aus Adressen entfernen, bevor sie im Protokoll landen
            line = StreamUrl.Redact(line);
            if (line.Contains(" ERR ") || line.Contains(" WRN "))
                logger.LogWarning("go2rtc: {Line}", line);
            else
                logger.LogDebug("go2rtc: {Line}", line);
        }
    }

    /// <summary>Beendet ein go2rtc, das ein abgebrochener früherer Lauf hinterlassen hat (z. B. Debugger gestoppt).</summary>
    private void KillOrphan()
    {
        try
        {
            if (!File.Exists(PidFile) || !int.TryParse(File.ReadAllText(PidFile), out var pid))
                return;
            using var orphan = Process.GetProcessById(pid);
            if (orphan.ProcessName.Contains("go2rtc", StringComparison.OrdinalIgnoreCase))
            {
                orphan.Kill();
                orphan.WaitForExit(TimeSpan.FromSeconds(5));
                logger.LogInformation("Verwaistes go2rtc (PID {Pid}) beendet", pid);
            }
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or IOException or Win32Exception) { }
    }

    /// <summary>Schreibt die Konfiguration so, dass nur der Dienstbenutzer sie lesen kann.</summary>
    private static void WriteConfig(string path, string json)
    {
        File.Delete(path);
        var file = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows())
            file.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        using var writer = new StreamWriter(path, file);
        writer.Write(json);
    }

    /// <summary>
    /// go2rtc-Konfiguration nach dem Sicherheitsabschnitt der go2rtc-Doku: nur benötigte Module und API-Pfade,
    /// Anmeldung auch für Anfragen von 127.0.0.1, exec nur für ffmpeg (Standbilder).
    /// </summary>
    public static string BuildConfig(LiveOptions live, string ffmpegPath, Go2rtcCredentials credentials) => JsonSerializer.Serialize(new Dictionary<string, object>
    {
        ["app"] = new { modules = Modules },
        ["api"] = new
        {
            listen = $"127.0.0.1:{live.ApiPort}",
            username = credentials.Username,
            password = credentials.Password,
            local_auth = true,
            allow_paths = ApiPaths,
        },
        ["exec"] = new { allow_paths = new[] { ffmpegPath } },
        // RTSP-Restream nur intern: Aufnahme und Erkennung teilen sich so eine Verbindung zur Kamera.
        // go2rtc 1.9.14 verlangt das Passwort nur von fremden Rechnern, nicht von 127.0.0.1; lokal schützt nur der
        // nicht erratbare Streamname (Kamera-GUID). Das ist nicht schwächer als bisher: Die direkten Kamera-Adressen
        // samt Passwort stehen ohnehin in den ffmpeg-Argumenten. Kein HomeKit-Port nach außen
        ["rtsp"] = new { listen = $"127.0.0.1:{live.RtspPort}", username = credentials.Username, password = credentials.Password },
        ["srtp"] = new { listen = "" },
        // Keine fremden STUN-Server: im LAN reichen die lokalen Adressen, zusätzliche per Konfiguration
        ["webrtc"] = new { listen = $":{live.WebRtcPort}", candidates = live.WebRtcCandidates, ice_servers = Array.Empty<object>() },
        ["ffmpeg"] = new { bin = ffmpegPath },
        ["log"] = new { format = "text", level = "info" },
    });

    /// <summary>Module, die Little Sister braucht: API + WebSocket, RTSP-Quelle, WebRTC, MSE (mp4), Standbild (mjpeg über ffmpeg).</summary>
    internal static readonly string[] Modules = ["api", "ws", "rtsp", "webrtc", "mp4", "mjpeg", "ffmpeg", "exec"];

    /// <summary>API-Pfade, die <see cref="Go2rtcClient"/> und der Player nutzen.</summary>
    internal static readonly string[] ApiPaths = ["/api", "/api/streams", "/api/ws", "/api/frame.jpeg"];
}

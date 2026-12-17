using System.Diagnostics;
using LittleSister.Core.Settings;
using LittleSister.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace LittleSister.Infrastructure.Ai;

/// <summary>Zustand der KI für die Seite „KI-Erkennung“ (Pflichtenheft F03).</summary>
/// <param name="State">Off, Loading, Ready oder Unavailable.</param>
/// <param name="Reason">Bei Unavailable: Fehlercode, z. B. "aiNoModel".</param>
/// <param name="Device">Tatsächlich genutztes Gerät: "GPU" (Intel-Grafik) oder "CPU".</param>
/// <param name="FallbackReason">Gesetzt, wenn die Grafik gewünscht war, aber nicht ging.</param>
/// <param name="AverageMs">Gleitender Mittelwert der Rechenzeit je Bild.</param>
public sealed record AiStatus(
    string State, string? Reason, string? ModelId, string? ModelName, string? Device, string? DeviceName,
    string? FallbackReason, double? AverageMs);

/// <summary>
/// Eingebauter Detektor: lädt das gewählte Modell mit OpenVINO, zuerst auf der Intel-Grafik, sonst auf der CPU,
/// und lädt neu, sobald sich die KI-Einstellungen ändern. Ohne Einstellung „KI ein“ passiert gar nichts.
/// </summary>
public sealed class OpenVinoObjectDetector(
    IServiceScopeFactory scopes, CameraChanges changes, OpenVinoRuntime runtime, AiModelStore store, AiModelDownloads downloads,
    ILogger<OpenVinoObjectDetector> logger) : BackgroundService, IObjectDetector
{
    private readonly System.Threading.Channels.ChannelReader<bool> reload = changes.Subscribe();
    private readonly SemaphoreSlim inference = new(1, 1);
    private Loaded? loaded;
    private string? fingerprint;
    private volatile AiStatus status = new("Off", "aiDisabled", null, null, null, null, null, null);

    /// <summary>Geladenes Modell mit Eingabepuffer.</summary>
    private sealed class Loaded(OpenVinoModel model, AiModelInfo info, ModelAdapter adapter) : IDisposable
    {
        public OpenVinoModel Model { get; } = model;
        public AiModelInfo Info { get; } = info;
        public ModelAdapter Adapter { get; } = adapter;
        public float[] Input { get; } = new float[3 * info.InputSize * info.InputSize];
        public void Dispose() => Model.Dispose();
    }

    public AiStatus Status => status;

    public bool IsReady => status.State == "Ready";

    public string? UnavailableReason => IsReady ? null : status.Reason ?? (status.State == "Loading" ? "aiLoading" : "aiUnavailable");

    public string ScaleFilter => loaded is { } l ? l.Adapter.ScaleFilter(l.Info.InputSize) : "scale=640:640";

    public async Task<IReadOnlyList<Detection>> DetectAsync(RgbFrame frame, float minConfidence, CancellationToken ct)
    {
        await inference.WaitAsync(ct);
        try
        {
            var current = loaded ?? throw new InvalidOperationException("Kein Modell geladen");
            var watch = Stopwatch.StartNew();
            current.Adapter.Prepare(frame, current.Info.InputSize, current.Input);
            var outputs = current.Model.Infer(current.Input);
            var result = current.Adapter.Parse(outputs, frame, current.Info.InputSize, current.Info.Labels, minConfidence);
            var ms = watch.Elapsed.TotalMilliseconds;
            var s = status;
            status = s with { AverageMs = s.AverageMs is { } avg ? avg * 0.9 + ms * 0.1 : ms };
            return result;
        }
        finally { inference.Release(); }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        downloads.Installed += OnInstalled;
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try { await SyncAsync(stoppingToken); }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogError(ex, "KI-Einstellungen konnten nicht übernommen werden");
                }
                await CameraChanges.WaitAsync(reload, TimeSpan.FromSeconds(60), stoppingToken);
            }
        }
        catch (OperationCanceledException) { }
        finally { downloads.Installed -= OnInstalled; }
    }

    /// <summary>Erstes Modell nach dem Download gleich auswählen, damit die Einrichtung mit einem Klick fertig ist.</summary>
    private void OnInstalled(AiModelInfo info) => _ = Task.Run(async () =>
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<LittleSisterDbContext>();
            var settings = await db.SystemSettings.FindAsync(SystemSettings.SingletonId);
            if (settings is not null && store.Get(settings.AiModelId) is null)
            {
                settings.AiModelId = info.Id;
                await db.SaveChangesAsync();
            }
            changes.Notify();
        }
        catch (Exception ex) { logger.LogWarning(ex, "Modell {Model} konnte nicht ausgewählt werden", info.Id); }
    });

    /// <summary>Gleicht das geladene Modell mit den Einstellungen ab.</summary>
    internal async Task SyncAsync(CancellationToken ct)
    {
        SystemSettings settings;
        await using (var scope = scopes.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<LittleSisterDbContext>();
            settings = await db.SystemSettings.AsNoTracking().FirstOrDefaultAsync(s => s.Id == SystemSettings.SingletonId, ct) ?? new SystemSettings();
        }
        var info = settings.AiEnabled ? store.Get(settings.AiModelId) : null;
        var wanted = string.Join('|', settings.AiEnabled, settings.AiModelId, settings.AiDevice, info?.Sha256);
        if (wanted == fingerprint)
            return;
        fingerprint = wanted;

        await UnloadAsync();
        if (!settings.AiEnabled)
        {
            status = new AiStatus("Off", "aiDisabled", null, null, null, null, null, null);
            return;
        }
        if (info is null)
        {
            status = new AiStatus("Unavailable", "aiNoModel", settings.AiModelId, null, null, null, null, null);
            return;
        }
        status = new AiStatus("Loading", null, info.Id, info.Name, null, null, null, null);
        // Übersetzen dauert auf der Grafik einige Sekunden: nicht im Takt des Aufrufers
        try
        {
            status = await Task.Run(() => Load(info, settings.AiDevice), ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "KI-Modell {Model} konnte nicht geladen werden", info.Name);
            status = new AiStatus("Unavailable", "aiLoadFailed", info.Id, info.Name, null, null, null, null);
        }
        // Fehlgeschlagen: beim nächsten Abgleich (spätestens nach einer Minute) erneut versuchen
        if (status.State != "Ready")
            fingerprint = null;
    }

    private AiStatus Load(AiModelInfo info, string device)
    {
        if (!runtime.TryGetCore(out var core))
            return new AiStatus("Unavailable", "aiRuntimeMissing", info.Id, info.Name, null, null, null, null);

        var devices = core!.Devices();
        var tryGpu = device.Equals("GPU", StringComparison.OrdinalIgnoreCase)
                     || device.Equals("Auto", StringComparison.OrdinalIgnoreCase) && devices.Contains("GPU");
        string? fallback = tryGpu || !device.Equals("GPU", StringComparison.OrdinalIgnoreCase) ? null : "gpuNotFound";
        var shape = new long[] { 1, 3, info.InputSize, info.InputSize };
        var adapter = ModelAdapter.For(info.Family);

        if (tryGpu)
        {
            if (!devices.Contains("GPU"))
                fallback = "gpuNotFound";
            else
            {
                try
                {
                    var model = core.Compile(store.ModelPath(info.Id), "GPU", shape);
                    loaded = new Loaded(model, info, adapter);
                    logger.LogInformation("KI-Modell {Model} läuft auf der Grafik ({Device})", info.Name, SafeName(core, "GPU"));
                    return new AiStatus("Ready", null, info.Id, info.Name, "GPU", SafeName(core, "GPU"), null, null);
                }
                catch (OpenVinoException ex)
                {
                    logger.LogWarning("KI auf der Grafik nicht möglich, nutze CPU: {Error}", ex.Message);
                    fallback = "gpuFailed";
                }
            }
        }

        try
        {
            var model = core.Compile(store.ModelPath(info.Id), "CPU", shape);
            loaded = new Loaded(model, info, adapter);
            logger.LogInformation("KI-Modell {Model} läuft auf der CPU ({Device})", info.Name, SafeName(core, "CPU"));
            return new AiStatus("Ready", null, info.Id, info.Name, "CPU", SafeName(core, "CPU"), fallback, null);
        }
        catch (Exception ex) when (ex is OpenVinoException or FileNotFoundException)
        {
            logger.LogWarning("KI-Modell {Model} lässt sich nicht laden: {Error}", info.Name, ex.Message);
            return new AiStatus("Unavailable", "aiLoadFailed", info.Id, info.Name, null, null, fallback, null);
        }
    }

    private static string SafeName(OpenVinoCore core, string device)
    {
        try { return core.DeviceName(device); }
        catch (OpenVinoException) { return device; }
    }

    private async Task UnloadAsync()
    {
        await inference.WaitAsync();
        try
        {
            loaded?.Dispose();
            loaded = null;
        }
        finally { inference.Release(); }
    }

    public override void Dispose()
    {
        loaded?.Dispose();
        inference.Dispose();
        base.Dispose();
    }
}

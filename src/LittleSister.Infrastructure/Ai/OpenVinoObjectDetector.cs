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
/// <param name="Device">Tatsächlich genutztes Gerät: "GPU" (Intel-Grafik), "CPU" oder "External" (KI-Server, Name = Adresse).</param>
/// <param name="FallbackReason">Gesetzt, wenn die Grafik gewünscht war, aber nicht ging.</param>
/// <param name="AverageMs">Gleitender Mittelwert der Rechenzeit je Bild.</param>
public sealed record AiStatus(
    string State, string? Reason, string? ModelId, string? ModelName, string? Device, string? DeviceName,
    string? FallbackReason, double? AverageMs);

/// <summary>
/// Detektor: lädt das gewählte Modell mit OpenVINO, zuerst auf der Intel-Grafik, sonst auf der CPU, oder nutzt
/// einen externen KI-Server (KServe V2). Lädt neu, sobald sich die KI-Einstellungen ändern. Ohne „KI ein“ passiert gar nichts.
/// </summary>
public sealed class OpenVinoObjectDetector(
    IServiceScopeFactory scopes, CameraChanges changes, OpenVinoRuntime runtime, AiModelStore store, AiModelDownloads downloads,
    IHttpClientFactory httpClients, ILogger<OpenVinoObjectDetector> logger) : BackgroundService, IObjectDetector
{
    /// <summary>Name des HttpClients für den KI-Server (IPv4 zuerst, kurze Zeitgrenze).</summary>
    public const string ExternalClient = "ai-external";

    /// <summary>Kennung des Modells, wenn ein externer Server rechnet.</summary>
    public const string ExternalModelId = "external";

    private readonly System.Threading.Channels.ChannelReader<bool> reload = changes.Subscribe();
    private readonly SemaphoreSlim inference = new(1, 1);
    private Loaded? loaded;
    private string? fingerprint;
    private volatile bool externalActive;
    private volatile int failures;
    private volatile AiStatus status = new("Off", "aiDisabled", null, null, null, null, null, null);

    /// <summary>Geladenes Modell mit Eingabepuffer; <paramref name="infer"/> rechnet lokal oder auf dem Server.</summary>
    private sealed class Loaded(
        Func<float[], CancellationToken, Task<IReadOnlyList<TensorData>>> infer, AiModelInfo info, ModelAdapter adapter, IDisposable? owner)
        : IDisposable
    {
        public AiModelInfo Info { get; } = info;
        public ModelAdapter Adapter { get; } = adapter;
        public float[] Input { get; } = new float[3 * info.InputSize * info.InputSize];
        public Task<IReadOnlyList<TensorData>> InferAsync(CancellationToken ct) => infer(Input, ct);
        public void Dispose() => owner?.Dispose();
    }

    private static Loaded Local(OpenVinoModel model, AiModelInfo info, ModelAdapter adapter) =>
        new((input, _) => Task.FromResult(model.Infer(input)), info, adapter, model);

    public AiStatus Status => status;

    public bool IsReady => status.State == "Ready";

    /// <summary>Modell ist geladen, aber die letzten Bilder ließen sich alle nicht auswerten.</summary>
    public bool Failing => failures >= 10;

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
            IReadOnlyList<TensorData> outputs;
            try { outputs = await current.InferAsync(ct); }
            catch (KServeException ex) when (ex.Code is "aiExternalUnreachable" or "aiExternalModelMissing")
            {
                // Server weg: bis zum nächsten Abgleich gilt jede Bewegung, statt jedes Bild auf eine Zeitüberschreitung zu warten
                logger.LogWarning("KI-Server nicht erreichbar, versuche es in Kürze erneut: {Error}", ex.Message);
                status = status with { State = "Unavailable", Reason = ex.Code };
                fingerprint = null;
                throw;
            }
            var result = current.Adapter.Parse(outputs, frame, current.Info.InputSize, current.Info.Labels, minConfidence);
            var ms = watch.Elapsed.TotalMilliseconds;
            var s = status;
            status = s with { AverageMs = s.AverageMs is { } avg ? avg * 0.9 + ms * 0.1 : ms };
            failures = 0;
            return result;
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            failures = Math.Min(failures + 1, 1000);
            throw;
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
                // Externer Server: öfter abgleichen, damit er nach einem Ausfall schnell wieder genutzt wird
                var wait = externalActive ? TimeSpan.FromSeconds(15) : TimeSpan.FromSeconds(60);
                await CameraChanges.WaitAsync(reload, wait, stoppingToken);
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
        var external = settings.AiEngine == AiEngines.External;
        externalActive = external && settings.AiEnabled;
        var info = settings.AiEnabled && !external ? store.Get(settings.AiModelId) : null;
        var wanted = external
            ? string.Join('|', settings.AiEnabled, settings.AiEngine, settings.AiExternalUrl, settings.AiExternalModel)
            : string.Join('|', settings.AiEnabled, settings.AiModelId, settings.AiDevice, info?.Sha256);
        if (wanted == fingerprint)
            return;
        fingerprint = wanted;

        await UnloadAsync();
        if (!settings.AiEnabled)
        {
            status = new AiStatus("Off", "aiDisabled", null, null, null, null, null, null);
            return;
        }
        if (external)
        {
            status = await ConnectAsync(settings.AiExternalUrl, settings.AiExternalModel, ct);
            if (status.State != "Ready")
                fingerprint = null;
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
                    loaded = Local(model, info, adapter);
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
            loaded = Local(model, info, adapter);
            logger.LogInformation("KI-Modell {Model} läuft auf der CPU ({Device})", info.Name, SafeName(core, "CPU"));
            return new AiStatus("Ready", null, info.Id, info.Name, "CPU", SafeName(core, "CPU"), fallback, null);
        }
        catch (Exception ex) when (ex is OpenVinoException or FileNotFoundException)
        {
            logger.LogWarning("KI-Modell {Model} lässt sich nicht laden: {Error}", info.Name, ex.Message);
            return new AiStatus("Unavailable", "aiLoadFailed", info.Id, info.Name, null, null, fallback, null);
        }
    }

    /// <summary>Fragt beim KI-Server Ein- und Ausgänge ab und erkennt daran die Modellfamilie wie beim Hochladen.</summary>
    private async Task<AiStatus> ConnectAsync(string? url, string? modelName, CancellationToken ct)
    {
        var display = $"{modelName} (extern)";
        var baseUrl = KServeClient.ParseBaseUrl(url);
        if (baseUrl is null || string.IsNullOrWhiteSpace(modelName))
            return new AiStatus("Unavailable", "aiExternalMissing", ExternalModelId, display, "External", url, null, null);
        var client = new KServeClient(httpClients.CreateClient(ExternalClient), baseUrl, modelName.Trim());
        status = new AiStatus("Loading", null, ExternalModelId, display, "External", baseUrl.Authority, null, null);
        try
        {
            var signature = await client.SignatureAsync(ct);
            var family = ModelAdapter.Detect(signature)
                         ?? throw new KServeException("aiExternalUnsupported", "Weder D-FINE- noch YOLOX-Format");
            var classes = ModelAdapter.ClassCount(family, signature);
            var labels = classes == CocoClasses.All.Count ? CocoClasses.All : [.. Enumerable.Range(0, Math.Max(classes, 0)).Select(i => $"class{i}")];
            var input = signature.Inputs[0];
            // Feste Größe vom Server übernehmen; flexibel (-1) = 640 wie bei hochgeladenen Modellen
            var size = input.Shape[2] > 0 ? (int)input.Shape[2] : 640;
            var shape = new long[] { 1, 3, size, size };
            var outputs = signature.Outputs.Select(o => o.Name).ToList();
            var info = new AiModelInfo(ExternalModelId, display, family, labels, size, baseUrl.ToString(), "", 0, DateTimeOffset.UtcNow);
            loaded = new Loaded((data, token) => client.InferAsync(input.Name, shape, data, outputs, token), info, ModelAdapter.For(family), null);
            logger.LogInformation("KI rechnet auf dem Server {Server} mit Modell {Model} ({Family}, {Size} px)",
                baseUrl.Authority, client.Model, family, size);
            return new AiStatus("Ready", null, ExternalModelId, display, "External", baseUrl.Authority, null, null);
        }
        catch (KServeException ex)
        {
            logger.LogWarning("KI-Server {Server}: {Error}", baseUrl.Authority, ex.Message);
            return new AiStatus("Unavailable", ex.Code, ExternalModelId, display, "External", baseUrl.Authority, null, null);
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidOperationException or NullReferenceException or FormatException)
        {
            logger.LogWarning("KI-Server {Server} liefert unerwartete Daten: {Error}", baseUrl.Authority, ex.Message);
            return new AiStatus("Unavailable", "aiExternalInvalid", ExternalModelId, display, "External", baseUrl.Authority, null, null);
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
            failures = 0;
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

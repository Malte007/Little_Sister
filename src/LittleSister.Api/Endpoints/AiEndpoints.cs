using LittleSister.Api.Security;
using LittleSister.Core.Settings;
using LittleSister.Infrastructure;
using LittleSister.Infrastructure.Ai;
using LittleSister.Infrastructure.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace LittleSister.Api.Endpoints;

/// <summary>KI-Erkennung einrichten: Schalter, Modell, Hardware (nur Admin).</summary>
internal static class AiEndpoints
{
    /// <summary>Größte erlaubte Modelldatei beim Hochladen.</summary>
    internal const long MaxUploadBytes = 1L << 30;

    internal static readonly string[] Devices = ["Auto", "GPU", "CPU"];

    public static void MapAiEndpoints(this RouteGroupBuilder api)
    {
        var group = api.MapGroup("/ai").WithTags("AI").RequireAuthorization(Policies.Admin);
        group.MapGet("", Overview);
        group.MapPut("/settings", UpdateSettings);
        group.MapGet("/models", Models);
        group.MapPost("/models/{id}/download", Download);
        group.MapPost("/models/upload", Upload).DisableAntiforgery()
            .WithMetadata(new RequestSizeLimitAttribute(MaxUploadBytes), new RequestFormLimitsAttribute { MultipartBodyLengthLimit = MaxUploadBytes });
        group.MapDelete("/models/{id}", DeleteModel);
        group.MapPost("/test/{cameraId:guid}", Test);
    }

    /// <summary>Ergebnis des Testknopfs; Image als data:-URL, damit Bild und Rahmen sicher zusammenpassen.</summary>
    internal sealed record AiTestDto(string Image, IReadOnlyList<AiLiveBox> Boxes, double Milliseconds);

    /// <summary>Testknopf (F16): aktuelles Bild einer Kamera prüfen, auch wenn sie (noch) nicht auf KI-Erkennung steht.</summary>
    private static async Task<IResult> Test(Guid cameraId, LittleSisterDbContext db, AiCameraTest test, ILoggerFactory loggers, CancellationToken ct)
    {
        var camera = await db.Cameras.AsNoTracking().FirstOrDefaultAsync(c => c.Id == cameraId, ct);
        if (camera is null)
            return Results.NotFound();
        try
        {
            var result = await test.RunAsync(camera, ct);
            return Results.Ok(new AiTestDto($"data:image/jpeg;base64,{Convert.ToBase64String(result.Jpeg)}", result.Boxes, Math.Round(result.Milliseconds, 1)));
        }
        catch (AiTestException ex)
        {
            loggers.CreateLogger(typeof(AiEndpoints)).LogWarning("KI-Test für {Camera} fehlgeschlagen: {Error}", camera.Name, ex.Message);
            return Results.Problem(statusCode: StatusCodes.Status409Conflict, title: ex.Code);
        }
    }

    /// <param name="Engine">"Builtin" (OpenVINO in Little Sister) oder "External" (KI-Server per KServe V2).</param>
    internal sealed record AiSettingsDto(
        bool Enabled, string? ModelId, string Device, string Engine = AiEngines.Builtin, string? ExternalUrl = null, string? ExternalModel = null);

    /// <param name="RuntimeAvailable">Sind die OpenVINO-Bibliotheken vorhanden?</param>
    /// <param name="Devices">Gefundene Hardware mit Klarnamen, z. B. CPU und GPU (Intel-Grafik).</param>
    /// <param name="Gpu">Zugriff auf die Grafik-Renderknoten, für Hinweise wie „--group-add 18 ergänzen“.</param>
    internal sealed record AiOverviewDto(
        AiSettingsDto Settings, AiStatus Status, bool RuntimeAvailable, IReadOnlyList<AiDeviceInfo> Devices, GpuAccess Gpu);

    /// <summary>Ein Eintrag der Modellauswahl.</summary>
    /// <param name="State">Installed, Available, Offline, Unknown (Pflichtenheft F02: Symbol, Text, Farbe).</param>
    /// <param name="Size">Größenstufe (fast, balanced, accurate, veryAccurate) oder null bei eigenen Modellen.</param>
    internal sealed record AiModelDto(
        string Id, string Name, string State, string? Size, bool Recommended, string? Family, int? ApproxMegabytes,
        long? SizeBytes, string? License, string? Homepage, string? Source, AiDownloadProgress? Download);

    private static async Task<AiOverviewDto> Overview(LittleSisterDbContext db, OpenVinoObjectDetector detector, OpenVinoRuntime runtime)
    {
        var settings = await db.SystemSettings.AsNoTracking().FirstOrDefaultAsync(s => s.Id == SystemSettings.SingletonId) ?? new SystemSettings();
        var devices = runtime.Devices();
        return new AiOverviewDto(ToDto(settings), detector.Status,
            runtime.TryGetCore(out _), devices, GpuAccess.Check());
    }

    private static AiSettingsDto ToDto(SystemSettings s) =>
        new(s.AiEnabled, s.AiModelId, s.AiDevice, s.AiEngine, s.AiExternalUrl, s.AiExternalModel);

    private static async Task<IResult> UpdateSettings(
        AiSettingsDto request, LittleSisterDbContext db, AiModelStore store, CameraChanges changes)
    {
        var errors = new Dictionary<string, string[]>();
        var device = Devices.FirstOrDefault(d => d.Equals(request.Device, StringComparison.OrdinalIgnoreCase));
        if (device is null)
            errors["device"] = ["invalidAiDevice"];
        var engine = AiEngines.All.FirstOrDefault(e => e.Equals(request.Engine, StringComparison.OrdinalIgnoreCase));
        if (engine is null)
            errors["engine"] = ["invalidAiEngine"];
        if (request.ModelId is not null && store.Get(request.ModelId) is null)
            errors["modelId"] = ["aiModelNotInstalled"];
        var url = string.IsNullOrWhiteSpace(request.ExternalUrl) ? null : request.ExternalUrl.Trim();
        var externalModel = string.IsNullOrWhiteSpace(request.ExternalModel) ? null : request.ExternalModel.Trim();
        if (url is not null && (url.Length > 500 || KServeClient.ParseBaseUrl(url) is null))
            errors["externalUrl"] = ["aiExternalUrlInvalid"];
        if (externalModel is { Length: > 200 })
            errors["externalModel"] = ["aiExternalModelInvalid"];
        if (engine == AiEngines.External)
        {
            // Externer Server: Adresse und Modellname statt eigenem Modell
            if (request.Enabled && url is null)
                errors["externalUrl"] = ["aiExternalUrlRequired"];
            if (request.Enabled && externalModel is null)
                errors["externalModel"] = ["aiExternalModelRequired"];
        }
        // Ohne Modell bleibt die KI aus (F02)
        else if (request.Enabled && request.ModelId is null)
            errors["modelId"] = ["aiNoModel"];
        if (errors.Count > 0)
            return Results.ValidationProblem(errors);

        var settings = await db.SystemSettings.FindAsync(SystemSettings.SingletonId);
        if (settings is null)
            return Results.Problem(statusCode: StatusCodes.Status409Conflict, title: "setupRequired");
        settings.AiEnabled = request.Enabled;
        settings.AiModelId = request.ModelId;
        settings.AiDevice = device!;
        settings.AiEngine = engine!;
        settings.AiExternalUrl = url;
        settings.AiExternalModel = externalModel;
        await db.SaveChangesAsync();
        changes.Notify();
        return Results.Ok(ToDto(settings));
    }

    /// <summary>Katalog und installierte Modelle; prüft dabei, ob die Download-Quellen erreichbar sind.</summary>
    private static async Task<IReadOnlyList<AiModelDto>> Models(AiModelStore store, AiModelDownloads downloads, CancellationToken ct)
    {
        var installed = store.List().ToDictionary(m => m.Id);
        var sources = await downloads.CheckAsync(ct);
        var result = new List<AiModelDto>();
        foreach (var entry in AiModelCatalog.Entries)
        {
            var model = installed.GetValueOrDefault(entry.Id);
            var state = model is not null ? "Installed" : sources.GetValueOrDefault(entry.Id).ToString();
            result.Add(new AiModelDto(entry.Id, entry.Name, state, entry.Size, entry.Recommended, entry.Family.ToString(),
                entry.ApproxMegabytes, model?.SizeBytes, entry.License, entry.Homepage, model?.Source ?? entry.Url, downloads.Progress(entry.Id)));
        }
        foreach (var model in installed.Values.Where(m => AiModelCatalog.Find(m.Id) is null))
            result.Add(new AiModelDto(model.Id, model.Name, "Installed", null, false, model.Family.ToString(), null, model.SizeBytes,
                null, null, model.Source, null));
        return result;
    }

    private static IResult Download(string id, AiModelDownloads downloads)
    {
        var entry = AiModelCatalog.Find(id);
        if (entry is null)
            return Results.NotFound();
        return downloads.Start(entry)
            ? Results.Accepted($"/api/ai/models", downloads.Progress(id))
            : Results.Problem(statusCode: StatusCodes.Status409Conflict, title: "aiDownloadRunning");
    }

    /// <summary>Eigenes Modell (.onnx) hochladen, z. B. ohne Internet; Name optional, Klassenliste optional (eine je Zeile).</summary>
    private static async Task<IResult> Upload(
        IFormFile file, [FromForm] string? name, [FromForm] string? labels, AiModelStore store, LittleSisterDbContext db,
        CameraChanges changes, ILoggerFactory loggers, CancellationToken ct)
    {
        if (file.Length == 0 || !file.FileName.EndsWith(".onnx", StringComparison.OrdinalIgnoreCase))
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["file"] = ["aiOnnxRequired"] });
        var labelList = labels?.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (labelList is { Length: > 1000 } || labelList?.Any(l => l.Length > 50) == true)
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["labels"] = ["aiLabelsInvalid"] });
        // Katalogmodell als Datei hochgeladen (z. B. offline): unter seiner Kennung ablegen
        var catalog = AiModelCatalog.Entries.FirstOrDefault(e => e.Id == Path.GetFileNameWithoutExtension(file.FileName));
        var id = catalog?.Id ?? store.NewIdFrom(file.FileName);
        var display = string.IsNullOrWhiteSpace(name) ? catalog?.Name ?? Path.GetFileNameWithoutExtension(file.FileName) : name.Trim();
        try
        {
            await using var stream = file.OpenReadStream();
            var info = await store.InstallAsync(id, display[..Math.Min(display.Length, 100)], stream, "upload", null, labelList, ct);
            // Wie beim Download: ist noch kein (gültiges) Modell gewählt, gleich dieses nehmen
            var settings = await db.SystemSettings.FindAsync([SystemSettings.SingletonId], ct);
            if (settings is not null && store.Get(settings.AiModelId) is null)
            {
                settings.AiModelId = info.Id;
                await db.SaveChangesAsync(ct);
                changes.Notify();
            }
            return Results.Ok(info);
        }
        catch (AiModelException ex)
        {
            loggers.CreateLogger(typeof(AiEndpoints)).LogWarning("Modell-Upload abgelehnt: {Error}", ex.Message);
            return Results.Problem(statusCode: StatusCodes.Status422UnprocessableEntity, title: ex.Code, detail: ex.Message);
        }
    }

    /// <summary>Löscht ein Modell; war es ausgewählt, ist danach keins mehr gewählt (Kameras nehmen bei Bewegung auf).</summary>
    private static async Task<IResult> DeleteModel(string id, AiModelStore store, LittleSisterDbContext db, CameraChanges changes)
    {
        if (!AiModelStore.IsValidId(id) || !store.Delete(id))
            return Results.NotFound();
        var settings = await db.SystemSettings.FindAsync(SystemSettings.SingletonId);
        if (settings?.AiModelId == id)
        {
            settings.AiModelId = null;
            settings.AiEnabled = false;
            await db.SaveChangesAsync();
        }
        changes.Notify();
        return Results.NoContent();
    }
}

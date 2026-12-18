using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace LittleSister.Infrastructure.Ai;

/// <summary>Gerät für die KI mit Klarname.</summary>
/// <param name="Id">OpenVINO-Kennung, z. B. "CPU" oder "GPU" (Intel-Grafik).</param>
public sealed record AiDeviceInfo(string Id, string Name);

/// <summary>
/// Gemeinsamer OpenVINO-Kern für die ganze Anwendung. Wird erst beim ersten Gebrauch geladen, damit
/// Little Sister ohne OpenVINO-Bibliotheken (oder mit ausgeschalteter KI) ganz normal läuft.
/// </summary>
public sealed class OpenVinoRuntime(IOptions<LittleSisterOptions> options, ILogger<OpenVinoRuntime> logger) : IDisposable
{
    private readonly Lock gate = new();
    private OpenVinoCore? core;
    private string? error;

    /// <summary>Ordner für Modelle und Cache.</summary>
    public string DataPath => Path.GetFullPath(options.Value.Ai.DataPath ?? Path.Combine(options.Value.GetFullDataPath(), "ai"));

    /// <summary>Der Kern; wirft <see cref="OpenVinoException"/>, wenn OpenVINO nicht geladen werden kann.</summary>
    public OpenVinoCore Core
    {
        get
        {
            lock (gate)
            {
                if (core is not null)
                    return core;
                if (error is not null)
                    throw new OpenVinoException(error);
                try
                {
                    core = new OpenVinoCore(options.Value.Ai.OpenVinoPath, Path.Combine(DataPath, "cache"));
                    logger.LogInformation("OpenVINO geladen, Geräte: {Devices}", string.Join(", ", core.Devices()));
                    return core;
                }
                catch (Exception ex) when (ex is OpenVinoException or IOException or UnauthorizedAccessException or DllNotFoundException or EntryPointNotFoundException)
                {
                    // Nicht bei jedem Bild neu versuchen: Bibliotheken kommen erst mit einem Neustart dazu
                    error = ex.Message;
                    logger.LogWarning("OpenVINO nicht verfügbar: {Error}", ex.Message);
                    throw new OpenVinoException(ex.Message);
                }
            }
        }
    }

    /// <summary>Ist OpenVINO ladbar?</summary>
    public bool TryGetCore(out OpenVinoCore? result)
    {
        try { result = Core; return true; }
        catch (OpenVinoException) { result = null; return false; }
    }

    /// <summary>Verfügbare Geräte mit Klarnamen; leer, wenn OpenVINO fehlt.</summary>
    public IReadOnlyList<AiDeviceInfo> Devices()
    {
        if (!TryGetCore(out var c))
            return [];
        var result = new List<AiDeviceInfo>();
        foreach (var id in c!.Devices())
        {
            string name;
            try { name = c.DeviceName(id); }
            catch (OpenVinoException) { name = id; }
            result.Add(new AiDeviceInfo(id, name));
        }
        return result;
    }

    public void Dispose() => core?.Dispose();
}

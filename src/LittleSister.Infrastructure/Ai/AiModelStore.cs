using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LittleSister.Infrastructure.Ai;

/// <summary>Ein installiertes Modell (Pflichtenheft D03).</summary>
/// <param name="Source">Herkunft: Download-Adresse oder "upload".</param>
/// <param name="Sha256">Prüfsumme der Modelldatei (hex, klein).</param>
public sealed record AiModelInfo(
    string Id, string Name, ModelFamily Family, IReadOnlyList<string> Labels, int InputSize,
    string Source, string Sha256, long SizeBytes, DateTimeOffset InstalledAtUtc);

/// <summary>Fehler beim Installieren eines Modells; <see cref="Code"/> geht an die Oberfläche.</summary>
public sealed class AiModelException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

/// <summary>
/// Modelle als Dateien im Datenordner: je Modell ein Ordner mit model.onnx und model.json.
/// Neue Modelle werden vor dem Übernehmen mit OpenVINO geprüft (Familie, Klassen, Eingabegröße).
/// </summary>
public sealed partial class AiModelStore(OpenVinoRuntime runtime, TimeProvider time)
{
    public const string ModelFile = "model.onnx", InfoFile = "model.json";
    private const int DefaultInputSize = 640;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() },
    };

    public string Root => Path.Combine(runtime.DataPath, "models");

    public string ModelPath(string id) => Path.Combine(Root, id, ModelFile);

    public IReadOnlyList<AiModelInfo> List()
    {
        if (!Directory.Exists(Root))
            return [];
        return [.. Directory.EnumerateDirectories(Root).Select(d => Get(Path.GetFileName(d))).OfType<AiModelInfo>().OrderBy(m => m.Name)];
    }

    public AiModelInfo? Get(string? id)
    {
        if (id is null || !IsValidId(id))
            return null;
        var info = Path.Combine(Root, id, InfoFile);
        if (!File.Exists(info) || !File.Exists(ModelPath(id)))
            return null;
        try { return JsonSerializer.Deserialize<AiModelInfo>(File.ReadAllText(info), Json); }
        catch (Exception ex) when (ex is JsonException or IOException) { return null; }
    }

    /// <summary>
    /// Speichert und prüft ein Modell. Bei <paramref name="expectedSha256"/> muss die Prüfsumme passen.
    /// Ohne <paramref name="labels"/> gelten bei 80 Klassen die COCO-Namen.
    /// </summary>
    public async Task<AiModelInfo> InstallAsync(string id, string name, Stream content, string source, string? expectedSha256,
        IReadOnlyList<string>? labels, CancellationToken ct)
    {
        if (!IsValidId(id))
            throw new AiModelException("aiInvalidModelId", $"Ungültige Modellkennung {id}");
        Directory.CreateDirectory(Root);
        var temp = Path.Combine(Root, $".upload-{Guid.NewGuid():N}");
        Directory.CreateDirectory(temp);
        try
        {
            var file = Path.Combine(temp, ModelFile);
            string sha;
            long size;
            await using (var target = File.Create(file))
            using (var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                var buffer = new byte[1 << 16];
                int read;
                while ((read = await content.ReadAsync(buffer, ct)) > 0)
                {
                    hash.AppendData(buffer, 0, read);
                    await target.WriteAsync(buffer.AsMemory(0, read), ct);
                }
                sha = Convert.ToHexStringLower(hash.GetHashAndReset());
                size = target.Length;
            }
            if (expectedSha256 is not null && !sha.Equals(expectedSha256, StringComparison.OrdinalIgnoreCase))
                throw new AiModelException("aiChecksumMismatch", "Prüfsumme der heruntergeladenen Datei stimmt nicht");

            var info = Inspect(id, name, file, source, sha, size, labels);
            await File.WriteAllTextAsync(Path.Combine(temp, InfoFile), JsonSerializer.Serialize(info, Json), ct);

            // Vorhandenes Modell gleicher Kennung ersetzen
            var final = Path.Combine(Root, id);
            if (Directory.Exists(final))
                Directory.Delete(final, recursive: true);
            Directory.Move(temp, final);
            return info;
        }
        finally
        {
            if (Directory.Exists(temp))
                Directory.Delete(temp, recursive: true);
        }
    }

    /// <summary>Liest Ein- und Ausgänge und prüft, ob Little Sister das Modell auswerten kann.</summary>
    private AiModelInfo Inspect(string id, string name, string file, string source, string sha, long size, IReadOnlyList<string>? labels)
    {
        if (!runtime.TryGetCore(out var core))
            throw new AiModelException("aiRuntimeMissing", "OpenVINO ist nicht installiert");
        ModelSignature signature;
        try { signature = core!.ReadSignature(file); }
        catch (OpenVinoException ex) { throw new AiModelException("aiInvalidModel", ex.Message); }

        var family = ModelAdapter.Detect(signature)
            ?? throw new AiModelException("aiUnsupportedModel", "Modellfamilie nicht erkannt (unterstützt: D-FINE/RT-DETR, YOLOX)");
        var classes = ModelAdapter.ClassCount(family, signature);
        labels = labels is { Count: > 0 } ? labels
            : classes == CocoClasses.All.Count ? CocoClasses.All
            : throw new AiModelException("aiLabelsRequired", $"Das Modell kennt {classes} Klassen; bitte eine Klassenliste angeben");
        if (labels.Count != classes)
            throw new AiModelException("aiLabelsMismatch", $"Klassenliste hat {labels.Count} Einträge, das Modell {classes}");

        var shape = signature.Inputs[0].Shape;
        var inputSize = shape[2] > 0 && shape[2] == shape[3] ? (int)shape[2] : DefaultInputSize;
        return new AiModelInfo(id, name, family, labels, inputSize, source, sha, size, time.GetUtcNow());
    }

    public bool Delete(string id)
    {
        var dir = Path.Combine(Root, id);
        if (!IsValidId(id) || !Directory.Exists(dir))
            return false;
        Directory.Delete(dir, recursive: true);
        return true;
    }

    /// <summary>Kennung aus einem Dateinamen: Kleinbuchstaben, Ziffern, Bindestriche; bei Kollision mit Zähler.</summary>
    public string NewIdFrom(string name)
    {
        var baseId = NonId().Replace(Path.GetFileNameWithoutExtension(name).ToLowerInvariant(), "-").Trim('-');
        if (baseId.Length == 0)
            baseId = "modell";
        baseId = "upload-" + baseId[..Math.Min(baseId.Length, 40)];
        var id = baseId;
        for (var n = 2; Directory.Exists(Path.Combine(Root, id)); n++)
            id = $"{baseId}-{n}";
        return id;
    }

    public static bool IsValidId(string id) => ValidId().IsMatch(id);

    [GeneratedRegex("^[a-z0-9][a-z0-9-]{0,63}$")]
    private static partial Regex ValidId();

    [GeneratedRegex("[^a-z0-9]+")]
    private static partial Regex NonId();
}

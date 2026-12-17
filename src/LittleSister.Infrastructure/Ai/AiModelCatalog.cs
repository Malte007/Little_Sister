namespace LittleSister.Infrastructure.Ai;

/// <summary>Ein Modell, das sich per Klick herunterladen lässt (Pflichtenheft F02, F20).</summary>
/// <param name="Size">Größenstufe für die Oberfläche: fast, balanced, accurate, veryAccurate.</param>
/// <param name="ApproxMegabytes">Ungefähre Dateigröße zur Anzeige.</param>
public sealed record AiCatalogEntry(
    string Id, string Name, string Size, ModelFamily Family, string Url, int ApproxMegabytes, bool Recommended,
    string License, string Homepage);

/// <summary>
/// Freie Modelle (Apache 2.0) zum Herunterladen. Mitgeliefert wird keins; der Admin wählt bei der
/// Ersteinrichtung. Die Prüfsumme liefert Hugging Face beim Download mit (X-Linked-ETag).
/// </summary>
public static class AiModelCatalog
{
    private const string Hub = "https://huggingface.co/onnx-community";
    private const string Home = "https://github.com/Peterande/D-FINE";

    public static readonly IReadOnlyList<AiCatalogEntry> Entries =
    [
        new("dfine-n", "D-FINE N", "fast", ModelFamily.DFine, $"{Hub}/dfine_n_coco-ONNX/resolve/main/onnx/model.onnx", 15, false, "Apache-2.0", Home),
        new("dfine-s", "D-FINE S", "balanced", ModelFamily.DFine, $"{Hub}/dfine_s_coco-ONNX/resolve/main/onnx/model.onnx", 41, true, "Apache-2.0", Home),
        new("dfine-m", "D-FINE M", "accurate", ModelFamily.DFine, $"{Hub}/dfine_m_coco-ONNX/resolve/main/onnx/model.onnx", 78, false, "Apache-2.0", Home),
        new("dfine-l", "D-FINE L", "veryAccurate", ModelFamily.DFine, $"{Hub}/dfine_l_coco-ONNX/resolve/main/onnx/model.onnx", 125, false, "Apache-2.0", Home),
    ];

    public static AiCatalogEntry? Find(string id) => Entries.FirstOrDefault(e => e.Id == id);
}

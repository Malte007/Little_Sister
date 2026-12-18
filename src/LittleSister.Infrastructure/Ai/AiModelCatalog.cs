namespace LittleSister.Infrastructure.Ai;

/// <summary>Ein Modell, das sich per Klick herunterladen lässt (Pflichtenheft F02, F20).</summary>
/// <param name="Size">Größenstufe für die Oberfläche: fast, balanced, accurate, veryAccurate.</param>
/// <param name="ApproxMegabytes">Ungefähre Dateigröße zur Anzeige.</param>
/// <param name="Sha256">Fest hinterlegte Prüfsumme; null = vom Server mitgeliefert (Hugging Face).</param>
public sealed record AiCatalogEntry(
    string Id, string Name, string Size, ModelFamily Family, string Url, int ApproxMegabytes, bool Recommended,
    string License, string Homepage, string? Sha256 = null);

/// <summary>
/// Freie Modelle (Apache 2.0) zum Herunterladen. Mitgeliefert wird keins; der Admin wählt bei der
/// Ersteinrichtung. D-FINE: Prüfsumme liefert Hugging Face beim Download mit (X-Linked-ETag).
/// YOLOX: offizielle ONNX-Dateien aus dem GitHub-Release, Prüfsumme fest hinterlegt.
/// Ultralytics-YOLO (v5/v8/11) fehlt absichtlich: AGPL-3.0, verträgt sich nicht mit der Doppellizenz.
/// </summary>
public static class AiModelCatalog
{
    private const string Hub = "https://huggingface.co/onnx-community";
    private const string Home = "https://github.com/Peterande/D-FINE";
    private const string YoloxHome = "https://github.com/Megvii-BaseDetection/YOLOX";
    private const string YoloxRelease = YoloxHome + "/releases/download/0.1.1rc0";

    public static readonly IReadOnlyList<AiCatalogEntry> Entries =
    [
        new("dfine-n", "D-FINE N", "fast", ModelFamily.DFine, $"{Hub}/dfine_n_coco-ONNX/resolve/main/onnx/model.onnx", 15, false, "Apache-2.0", Home),
        new("dfine-s", "D-FINE S", "balanced", ModelFamily.DFine, $"{Hub}/dfine_s_coco-ONNX/resolve/main/onnx/model.onnx", 41, true, "Apache-2.0", Home),
        new("dfine-m", "D-FINE M", "accurate", ModelFamily.DFine, $"{Hub}/dfine_m_coco-ONNX/resolve/main/onnx/model.onnx", 78, false, "Apache-2.0", Home),
        new("dfine-l", "D-FINE L", "veryAccurate", ModelFamily.DFine, $"{Hub}/dfine_l_coco-ONNX/resolve/main/onnx/model.onnx", 125, false, "Apache-2.0", Home),
        new("yolox-nano", "YOLOX Nano", "fast", ModelFamily.Yolox, $"{YoloxRelease}/yolox_nano.onnx", 4, false, "Apache-2.0", YoloxHome,
            "c789161ed43c8269fcd4e67c67eeeb4e80c622da2eb296a20bc6007bd18a0b7d"),
        new("yolox-tiny", "YOLOX Tiny", "fast", ModelFamily.Yolox, $"{YoloxRelease}/yolox_tiny.onnx", 20, false, "Apache-2.0", YoloxHome,
            "427cc366d34e27ff7a03e2899b5e3671425c262ea2291f88bb942bc1cc70b0f7"),
        new("yolox-s", "YOLOX S", "balanced", ModelFamily.Yolox, $"{YoloxRelease}/yolox_s.onnx", 36, false, "Apache-2.0", YoloxHome,
            "c5c2d13e59ae883e6af3b45daea64af4833a4951c92d116ec270d9ddbe998063"),
        new("yolox-m", "YOLOX M", "accurate", ModelFamily.Yolox, $"{YoloxRelease}/yolox_m.onnx", 101, false, "Apache-2.0", YoloxHome,
            "21ff6cfdeb53b013bac2249599e55f00bff3cfdfdab37ed7a4620818c1d15b3f"),
        new("yolox-l", "YOLOX L", "veryAccurate", ModelFamily.Yolox, $"{YoloxRelease}/yolox_l.onnx", 217, false, "Apache-2.0", YoloxHome,
            "7860ae79de6c89a3c1eb72ae9a2756c0ccfbe04b7791bb5880afabd97855a411"),
    ];

    public static AiCatalogEntry? Find(string id) => Entries.FirstOrDefault(e => e.Id == id);
}

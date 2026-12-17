namespace LittleSister.Infrastructure.Ai;

/// <summary>Unterstützte Modellfamilien; jede braucht eigene Vorbereitung und Auswertung.</summary>
[System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<ModelFamily>))]
public enum ModelFamily
{
    /// <summary>D-FINE bzw. RT-DETR: Ausgänge Klassenwerte [1,N,C] und Rahmen [1,N,4] (cx, cy, w, h relativ).</summary>
    DFine,
    /// <summary>YOLOX: ein Ausgang [1,8400,5+C] mit Gitter-Kodierung, danach NMS.</summary>
    Yolox,
}

/// <summary>Bereitet Bilder für eine Modellfamilie vor und wertet deren Ausgänge aus.</summary>
public abstract class ModelAdapter
{
    public abstract ModelFamily Family { get; }

    /// <summary>ffmpeg-Filter, der das Kamerabild passend für das Modell verkleinert.</summary>
    public abstract string ScaleFilter(int size);

    /// <summary>Schreibt das Bild als Eingabe [1,3,size,size] in <paramref name="input"/>.</summary>
    public abstract void Prepare(RgbFrame frame, int size, Span<float> input);

    /// <summary>Alle Objekte ab <paramref name="minConfidence"/> mit Rahmen relativ zum Bild.</summary>
    public abstract IReadOnlyList<Detection> Parse(IReadOnlyList<TensorData> outputs, RgbFrame frame, int size,
        IReadOnlyList<string> labels, float minConfidence);

    public static ModelAdapter For(ModelFamily family) => family switch
    {
        ModelFamily.DFine => new DFineAdapter(),
        ModelFamily.Yolox => new YoloxAdapter(),
        _ => throw new ArgumentOutOfRangeException(nameof(family)),
    };

    /// <summary>Erkennt die Familie an Ein- und Ausgängen; null = nicht unterstützt.</summary>
    public static ModelFamily? Detect(ModelSignature signature)
    {
        if (signature.Inputs.Count != 1 || signature.Inputs[0].Shape.Length != 4 || signature.Inputs[0].Shape[1] is not (3 or -1))
            return null;
        var outs = signature.Outputs;
        if (outs.Count == 2 && outs.All(o => o.Shape.Length == 3) && outs.Count(o => o.Shape[2] == 4) == 1)
            return ModelFamily.DFine;
        if (outs.Count == 1 && outs[0].Shape.Length == 3 && outs[0].Shape[2] > 5)
            return ModelFamily.Yolox;
        return null;
    }

    /// <summary>Anzahl Klassen laut Modell; -1 = unbekannt.</summary>
    public static int ClassCount(ModelFamily family, ModelSignature signature) => family switch
    {
        ModelFamily.DFine => (int)signature.Outputs.First(o => o.Shape[2] != 4).Shape[2],
        ModelFamily.Yolox => (int)signature.Outputs[0].Shape[2] - 5,
        _ => -1,
    };

    /// <summary>
    /// Überträgt das Bild in die Eingabe (Kanal-weise, CHW). Bei <paramref name="stretch"/> wird auf das
    /// ganze Quadrat gezogen, sonst seitenrichtig links oben eingesetzt und der Rest mit <paramref name="pad"/> gefüllt.
    /// Gibt den Maßstab zurück (Eingabepixel je Bildpixel, Breite und Höhe).
    /// </summary>
    protected static (float Sx, float Sy) Fill(RgbFrame frame, int size, Span<float> input, bool stretch, bool bgr, float scale, float pad)
    {
        var plane = size * size;
        float sx, sy;
        if (stretch)
            (sx, sy) = ((float)size / frame.Width, (float)size / frame.Height);
        else
            sx = sy = Math.Min((float)size / frame.Width, (float)size / frame.Height);
        var w = Math.Min(size, (int)Math.Round(frame.Width * sx));
        var h = Math.Min(size, (int)Math.Round(frame.Height * sy));
        if (!stretch)
            input[..(3 * plane)].Fill(pad);

        var px = frame.Pixels;
        for (var y = 0; y < h; y++)
        {
            // Nächster Nachbar genügt: ffmpeg liefert das Bild meist schon in passender Größe
            var srcRow = Math.Min(frame.Height - 1, (int)(y / sy)) * frame.Width * 3;
            for (var x = 0; x < w; x++)
            {
                var s = srcRow + Math.Min(frame.Width - 1, (int)(x / sx)) * 3;
                var d = y * size + x;
                float r = px[s] * scale, g = px[s + 1] * scale, b = px[s + 2] * scale;
                input[d] = bgr ? b : r;
                input[plane + d] = g;
                input[2 * plane + d] = bgr ? r : b;
            }
        }
        return (sx, sy);
    }

    protected static string LabelOf(IReadOnlyList<string> labels, int id) => id < labels.Count ? labels[id] : $"class{id}";
}

/// <summary>D-FINE/RT-DETR: Bild auf das Quadrat gezogen, RGB 0–1, kein NMS nötig.</summary>
public sealed class DFineAdapter : ModelAdapter
{
    public override ModelFamily Family => ModelFamily.DFine;

    public override string ScaleFilter(int size) => $"scale={size}:{size}";

    public override void Prepare(RgbFrame frame, int size, Span<float> input) =>
        Fill(frame, size, input, stretch: true, bgr: false, scale: 1f / 255, pad: 0);

    public override IReadOnlyList<Detection> Parse(IReadOnlyList<TensorData> outputs, RgbFrame frame, int size,
        IReadOnlyList<string> labels, float minConfidence)
    {
        var boxes = outputs.First(o => o.Shape[^1] == 4);
        var logits = outputs.First(o => !ReferenceEquals(o, boxes));
        var queries = (int)logits.Shape[1];
        var classes = (int)logits.Shape[2];
        var result = new List<Detection>();
        for (var q = 0; q < queries; q++)
        {
            // Je Anfrage die beste Klasse; Werte sind Logits → Sigmoid
            var best = 0;
            var row = q * classes;
            for (var c = 1; c < classes; c++)
                if (logits.Values[row + c] > logits.Values[row + best])
                    best = c;
            var confidence = 1f / (1f + MathF.Exp(-logits.Values[row + best]));
            if (confidence < minConfidence)
                continue;
            var b = q * 4;
            float cx = boxes.Values[b], cy = boxes.Values[b + 1], w = boxes.Values[b + 2], h = boxes.Values[b + 3];
            result.Add(Clamp(new Detection(LabelOf(labels, best), confidence, cx - w / 2, cy - h / 2, w, h)));
        }
        return result;
    }

    internal static Detection Clamp(Detection d)
    {
        var x = Math.Clamp(d.X, 0, 1);
        var y = Math.Clamp(d.Y, 0, 1);
        return d with { X = x, Y = y, Width = Math.Clamp(d.X + d.Width, 0, 1) - x, Height = Math.Clamp(d.Y + d.Height, 0, 1) - y };
    }
}

/// <summary>YOLOX: seitenrichtig links oben eingesetzt (Rand grau 114), BGR 0–255, Gitter-Kodierung und NMS.</summary>
public sealed class YoloxAdapter : ModelAdapter
{
    private static readonly int[] Strides = [8, 16, 32];
    private const float NmsIou = 0.45f;

    public override ModelFamily Family => ModelFamily.Yolox;

    public override string ScaleFilter(int size) => $"scale={size}:{size}:force_original_aspect_ratio=decrease";

    public override void Prepare(RgbFrame frame, int size, Span<float> input) =>
        Fill(frame, size, input, stretch: false, bgr: true, scale: 1, pad: 114);

    public override IReadOnlyList<Detection> Parse(IReadOnlyList<TensorData> outputs, RgbFrame frame, int size,
        IReadOnlyList<string> labels, float minConfidence)
    {
        var output = outputs[0];
        var anchors = (int)output.Shape[1];
        var width = (int)output.Shape[2];
        var classes = width - 5;
        var scale = Math.Min((float)size / frame.Width, (float)size / frame.Height);
        var (imgW, imgH) = (frame.Width * scale, frame.Height * scale);

        var candidates = new List<(int Class, float Score, float X1, float Y1, float X2, float Y2)>();
        var index = 0;
        foreach (var stride in Strides)
        {
            var grid = size / stride;
            for (var gy = 0; gy < grid; gy++)
            for (var gx = 0; gx < grid; gx++, index++)
            {
                if (index >= anchors)
                    break;
                var o = index * width;
                var v = output.Values;
                var best = 0;
                for (var c = 1; c < classes; c++)
                    if (v[o + 5 + c] > v[o + 5 + best])
                        best = c;
                var score = v[o + 4] * v[o + 5 + best]; // Objekt × Klasse, beide schon als Wahrscheinlichkeit
                if (score < minConfidence)
                    continue;
                var cx = (v[o] + gx) * stride;
                var cy = (v[o + 1] + gy) * stride;
                var w = MathF.Exp(v[o + 2]) * stride;
                var h = MathF.Exp(v[o + 3]) * stride;
                candidates.Add((best, score, cx - w / 2, cy - h / 2, cx + w / 2, cy + h / 2));
            }
        }

        // Je Klasse überlappende Rahmen zusammenfassen (NMS): der sicherste bleibt
        var kept = new List<Detection>();
        foreach (var group in candidates.GroupBy(c => c.Class))
        {
            var sorted = group.OrderByDescending(c => c.Score).ToList();
            var keep = new List<(int Class, float Score, float X1, float Y1, float X2, float Y2)>();
            foreach (var c in sorted)
                if (keep.All(k => Iou(k.X1, k.Y1, k.X2, k.Y2, c.X1, c.Y1, c.X2, c.Y2) <= NmsIou))
                    keep.Add(c);
            kept.AddRange(keep.Select(k => DFineAdapter.Clamp(new Detection(LabelOf(labels, k.Class), k.Score,
                k.X1 / imgW, k.Y1 / imgH, (k.X2 - k.X1) / imgW, (k.Y2 - k.Y1) / imgH))));
        }
        return kept;
    }

    private static float Iou(float ax1, float ay1, float ax2, float ay2, float bx1, float by1, float bx2, float by2)
    {
        var iw = Math.Max(0, Math.Min(ax2, bx2) - Math.Max(ax1, bx1));
        var ih = Math.Max(0, Math.Min(ay2, by2) - Math.Max(ay1, by1));
        var inter = iw * ih;
        var union = (ax2 - ax1) * (ay2 - ay1) + (bx2 - bx1) * (by2 - by1) - inter;
        return union <= 0 ? 0 : inter / union;
    }
}

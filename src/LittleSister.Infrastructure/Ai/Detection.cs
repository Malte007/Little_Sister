namespace LittleSister.Infrastructure.Ai;

/// <summary>Ein erkanntes Objekt; Rahmen relativ zum Bild (0–1), X/Y = linke obere Ecke.</summary>
public sealed record Detection(string Label, float Confidence, float X, float Y, float Width, float Height);

/// <summary>Ein Bild im RGB-Format (3 Byte je Pixel, zeilenweise).</summary>
public sealed record RgbFrame(int Width, int Height, byte[] Pixels)
{
    /// <summary>So viel später als gewöhnlich kam das Bild an; für den Zeitpunkt der Rahmen abzuziehen.</summary>
    public TimeSpan Delay { get; init; }
}

/// <summary>Die 80 Objektarten des COCO-Datensatzes in der üblichen Reihenfolge der Modelle.</summary>
public static class CocoClasses
{
    public static readonly IReadOnlyList<string> All =
    [
        "person", "bicycle", "car", "motorcycle", "airplane", "bus", "train", "truck", "boat", "traffic light",
        "fire hydrant", "stop sign", "parking meter", "bench", "bird", "cat", "dog", "horse", "sheep", "cow",
        "elephant", "bear", "zebra", "giraffe", "backpack", "umbrella", "handbag", "tie", "suitcase", "frisbee",
        "skis", "snowboard", "sports ball", "kite", "baseball bat", "baseball glove", "skateboard", "surfboard", "tennis racket", "bottle",
        "wine glass", "cup", "fork", "knife", "spoon", "bowl", "banana", "apple", "sandwich", "orange",
        "broccoli", "carrot", "hot dog", "pizza", "donut", "cake", "chair", "couch", "potted plant", "bed",
        "dining table", "toilet", "tv", "laptop", "mouse", "remote", "keyboard", "cell phone", "microwave", "oven",
        "toaster", "sink", "refrigerator", "book", "clock", "vase", "scissors", "teddy bear", "hair drier", "toothbrush",
    ];

    /// <summary>Gruppen für die einfache Oberfläche (Pflichtenheft F05).</summary>
    public static readonly IReadOnlyDictionary<string, string[]> Groups = new Dictionary<string, string[]>
    {
        ["persons"] = ["person"],
        ["vehicles"] = ["car", "truck", "bus", "motorcycle", "bicycle"],
        ["animals"] = ["cat", "dog", "bird"],
    };
}

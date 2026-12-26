namespace LittleSister.Infrastructure.Ai;

/// <summary>
/// Liest Bilder aus einem PPM-Strom (ffmpeg „-c:v ppm -f image2pipe“). Jedes Bild bringt seine Größe
/// im Kopf mit; so muss Little Sister das Seitenverhältnis der Kamera nicht vorher kennen.
/// </summary>
public static class PpmReader
{
    /// <summary>
    /// Nächstes Bild oder null am Ende des Stroms. Passt <paramref name="reuse"/> in der Größe, wird es
    /// überschrieben statt neuer Speicher belegt.
    /// </summary>
    public static async Task<RgbFrame?> ReadAsync(Stream stream, CancellationToken ct, byte[]? reuse = null)
    {
        var magic = await TokenAsync(stream, ct);
        if (magic is null)
            return null;
        if (magic != "P6")
            throw new InvalidDataException($"Kein PPM-Bild (Kennung {magic})");
        var width = int.Parse(await TokenAsync(stream, ct) ?? throw new EndOfStreamException());
        var height = int.Parse(await TokenAsync(stream, ct) ?? throw new EndOfStreamException());
        var max = int.Parse(await TokenAsync(stream, ct) ?? throw new EndOfStreamException());
        if (max != 255 || width <= 0 || height <= 0 || width > 8192 || height > 8192)
            throw new InvalidDataException($"PPM-Bild nicht unterstützt ({width}×{height}, max {max})");
        var size = width * height * 3;
        var pixels = reuse?.Length == size ? reuse : new byte[size];
        try { await stream.ReadExactlyAsync(pixels, ct); }
        catch (EndOfStreamException) { return null; }
        return new RgbFrame(width, height, pixels);
    }

    /// <summary>Ein Wort des Kopfes; danach genau ein Trennzeichen verbraucht (wie im PPM-Format vorgeschrieben).</summary>
    private static async Task<string?> TokenAsync(Stream stream, CancellationToken ct)
    {
        var buffer = new byte[1];
        var text = new System.Text.StringBuilder();
        while (true)
        {
            if (await stream.ReadAsync(buffer, ct) == 0)
                return text.Length == 0 ? null : text.ToString();
            var c = (char)buffer[0];
            if (char.IsWhiteSpace(c))
            {
                if (text.Length > 0)
                    return text.ToString();
                continue;
            }
            text.Append(c);
        }
    }
}

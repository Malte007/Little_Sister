namespace LittleSister.Core.Settings;

/// <summary>Fehlercodes mit Grenzwert, z. B. „outOfRange:0:60“; die Oberfläche nennt die Grenze in der Meldung.</summary>
public static class LimitError
{
    public static string Range(int min, int max) => $"outOfRange:{min}:{max}";

    public static string AtLeast(int min) => $"tooSmall:{min}";

    public static string MaxLength(int max) => $"tooLong:{max}";
}

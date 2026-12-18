namespace LittleSister.Core.Cameras;

/// <summary>Gruppe in der Startansicht, z. B. „Draußen“; jede Kamera gehört zu höchstens einer Gruppe.</summary>
public sealed class CameraGroup
{
    public const int MaxNameLength = 50, MaxGroups = 50;

    public Guid Id { get; set; } = Guid.NewGuid();

    public string Name { get; set; } = "";

    /// <summary>Position in der Startansicht (aufsteigend).</summary>
    public int SortOrder { get; set; }
}

/// <summary>Größe einer Kachel in der Startansicht.</summary>
public enum TileSize
{
    Normal,
    /// <summary>Doppelt so breit wie eine normale Kachel.</summary>
    Large,
}

/// <summary>Spalten der Startansicht; 0 = automatisch nach Fensterbreite.</summary>
public static class HomeColumns
{
    public const int Auto = 0;

    public static readonly int[] All = [Auto, 2, 3, 4];
}

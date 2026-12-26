namespace LittleSister.Infrastructure.Recording;

/// <summary>
/// Ordner im Arbeitsspeicher (Linux: /dev/shm) für den Zwischenspeicher einer Kamera: Solange nichts auslöst, wird so
/// nichts auf die Platte geschrieben. In Docker ist er meist nur 64 MB groß; reicht das nicht, dient der Aufnahmeordner.
/// </summary>
internal sealed class MemoryBuffer(Guid cameraId, string root = "/dev/shm")
{
    /// <summary>So viel muss beim Start frei sein; ein Zwischenspeicher braucht je Kamera grob 5 bis 20 MB.</summary>
    private const long MinFreeBytes = 32L * 1024 * 1024;

    private readonly string directory = Path.Combine(root, $"little-sister-{cameraId:N}");
    private bool full;

    /// <summary>Legt den Ordner an; null, wenn kein Arbeitsspeicher dafür da ist.</summary>
    public string? TryCreate()
    {
        try
        {
            if (full || !OperatingSystem.IsLinux() || !Directory.Exists(root) || new DriveInfo(root).AvailableFreeSpace < MinFreeBytes)
                return null;
            // Nur für den Dienst lesbar: Der Ordner liegt außerhalb der Aufnahmen
            Directory.CreateDirectory(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            return directory;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>Lief der Arbeitsspeicher voll? Dann liefert <see cref="TryCreate"/> ihn nicht mehr.</summary>
    public bool GaveUp(string used, string? error)
    {
        if (used != directory || error?.Contains("No space left on device", StringComparison.OrdinalIgnoreCase) != true)
            return false;
        return full = true;
    }

    public void Delete()
    {
        try
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* nächster Start räumt auf */ }
    }
}

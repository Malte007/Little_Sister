using System.Diagnostics;

namespace LittleSister.Infrastructure.Ai;

/// <summary>Zugriff auf die Grafik-Renderknoten (/dev/dri/renderD*), damit die KI-Seite ohne Terminal sagt, was fehlt.</summary>
/// <param name="Node">Erster gefundener Renderknoten, null = kein Grafikgerät sichtbar (z. B. /dev/dri nicht durchgereicht).</param>
/// <param name="Accessible">Darf Little Sister den Knoten öffnen?</param>
/// <param name="GroupId">Gruppennummer des Knotens, z. B. für <c>--group-add</c>.</param>
public sealed record GpuAccess(string? Node, bool Accessible, int? GroupId)
{
    /// <summary>Prüft die Renderknoten unter <paramref name="directory"/>.</summary>
    public static GpuAccess Check(string directory = "/dev/dri")
    {
        if (!OperatingSystem.IsLinux() || !Directory.Exists(directory))
            return new GpuAccess(null, false, null);
        var nodes = Directory.GetFiles(directory, "renderD*").Order(StringComparer.Ordinal).ToList();
        if (nodes.Count == 0)
            return new GpuAccess(null, false, null);
        // Ein öffenbarer Knoten genügt
        foreach (var node in nodes)
            if (CanOpen(node))
                return new GpuAccess(node, true, GroupOf(node));
        return new GpuAccess(nodes[0], false, GroupOf(nodes[0]));
    }

    private static bool CanOpen(string path)
    {
        try
        {
            using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.ReadWrite);
            return true;
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException)
        {
            return false;
        }
    }

    /// <summary>Gruppennummer per <c>stat</c> (.NET kennt keine API dafür); null, wenn das nicht geht.</summary>
    private static int? GroupOf(string path)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo("stat", ["-c", "%g", path])
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false
            });
            if (process is null)
                return null;
            var output = process.StandardOutput.ReadToEnd();
            if (!process.WaitForExit(2000))
                return null;
            return process.ExitCode == 0 && int.TryParse(output.Trim(), out var gid) ? gid : null;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return null;
        }
    }
}

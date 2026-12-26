using System.ComponentModel;
using System.Diagnostics;
using LittleSister.Core.Cameras;
using Microsoft.Extensions.Logging;

namespace LittleSister.Infrastructure.Recording;

/// <summary>
/// Prüft einmal je Kamera, ob sie den Ton schon als AAC sendet. Dann muss ffmpeg ihn nicht umwandeln, was bei dauernd
/// laufendem Stream etwa die Hälfte seiner CPU-Last spart. Im Zweifel wird umgewandelt: Das klappt mit jedem Format.
/// </summary>
internal sealed class AudioFormat(RecordingOptions options, ILogger logger)
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    private bool? copy;

    /// <summary>Kann der Ton unverändert übernommen werden? Das Ergebnis bleibt gemerkt, damit Neustarts nicht länger dauern.</summary>
    public async Task<bool> CanCopyAsync(IReadOnlyList<string> inputArguments, CancellationToken ct)
    {
        if (copy is { } known)
            return known;
        var output = await ProbeAsync(inputArguments, ct);
        if (output is null)
            return false; // nicht erreichbar oder nicht lesbar: beim nächsten Start erneut fragen
        copy = IsCopyable(output);
        logger.LogDebug("Ton der Kamera: {Format}, wird {Action}", output.Trim() is { Length: > 0 } format ? format.ReplaceLineEndings(" ") : "keiner",
            copy.Value ? "kopiert" : "umgewandelt");
        return copy.Value;
    }

    /// <summary>Beim nächsten Start neu prüfen.</summary>
    public void Forget() => copy = null;

    /// <summary>Wertet "codec_name=…" und "extradata_size=…" aus; ohne Kopfdaten (extradata) nimmt MP4 den Ton nicht zuverlässig an.</summary>
    internal static bool IsCopyable(string output)
    {
        var lines = output.Split('\n', StringSplitOptions.TrimEntries);
        return lines.Contains("codec_name=aac")
            && lines.Any(l => l.StartsWith("extradata_size=", StringComparison.Ordinal) && int.TryParse(l["extradata_size=".Length..], out var size) && size > 0);
    }

    /// <returns>Ausgabe von ffprobe (leer = kein Ton) oder null bei einem Fehler.</returns>
    private async Task<string?> ProbeAsync(IReadOnlyList<string> inputArguments, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(options.FfprobePath) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var arg in (string[])["-v", "error", .. inputArguments, "-select_streams", "a:0",
            "-show_entries", "stream=codec_name,extradata_size", "-of", "default=noprint_wrappers=1"])
            psi.ArgumentList.Add(arg);
        using var process = new Process { StartInfo = psi };
        try
        {
            process.Start();
        }
        catch (Win32Exception)
        {
            return null;
        }
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(Timeout);
        try
        {
            var stdout = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var stderr = process.StandardError.ReadToEndAsync(timeout.Token);
            await process.WaitForExitAsync(timeout.Token);
            if (process.ExitCode == 0)
                return await stdout;
            logger.LogDebug("Tonformat nicht ermittelt: {Error}", StreamUrl.Redact((await stderr).Trim()));
            return null;
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        finally
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { /* bereits beendet */ }
        }
    }
}

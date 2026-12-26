using System.Diagnostics;
using LittleSister.Infrastructure.Recording;
using Microsoft.Extensions.Logging.Abstractions;

namespace LittleSister.Infrastructure.Tests;

public class AudioFormatTests
{
    [Theory]
    [InlineData("codec_name=aac\nextradata_size=2\n", true)]
    [InlineData("codec_name=aac\n", false)] // ohne Kopfdaten lieber umwandeln
    [InlineData("codec_name=aac_latm\nextradata_size=2\n", false)]
    [InlineData("codec_name=pcm_alaw\n", false)]
    [InlineData("", false)] // Kamera ohne Ton
    public void IsCopyable_NurFertigesAac(string output, bool expected) => Assert.Equal(expected, AudioFormat.IsCopyable(output));

    [Fact]
    public async Task Pruefung_ErkenntFormatUndMerktEsBisZumVergessen()
    {
        var dir = Directory.CreateTempSubdirectory("ls-ton-").FullName;
        try
        {
            string Create(string name, string codec)
            {
                var file = Path.Combine(dir, name);
                using var ffmpeg = Process.Start("ffmpeg", ["-v", "error", "-y", "-f", "lavfi", "-i", "sine=duration=1", "-ar", "8000", "-c:a", codec, file]);
                ffmpeg.WaitForExit();
                return file;
            }
            var aac = Create("aac.mkv", "aac");
            var g711 = Create("g711.mkv", "pcm_alaw");
            var audio = new AudioFormat(new RecordingOptions { FfprobePath = "ffprobe" }, NullLogger.Instance);

            Assert.False(await audio.CanCopyAsync(["-i", Path.Combine(dir, "fehlt.mkv")], default)); // nicht erreichbar: nichts merken
            Assert.True(await audio.CanCopyAsync(["-i", aac], default));
            Assert.True(await audio.CanCopyAsync(["-i", g711], default)); // gemerkt
            audio.Forget();
            Assert.False(await audio.CanCopyAsync(["-i", g711], default));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}

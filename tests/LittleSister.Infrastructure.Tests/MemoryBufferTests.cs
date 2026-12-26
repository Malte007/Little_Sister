using LittleSister.Infrastructure.Recording;

namespace LittleSister.Infrastructure.Tests;

public class MemoryBufferTests
{
    [Fact]
    public void VollerArbeitsspeicher_WirdNichtMehrBenutzt()
    {
        if (!OperatingSystem.IsLinux())
            return;
        var root = Directory.CreateTempSubdirectory("ls-ram-").FullName;
        try
        {
            var memory = new MemoryBuffer(Guid.NewGuid(), root);
            var directory = memory.TryCreate();
            Assert.NotNull(directory);
            // Andere Fehler und ein voller Aufnahmeordner ändern nichts
            Assert.False(memory.GaveUp(directory, "Connection refused"));
            Assert.False(memory.GaveUp("/recordings/.buffer", "No space left on device"));
            Assert.NotNull(memory.TryCreate());

            Assert.True(memory.GaveUp(directory, "av_write: No space left on device"));
            Assert.Null(memory.TryCreate());
            memory.Delete();
            Assert.Empty(Directory.GetDirectories(root));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void OhneArbeitsspeicher_KeinOrdner() =>
        Assert.Null(new MemoryBuffer(Guid.NewGuid(), "/gibt/es/nicht").TryCreate());
}

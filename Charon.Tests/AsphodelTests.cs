using System.IO;
using Charon.Core;
using Xunit;

namespace Charon.Tests;

public sealed class AsphodelTests : IDisposable
{
    readonly TempFolder _tmp = new();
    public void Dispose() => _tmp.Dispose();

    // A batch inside the sandbox: the real meadows are never touched.
    AsphodelBatch Batch() => new() { Id = "test", CreatedUtc = DateTime.UtcNow, Dir = _tmp.Dir("meadows") };

    [Theory]
    [InlineData(null, 30)]
    [InlineData(777L, 777)]
    public void Buried_folder_can_be_restored(long? knownBytes, long expected)
    {
        var b = Batch();
        var dir = _tmp.Dir("node_modules");
        var file = _tmp.File(@"node_modules\a\b.js", 30);

        Assert.Equal(expected, Asphodel.Bury(b, dir, knownBytes));
        Assert.False(Directory.Exists(dir));

        Assert.True(Asphodel.Restore(b, b.Entries.Single(), out _));
        Assert.Equal(30, new FileInfo(file).Length);
    }

    [Fact]
    public void Purged_batch_is_gone_for_good()
    {
        var b = Batch();
        _tmp.File(@"build\x\y.bin", 50);
        Asphodel.Bury(b, _tmp.PathOf("build"));

        Assert.Equal(50, Asphodel.Purge(b));
        Assert.Empty(b.Entries);
        Assert.False(Directory.Exists(b.Dir));
    }
}

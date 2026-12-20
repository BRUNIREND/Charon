using System.IO;
using Charon.Core;
using Xunit;

namespace Charon.Tests;

public sealed class FileOpsTests : IDisposable
{
    readonly TempFolder _tmp = new();
    public void Dispose() => _tmp.Dispose();

    static long Delete(string path, TimeSpan minAge = default, bool keepRoot = false) =>
        FileOps.Delete(path, minAge, keepRoot, CancellationToken.None);

    // ---- what gets deleted ----

    [Fact]
    public void Deletes_the_whole_tree_and_reports_freed_bytes()
    {
        var root = _tmp.Dir("junk");
        for (int i = 0; i < 30; i++)
            for (int k = 0; k < 20; k++)
                _tmp.File($@"junk\p{i % 5}\d{i}\{k}.js", 100);
        _tmp.Dir(@"junk\empty\deeper");

        Assert.Equal(30 * 20 * 100, Delete(root));
        Assert.False(Directory.Exists(root));
    }

    [Fact]
    public void Deletes_many_files_lying_in_one_folder()
    {
        var root = _tmp.Dir("flat");
        for (int i = 0; i < 1500; i++) _tmp.File($@"flat\{i}.tmp", 3);

        Assert.Equal(4500, Delete(root));
        Assert.False(Directory.Exists(root));
    }

    [Fact]
    public void Deletes_a_single_file_only()
    {
        var f = _tmp.File("one.log", 42);
        var other = _tmp.File("two.log");

        Assert.Equal(42, Delete(f));
        Assert.False(File.Exists(f));
        Assert.True(File.Exists(other));
    }

    [Fact]
    public void Deletes_read_only_and_hidden_files()
    {
        var root = _tmp.Dir("junk");
        File.SetAttributes(_tmp.File(@"junk\ro.txt"), FileAttributes.ReadOnly);
        File.SetAttributes(_tmp.File(@"junk\hidden.txt"), FileAttributes.Hidden | FileAttributes.System);

        Delete(root);
        Assert.False(Directory.Exists(root));
    }

    [Fact]
    public void Missing_path_frees_nothing() => Assert.Equal(0, Delete(_tmp.PathOf("nope")));

    [Fact]
    public void KeepRoot_empties_the_folder_but_leaves_it()
    {
        var root = _tmp.Dir("cache");
        _tmp.File(@"cache\a\b.bin");

        Delete(root, keepRoot: true);
        Assert.True(Directory.Exists(root));
        Assert.Empty(Directory.EnumerateFileSystemEntries(root));
    }

    // ---- what must survive ----

    [Fact]
    public void MinAge_spares_fresh_files_and_their_folders()
    {
        var root = _tmp.Dir("temp");
        var old = _tmp.File(@"temp\old\a.tmp", 10, TimeSpan.FromDays(3));
        var fresh = _tmp.File(@"temp\fresh\b.tmp", 10);

        Assert.Equal((10L, 1), FileOps.Measure(root, TimeSpan.FromDays(1), CancellationToken.None));
        Assert.Equal(10, Delete(root, TimeSpan.FromDays(1)));
        Assert.False(File.Exists(old));
        Assert.True(File.Exists(fresh));
    }

    [Fact]
    public void Files_in_use_are_skipped_and_the_rest_goes()
    {
        var root = _tmp.Dir("busy");
        var held = _tmp.File(@"busy\sub\held.bin", 10);
        var free = _tmp.File(@"busy\sub\free.bin", 7);

        using (new FileStream(held, FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.Equal(7, Delete(root));

        Assert.True(File.Exists(held));
        Assert.False(File.Exists(free));
    }

    [Fact]
    public void Junction_inside_is_not_followed()
    {
        var outside = _tmp.File(@"outside\precious.txt");
        var root = _tmp.Dir("junk");
        _tmp.File(@"junk\sub\a.js", 5);
        var link = _tmp.Junction(@"junk\sub\link", _tmp.PathOf("outside"));

        Assert.Equal(5, FileOps.Measure(root, TimeSpan.Zero, CancellationToken.None).bytes);
        Assert.Equal(5, Delete(root));
        Assert.True(File.Exists(outside));
        Assert.True(Directory.Exists(link));
    }

    [Fact]
    public void Junction_itself_is_not_cleaned()
    {
        var outside = _tmp.File(@"outside\precious.txt");
        var link = _tmp.Junction("link", _tmp.PathOf("outside"));

        Assert.Equal(0, Delete(link));
        Assert.True(File.Exists(outside));
    }

    [Fact]
    public void Cancelled_delete_throws_and_touches_nothing()
    {
        var root = _tmp.Dir("junk");
        var f = _tmp.File(@"junk\a\b.js");
        var cancelled = new CancellationToken(true);

        Assert.ThrowsAny<OperationCanceledException>(() => FileOps.Delete(root, TimeSpan.Zero, false, cancelled));
        Assert.True(File.Exists(f));
    }

    [Fact]
    public void Cancelled_measure_stops_even_among_folders_without_files()
    {
        for (int i = 0; i < 20; i++) _tmp.Dir($@"hollow\{i}\deeper");
        Assert.ThrowsAny<OperationCanceledException>(() =>
            FileOps.Measure(_tmp.PathOf("hollow"), TimeSpan.Zero, new CancellationToken(true)));
    }

    // ---- guards: pure checks, nothing is deleted here ----

    public static TheoryData<string> Untouchable()
    {
        string user = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return new TheoryData<string>
        {
            @"C:\", "C:",
            user,
            Path.GetDirectoryName(user)!,
            Path.Combine(user, "Downloads"),
            Path.Combine(user, "AppData"),
            Path.Combine(user, "AppData", "LocalLow"),
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles) + "\\",
            Environment.GetFolderPath(Environment.SpecialFolder.Windows).ToLowerInvariant(),
        };
    }

    [Theory, MemberData(nameof(Untouchable))]
    public void Guard_refuses_roots_and_standard_folders(string path)
    {
        Assert.False(FileOps.Guard(path));
        Assert.False(FileOps.CanSendManually(path, out _));
    }

    public static TheoryData<string> ForbiddenByHand() => new()
    {
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Temp"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "SomeApp"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "SomeApp"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Microsoft", "x"),
        Path.Combine(Asphodel.Root, "x"),
        @"C:\pagefile.sys", @"C:\$Recycle.Bin\x", @"C:\System Volume Information",
    };

    [Theory, MemberData(nameof(ForbiddenByHand))]
    public void Manual_pick_has_a_stricter_check(string path)
    {
        Assert.False(FileOps.CanSendManually(path, out var reason));
        Assert.NotEmpty(reason);
    }

    [Theory]
    [InlineData(@"D:\dev\app", @"d:\DEV\app\", true)]
    [InlineData(@"D:\dev\app", @"D:\dev\app\node_modules", true)]
    [InlineData(@"D:\dev\app\node_modules", @"D:\dev\app", true)]
    [InlineData(@"D:\dev\app", @"D:\dev\app2", false)]
    [InlineData(@"D:\dev\a", @"D:\dev\b", false)]
    public void Overlaps_means_same_or_nested(string a, string b, bool expected) =>
        Assert.Equal(expected, FileOps.Overlaps(a, b));

    [Fact]
    public void Manual_pick_allows_an_ordinary_folder() =>
        Assert.True(FileOps.CanSendManually(_tmp.Dir("mine"), out _));
}

using System.Diagnostics;
using System.IO;

namespace Charon.Tests;

/// <summary>A private sandbox in %TEMP%. Tests never touch anything outside it.</summary>
public sealed class TempFolder : IDisposable
{
    public string Root { get; } = Directory.CreateTempSubdirectory("charon-tests-").FullName;

    public string PathOf(string relative) => Path.Combine(Root, relative);

    public string Dir(string relative) => Directory.CreateDirectory(PathOf(relative)).FullName;

    public string File(string relative, int bytes = 10, TimeSpan age = default)
    {
        var p = PathOf(relative);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        System.IO.File.WriteAllBytes(p, new byte[bytes]);
        if (age > TimeSpan.Zero) System.IO.File.SetLastWriteTimeUtc(p, DateTime.UtcNow - age);
        return p;
    }

    /// <summary>A junction, unlike a symlink, can be created without admin rights.</summary>
    public string Junction(string relative, string target)
    {
        var link = PathOf(relative);
        Directory.CreateDirectory(Path.GetDirectoryName(link)!);
        using var p = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"")
        {
            CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
        })!;
        p.WaitForExit();
        if (p.ExitCode != 0) throw new IOException("mklink /J failed");
        return link;
    }

    public void Dispose()
    {
        try { Remove(Root); } catch { }
    }

    static void Remove(string dir)
    {
        foreach (var d in Directory.GetDirectories(dir))
        {
            if ((System.IO.File.GetAttributes(d) & FileAttributes.ReparsePoint) != 0) Directory.Delete(d, false);
            else Remove(d);
        }
        foreach (var f in Directory.GetFiles(dir))
        {
            System.IO.File.SetAttributes(f, FileAttributes.Normal);
            System.IO.File.Delete(f);
        }
        Directory.Delete(dir, false);
    }
}

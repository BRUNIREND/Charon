using System.IO;
using System.IO.Enumeration;
using System.Runtime.InteropServices;

namespace Charon.Core;

/// <summary>
/// The only place that measures and deletes. Rules:
/// never follow junctions/symlinks, never touch a drive root or a well-known user/system folder itself,
/// files that are in use are skipped, never forced.
/// </summary>
public static class FileOps
{
    static readonly EnumerationOptions Deep = new()
    {
        RecurseSubdirectories = true,
        IgnoreInaccessible = true,
        AttributesToSkip = FileAttributes.ReparsePoint, // include hidden/system, skip links
        ReturnSpecialDirectories = false,
    };

    /// <summary>Same rules as <see cref="Deep"/>, one level at a time.</summary>
    static readonly EnumerationOptions Flat = new()
    {
        IgnoreInaccessible = true,
        AttributesToSkip = FileAttributes.ReparsePoint,
        ReturnSpecialDirectories = false,
    };

    static readonly HashSet<string> Protected = BuildProtected();

    static HashSet<string> BuildProtected()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in Enum.GetValues<Environment.SpecialFolder>())
        {
            try
            {
                var p = Environment.GetFolderPath(f);
                if (!string.IsNullOrEmpty(p)) set.Add(Norm(p));
            }
            catch { }
        }
        var user = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        set.Add(Norm(Path.Combine(user, "Downloads")));
        set.Add(Norm(Path.Combine(user, "AppData")));
        set.Add(Norm(Path.Combine(user, "AppData", "LocalLow")));
        var users = Path.GetDirectoryName(Norm(user));
        if (users != null) set.Add(Norm(users));
        return set;
    }

    static string Norm(string p) => Path.GetFullPath(p).TrimEnd('\\', '/');

    public static bool Guard(string path)
    {
        try
        {
            // "C:" without a slash means "current folder on C:", not the drive root
            if (!Path.IsPathFullyQualified(path)) return false;
            var n = Norm(path);
            return n.Length > 3 && !Protected.Contains(n);
        }
        catch { return false; }
    }

    public static bool IsReparse(string p)
    {
        try { return (File.GetAttributes(p) & FileAttributes.ReparsePoint) != 0; }
        catch { return true; } // unknown => treat as unsafe
    }

    /// <summary>
    /// Extra-strict check for things the user picks by hand on the disk map.
    /// Never lets anything go from Windows, Program Files, system files at the drive root, or the meadows themselves.
    /// </summary>
    public static bool CanSendManually(string path, out string reason)
    {
        reason = "";
        string full;
        try { full = Norm(path); }
        catch { reason = "странный путь"; return false; }

        if (!Guard(path)) { reason = "стандартная папка Windows"; return false; }

        var root = Path.GetPathRoot(full) ?? "";
        var name = Path.GetFileName(full);
        string Sp(Environment.SpecialFolder f) { try { return Norm(Environment.GetFolderPath(f)); } catch { return ""; } }

        var forbidden = new (string dir, string why)[]
        {
            (Sp(Environment.SpecialFolder.Windows), "это Windows"),
            (Sp(Environment.SpecialFolder.ProgramFiles), "программы удаляй через «Приложения»"),
            (Sp(Environment.SpecialFolder.ProgramFilesX86), "программы удаляй через «Приложения»"),
            (Norm(Path.Combine(Sp(Environment.SpecialFolder.CommonApplicationData), "Microsoft")), "системные данные Windows"),
            (Norm(Asphodel.Root), "это и есть Асфоделевы луга"),
            (Norm(Path.Combine(root, "System Volume Information")), "служебная папка тома"),
            (Norm(Path.Combine(root, "Recovery")), "раздел восстановления"),
            (Norm(Path.Combine(root, "$Recycle.Bin")), "корзину очищай пунктом «Корзина»"),
            (Norm(Path.Combine(root, "Boot")), "загрузчик Windows"),
        };
        foreach (var (dir, why) in forbidden)
        {
            if (dir.Length <= 3) continue;
            if (full.Equals(dir, StringComparison.OrdinalIgnoreCase) ||
                full.StartsWith(dir + "\\", StringComparison.OrdinalIgnoreCase))
            {
                reason = why;
                return false;
            }
        }

        bool atRoot = string.Equals(Path.GetDirectoryName(full)?.TrimEnd('\\') + "\\", root, StringComparison.OrdinalIgnoreCase);
        if (atRoot && (name.StartsWith('$') || name.EndsWith(".sys", StringComparison.OrdinalIgnoreCase)))
        {
            reason = "системный файл в корне диска";
            return false;
        }
        return true;
    }

    /// <summary>True if the paths are the same or one lies inside the other.</summary>
    public static bool Overlaps(string a, string b)
    {
        try
        {
            a = Norm(a) + "\\";
            b = Norm(b) + "\\";
            return a.StartsWith(b, StringComparison.OrdinalIgnoreCase) || b.StartsWith(a, StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    static bool Old(FileInfo fi, TimeSpan minAge) =>
        minAge <= TimeSpan.Zero || DateTime.UtcNow - fi.LastWriteTimeUtc >= minAge;

    public static (long bytes, int files) Measure(string path, TimeSpan minAge, CancellationToken ct)
    {
        long bytes = 0;
        int files = 0;
        try
        {
            if (File.Exists(path))
            {
                var fi = new FileInfo(path);
                return Old(fi, minAge) ? (fi.Length, 1) : (0, 0);
            }
            if (!Directory.Exists(path) || IsReparse(path)) return (0, 0);

            var now = DateTimeOffset.UtcNow;
            var found = new FileSystemEnumerable<long>(path, (ref FileSystemEntry e) => e.Length, Deep)
            {
                ShouldIncludePredicate = (ref FileSystemEntry e) =>
                    !e.IsDirectory && (minAge <= TimeSpan.Zero || now - e.LastWriteTimeUtc >= minAge),
                // Checked per folder: Windows Update cache has long runs of folders without a single file.
                ShouldRecursePredicate = (ref FileSystemEntry e) => { ct.ThrowIfCancellationRequested(); return true; },
            };
            foreach (var length in found)
            {
                ct.ThrowIfCancellationRequested();
                bytes += length;
                files++;
            }
        }
        catch (OperationCanceledException) { throw; }
        catch { }
        return (bytes, files);
    }

    /// <summary>
    /// Deletes for good and returns bytes freed. Folders and files are processed in parallel:
    /// NTFS spends most of the time per file, so one thread is several times slower.
    /// </summary>
    public static long Delete(string path, TimeSpan minAge, bool keepRoot, CancellationToken ct)
    {
        if (!Guard(path)) return 0;
        long freed = 0;
        var parallel = new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = Environment.ProcessorCount };

        bool DeleteFile(FileInfo fi)
        {
            try
            {
                if (!Old(fi, minAge)) return false;
                long len = fi.Length;
                if (!TryDeleteFile(fi)) return false;
                Interlocked.Add(ref freed, len);
                return true;
            }
            catch { return false; }
        }

        // Returns true if the folder is gone. Links are never enumerated, so they stay and keep their folder alive.
        bool DeleteFolder(DirectoryInfo dir, bool removeSelf)
        {
            ct.ThrowIfCancellationRequested();
            var files = new List<FileInfo>();
            var folders = new List<DirectoryInfo>();
            try
            {
                foreach (var e in dir.EnumerateFileSystemInfos("*", Flat))
                {
                    if (e is DirectoryInfo d) folders.Add(d);
                    else if (e is FileInfo f) files.Add(f);
                }
            }
            catch { return false; }

            int left = 0;
            Parallel.ForEach(folders, parallel, d => { if (!DeleteFolder(d, true)) Interlocked.Increment(ref left); });
            Parallel.ForEach(files, parallel, f => { if (!DeleteFile(f)) Interlocked.Increment(ref left); });
            if (!removeSelf || left > 0) return false;

            try { dir.Delete(false); return true; } // non-recursive: fails if anything is still inside
            catch { return false; }
        }

        try
        {
            if (File.Exists(path)) DeleteFile(new FileInfo(path));
            else if (Directory.Exists(path) && !IsReparse(path)) DeleteFolder(new DirectoryInfo(path), !keepRoot);
        }
        catch (Exception) when (ct.IsCancellationRequested) { throw new OperationCanceledException(ct); }
        catch { }
        return freed;
    }

    static bool TryDeleteFile(FileInfo fi)
    {
        try
        {
            if (fi.IsReadOnly) fi.IsReadOnly = false;
            fi.Delete();
            return true;
        }
        catch { return false; } // in use or no rights: skip
    }

    // ---- Recycle Bin ----

    [StructLayout(LayoutKind.Sequential)]
    struct SHQUERYRBINFO
    {
        public int cbSize;
        public long i64Size;
        public long i64NumItems;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern int SHQueryRecycleBin(string? pszRootPath, ref SHQUERYRBINFO pSHQueryRBInfo);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern int SHEmptyRecycleBin(IntPtr hwnd, string? pszRootPath, uint dwFlags);

    public static (long bytes, int items) QueryRecycleBin()
    {
        try
        {
            var info = new SHQUERYRBINFO { cbSize = Marshal.SizeOf<SHQUERYRBINFO>() };
            if (SHQueryRecycleBin(null, ref info) == 0)
                return (info.i64Size, (int)Math.Min(int.MaxValue, info.i64NumItems));
        }
        catch { }
        return (0, 0);
    }

    public static void EmptyRecycleBin()
    {
        const uint noConfirm = 1, noProgress = 2, noSound = 4;
        try { SHEmptyRecycleBin(IntPtr.Zero, null, noConfirm | noProgress | noSound); }
        catch { }
    }
}

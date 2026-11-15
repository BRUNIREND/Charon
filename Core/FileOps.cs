using System.IO;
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

        if (!Guard(full)) { reason = "стандартная папка Windows"; return false; }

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

            foreach (var fi in new DirectoryInfo(path).EnumerateFiles("*", Deep))
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    if (!Old(fi, minAge)) continue;
                    bytes += fi.Length;
                    files++;
                }
                catch { }
            }
        }
        catch (OperationCanceledException) { throw; }
        catch { }
        return (bytes, files);
    }

    public static long Delete(string path, TimeSpan minAge, bool keepRoot, CancellationToken ct)
    {
        long freed = 0;
        if (!Guard(path)) return 0;
        try
        {
            if (File.Exists(path))
            {
                var fi = new FileInfo(path);
                if (Old(fi, minAge))
                {
                    long len = fi.Length;
                    if (TryDeleteFile(fi)) freed += len;
                }
                return freed;
            }
            if (!Directory.Exists(path) || IsReparse(path)) return 0;

            var root = new DirectoryInfo(path);
            foreach (var fi in root.EnumerateFiles("*", Deep))
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    if (!Old(fi, minAge)) continue;
                    long len = fi.Length;
                    if (TryDeleteFile(fi)) freed += len;
                }
                catch { }
            }

            // Remove now-empty subfolders, deepest first. Links were never enumerated, so they stay.
            var dirs = root.EnumerateDirectories("*", Deep)
                .Select(d => d.FullName)
                .OrderByDescending(d => d.Length)
                .ToList();
            foreach (var d in dirs)
            {
                try { if (!Directory.EnumerateFileSystemEntries(d).Any()) Directory.Delete(d, false); }
                catch { }
            }

            if (!keepRoot)
            {
                try { if (!Directory.EnumerateFileSystemEntries(path).Any()) Directory.Delete(path, false); }
                catch { }
            }
        }
        catch (OperationCanceledException) { throw; }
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

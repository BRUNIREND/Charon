using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Charon.Core;

public sealed class AsphodelEntry
{
    public string Original { get; set; } = "";
    /// <summary>Name inside the batch folder.</summary>
    public string Stored { get; set; } = "";
    public bool IsDir { get; set; }
    public long Bytes { get; set; }
}

public sealed class AsphodelBatch
{
    public string Id { get; set; } = "";
    public DateTime CreatedUtc { get; set; }
    public string Title { get; set; } = "";
    public List<AsphodelEntry> Entries { get; set; } = new();

    [JsonIgnore] public string Dir { get; set; } = "";
    [JsonIgnore] public long Bytes => Entries.Sum(e => e.Bytes);
    [JsonIgnore] public DateTime ExpiresUtc => CreatedUtc + Asphodel.Keep;
}

/// <summary>
/// The Asphodel Meadows: where souls wait before the river Lethe.
/// "Review" items are moved here (a fast rename on the same volume) and kept for <see cref="Keep"/>;
/// they can be restored to their original place. After that they are ferried to Lethe — deleted for good.
/// </summary>
public static class Asphodel
{
    public static readonly TimeSpan Keep = TimeSpan.FromDays(7);
    const string ManifestName = "manifest.json";
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    static readonly object Gate = new();

    public static string Root => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Charon", "Asphodel");

    /// <summary>Moving is only instant (and only possible as a rename) on the same volume.</summary>
    public static bool SameVolume(string path)
    {
        try
        {
            return string.Equals(Path.GetPathRoot(Path.GetFullPath(path)), Path.GetPathRoot(Root),
                StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    public static AsphodelBatch BeginBatch(string title)
    {
        var id = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff");
        var dir = Path.Combine(Root, id);
        Directory.CreateDirectory(dir);
        var b = new AsphodelBatch { Id = id, CreatedUtc = DateTime.UtcNow, Title = title, Dir = dir };
        Save(b);
        return b;
    }

    /// <summary>Moves a file or folder into the batch. Returns bytes moved, 0 if nothing there, -1 if it could not be moved.
    /// <paramref name="knownBytes"/> skips measuring: then the move is a plain rename, instant for any size.</summary>
    public static long Bury(AsphodelBatch b, string path, long? knownBytes = null)
    {
        if (!FileOps.Guard(path)) return -1;
        try
        {
            var full = Path.GetFullPath(path).TrimEnd('\\');
            bool isDir = Directory.Exists(full);
            if (!isDir && !File.Exists(full)) return 0;
            if (FileOps.IsReparse(full)) return -1;

            long bytes = knownBytes ?? FileOps.Measure(full, TimeSpan.Zero, CancellationToken.None).bytes;
            string stored;
            lock (Gate) stored = $"{b.Entries.Count:D4}_{Path.GetFileName(full)}";
            var dest = Path.Combine(b.Dir, stored);

            if (isDir) Directory.Move(full, dest);
            else File.Move(full, dest);

            lock (Gate)
            {
                b.Entries.Add(new AsphodelEntry { Original = full, Stored = stored, IsDir = isDir, Bytes = bytes });
                Save(b);
            }
            return bytes;
        }
        catch { return -1; } // in use, no rights...
    }

    public static List<AsphodelBatch> List()
    {
        var res = new List<AsphodelBatch>();
        if (!Directory.Exists(Root)) return res;
        foreach (var d in Directory.GetDirectories(Root))
        {
            try
            {
                var manifest = Path.Combine(d, ManifestName);
                if (!File.Exists(manifest)) continue;
                var b = JsonSerializer.Deserialize<AsphodelBatch>(File.ReadAllText(manifest), Json);
                if (b == null) continue;
                b.Dir = d;
                if (b.Entries.Count == 0) { RemoveBatchFolder(b); continue; }
                res.Add(b);
            }
            catch { }
        }
        return res.OrderByDescending(b => b.CreatedUtc).ToList();
    }

    public static bool Restore(AsphodelBatch b, AsphodelEntry e, out string? error)
    {
        error = null;
        var src = Path.Combine(b.Dir, e.Stored);
        try
        {
            if (Directory.Exists(e.Original) || File.Exists(e.Original))
            {
                error = $"на старом месте уже что-то есть: {e.Original}";
                return false;
            }
            if (!Directory.Exists(src) && !File.Exists(src))
            {
                error = "на лугах этого уже нет";
                Forget(b, e);
                return false;
            }
            var parent = Path.GetDirectoryName(e.Original);
            if (parent != null) Directory.CreateDirectory(parent);
            if (e.IsDir) Directory.Move(src, e.Original);
            else File.Move(src, e.Original);
            Forget(b, e);
            return true;
        }
        catch (Exception ex)
        {
            error = $"{e.Original}: {ex.Message}";
            return false;
        }
    }

    /// <summary>Ferries a batch to Lethe: permanent deletion. Returns bytes freed.</summary>
    public static long Purge(AsphodelBatch b)
    {
        long freed = 0;
        foreach (var e in b.Entries.ToList())
        {
            var p = Path.Combine(b.Dir, e.Stored);
            freed += FileOps.Delete(p, TimeSpan.Zero, keepRoot: false, CancellationToken.None);
            if (!Directory.Exists(p) && !File.Exists(p)) Forget(b, e);
        }
        return freed;
    }

    public static long PurgeExpired()
    {
        long freed = 0;
        foreach (var b in List().Where(b => b.ExpiresUtc <= DateTime.UtcNow))
            freed += Purge(b);
        return freed;
    }

    static void Forget(AsphodelBatch b, AsphodelEntry e)
    {
        lock (Gate)
        {
            b.Entries.Remove(e);
            if (b.Entries.Count == 0) RemoveBatchFolder(b);
            else Save(b);
        }
    }

    static void Save(AsphodelBatch b) =>
        File.WriteAllText(Path.Combine(b.Dir, ManifestName), JsonSerializer.Serialize(b, Json));

    static void RemoveBatchFolder(AsphodelBatch b)
    {
        try
        {
            var m = Path.Combine(b.Dir, ManifestName);
            if (File.Exists(m)) File.Delete(m);
            if (!Directory.EnumerateFileSystemEntries(b.Dir).Any()) Directory.Delete(b.Dir, false);
        }
        catch { }
    }
}

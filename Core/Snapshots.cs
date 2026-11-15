using System.IO;
using System.IO.Compression;
using System.Text;

namespace Charon.Core;

public sealed class Snapshot
{
    public DateTime TakenUtc { get; init; }
    public Dictionary<string, long> Sizes { get; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed record Change(string Path, long Delta, long Now);

/// <summary>
/// Remembers folder sizes after every map scan, so the next scan can answer
/// "where did my space go since last time?". Only folders ≥ 10 MB down to depth 6 are kept.
/// </summary>
public static class Snapshots
{
    const long MinSize = 10L << 20;
    const int MaxDepth = 6;
    const int KeepPerDrive = 12;

    static string Dir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Charon", "Snapshots");

    static string DriveKey(string root) => root.TrimEnd('\\').TrimEnd(':').ToUpperInvariant();

    /// <summary>Folder path → size, for the current tree, with the same limits as stored snapshots.</summary>
    public static Dictionary<string, long> Flatten(DNode root)
    {
        var map = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        var stack = new Stack<(DNode node, string path, int depth)>();
        stack.Push((root, root.Name, 0));
        while (stack.Count > 0)
        {
            var (n, path, depth) = stack.Pop();
            map[path] = n.Size;
            if (depth >= MaxDepth || n.Children == null) continue;
            foreach (var c in n.Children)
                if (c.IsDir && c.Size >= MinSize)
                    stack.Push((c, Path.Combine(path, c.Name), depth + 1));
        }
        return map;
    }

    /// <summary>The snapshot to compare with: the newest one older than 10 minutes, else the newest one.</summary>
    public static Snapshot? LoadBaseline(string driveRoot)
    {
        try
        {
            if (!Directory.Exists(Dir)) return null;
            var files = Directory.GetFiles(Dir, DriveKey(driveRoot) + "-*.tsv.gz").OrderByDescending(f => f).ToList();
            if (files.Count == 0) return null;
            var cutoff = DateTime.UtcNow.AddMinutes(-10);
            foreach (var f in files)
            {
                var s = Load(f);
                if (s != null && s.TakenUtc <= cutoff) return s;
            }
            return Load(files[0]);
        }
        catch { return null; }
    }

    public static void Save(ScanResult res)
    {
        try
        {
            Directory.CreateDirectory(Dir);
            var key = DriveKey(res.Root.Name);
            var now = DateTime.UtcNow;
            var file = Path.Combine(Dir, $"{key}-{now:yyyyMMddHHmmss}.tsv.gz");
            using (var fs = File.Create(file))
            using (var gz = new GZipStream(fs, CompressionLevel.Fastest))
            using (var w = new StreamWriter(gz, new UTF8Encoding(false)))
            {
                w.WriteLine("#" + now.ToString("o"));
                foreach (var (path, size) in Flatten(res.Root))
                    w.WriteLine($"{size}\t{path}");
            }
            foreach (var old in Directory.GetFiles(Dir, key + "-*.tsv.gz").OrderByDescending(f => f).Skip(KeepPerDrive))
                File.Delete(old);
        }
        catch { /* history is nice to have, never worth a crash */ }
    }

    static Snapshot? Load(string file)
    {
        try
        {
            using var fs = File.OpenRead(file);
            using var gz = new GZipStream(fs, CompressionMode.Decompress);
            using var r = new StreamReader(gz, Encoding.UTF8);
            var head = r.ReadLine();
            if (head == null || !head.StartsWith('#')) return null;
            var snap = new Snapshot { TakenUtc = DateTime.Parse(head[1..], null, System.Globalization.DateTimeStyles.RoundtripKind) };
            string? line;
            while ((line = r.ReadLine()) != null)
            {
                int tab = line.IndexOf('\t');
                if (tab > 0 && long.TryParse(line.AsSpan(0, tab), out var size))
                    snap.Sizes[line[(tab + 1)..]] = size;
            }
            return snap;
        }
        catch { return null; }
    }

    /// <summary>
    /// Biggest changes, keeping only the most specific folder responsible for each one:
    /// if "Docker\wsl" explains 80%+ of the growth of "Docker", only "Docker\wsl" is shown.
    /// </summary>
    public static List<Change> Diff(Snapshot baseline, Dictionary<string, long> now, long minDelta = 100L << 20, int take = 40)
    {
        var keys = new HashSet<string>(baseline.Sizes.Keys, StringComparer.OrdinalIgnoreCase);
        keys.UnionWith(now.Keys);

        var delta = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        foreach (var k in keys)
        {
            now.TryGetValue(k, out var a);
            baseline.Sizes.TryGetValue(k, out var b);
            if (a != b) delta[k] = a - b;
        }

        var children = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var k in delta.Keys)
        {
            var parent = Path.GetDirectoryName(k);
            if (parent == null) continue;
            if (!children.TryGetValue(parent, out var list)) children[parent] = list = new List<string>();
            list.Add(k);
        }

        var result = new List<Change>();
        foreach (var (k, d) in delta)
        {
            if (Math.Abs(d) < minDelta) continue;
            bool explainedByChild = children.TryGetValue(k, out var kids) &&
                kids.Any(c => Math.Sign(delta[c]) == Math.Sign(d) && Math.Abs(delta[c]) >= Math.Abs(d) * 0.8);
            if (explainedByChild) continue;
            now.TryGetValue(k, out var cur);
            result.Add(new Change(k, d, cur));
        }
        return result.OrderByDescending(c => Math.Abs(c.Delta)).Take(take).ToList();
    }
}

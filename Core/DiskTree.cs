using System.IO;
using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace Charon.Core;

/// <summary>One folder or file in the disk map.</summary>
public sealed class DNode
{
    public string Name = "";
    public DNode? Parent;
    public List<DNode>? Children;
    public long Size;
    public long Files;
    public bool IsDir;
    /// <summary>"N small files" bucket: many tiny files of one folder merged into one node to save memory.</summary>
    public bool IsAggregate;
    public string Ext = "";
    internal long SmallBytes;
    internal int SmallCount;

    public string FullPath
    {
        get
        {
            var parts = new List<string>();
            for (var n = IsAggregate ? Parent : this; n != null; n = n.Parent) parts.Add(n.Name);
            parts.Reverse();
            return parts.Count == 0 ? "" : Path.Combine(parts.ToArray());
        }
    }
}

public sealed class ExtStat
{
    public long Bytes;
    public long Count;
}

public sealed class ScanResult
{
    public required DNode Root { get; init; }
    public required Dictionary<string, ExtStat> Exts { get; init; }
    public long TotalFiles { get; init; }
    public TimeSpan Elapsed { get; init; }
    public required string Mode { get; init; }
}

public static class DiskTree
{
    /// <summary>Files smaller than this are merged into one bucket per folder.</summary>
    public const long SmallFile = 512 * 1024;

    public static string ExtOf(string name)
    {
        int i = name.LastIndexOf('.');
        return i <= 0 || i == name.Length - 1 ? "" : name.Substring(i).ToLowerInvariant();
    }

    public static void AddFile(DNode dir, string name, string ext, long size)
    {
        if (size >= SmallFile)
            (dir.Children ??= new List<DNode>()).Add(new DNode { Name = name, Ext = ext, Size = size, Files = 1, Parent = dir });
        else
        {
            dir.SmallBytes += size;
            dir.SmallCount++;
        }
    }

    public static void AddExt(Dictionary<string, ExtStat> d, string ext, long size)
    {
        if (!d.TryGetValue(ext, out var s)) d[ext] = s = new ExtStat();
        s.Bytes += size;
        s.Count++;
    }

    /// <summary>Adds small-file buckets, sums sizes bottom-up, sorts children by size.</summary>
    public static void Complete(DNode root)
    {
        var stack = new Stack<(DNode node, bool done)>();
        stack.Push((root, false));
        while (stack.Count > 0)
        {
            var (n, done) = stack.Pop();
            if (!done)
            {
                if (n.SmallCount > 0)
                    (n.Children ??= new List<DNode>()).Add(new DNode
                    {
                        Name = $"‹{n.SmallCount:N0} мелких файлов›",
                        Size = n.SmallBytes, Files = n.SmallCount, IsAggregate = true, Parent = n,
                    });
                stack.Push((n, true));
                if (n.Children != null)
                    foreach (var c in n.Children)
                        if (c.IsDir) stack.Push((c, false));
            }
            else
            {
                long s = 0, f = 0;
                if (n.Children != null)
                {
                    foreach (var c in n.Children) { s += c.Size; f += c.Files; }
                    n.Children.Sort((a, b) => b.Size.CompareTo(a.Size));
                }
                n.Size = s;
                n.Files = f;
            }
        }
    }
}

/// <summary>Fallback scanner without admin rights: parallel directory walk.</summary>
public static class FsScanner
{
    static readonly EnumerationOptions Opts = new()
    {
        IgnoreInaccessible = true,
        AttributesToSkip = 0,
        RecurseSubdirectories = false,
        ReturnSpecialDirectories = false,
    };

    public static ScanResult Scan(string rootPath, StrongBox<long> counter, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var root = new DNode { Name = rootPath, IsDir = true };
        var exts = new Dictionary<string, ExtStat>();
        var extLock = new object();
        long files = 0;

        void Walk(DNode node, string path, int depth)
        {
            ct.ThrowIfCancellationRequested();
            var subs = new List<(DNode node, string path)>();
            var local = new Dictionary<string, ExtStat>();
            try
            {
                foreach (var fsi in new DirectoryInfo(path).EnumerateFileSystemInfos("*", Opts))
                {
                    try
                    {
                        var attr = fsi.Attributes;
                        if ((attr & FileAttributes.ReparsePoint) != 0) continue;
                        if ((attr & FileAttributes.Directory) != 0)
                        {
                            var c = new DNode { Name = fsi.Name, IsDir = true, Parent = node };
                            (node.Children ??= new List<DNode>()).Add(c);
                            subs.Add((c, fsi.FullName));
                        }
                        else
                        {
                            long len = ((FileInfo)fsi).Length;
                            var ext = DiskTree.ExtOf(fsi.Name);
                            DiskTree.AddExt(local, ext, len);
                            DiskTree.AddFile(node, fsi.Name, ext, len);
                            long now = Interlocked.Increment(ref files);
                            if ((now & 1023) == 0) counter.Value = now;
                        }
                    }
                    catch { }
                }
            }
            catch { }

            if (local.Count > 0)
                lock (extLock)
                    foreach (var (k, v) in local)
                    {
                        if (!exts.TryGetValue(k, out var s)) exts[k] = s = new ExtStat();
                        s.Bytes += v.Bytes;
                        s.Count += v.Count;
                    }

            if (depth < 4 && subs.Count > 1)
                Parallel.ForEach(subs, new ParallelOptions { CancellationToken = ct }, s => Walk(s.node, s.path, depth + 1));
            else
                foreach (var s in subs) Walk(s.node, s.path, depth + 1);
        }

        Walk(root, rootPath, 0);
        DiskTree.Complete(root);
        counter.Value = files;
        return new ScanResult { Root = root, Exts = exts, TotalFiles = files, Elapsed = sw.Elapsed, Mode = "FS" };
    }
}

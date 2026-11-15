using System.IO;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Charon.Core;

/// <summary>
/// WizTree-style scan: reads the NTFS Master File Table straight from the volume
/// instead of walking folders. Needs admin rights. Read-only: the volume is opened for reading only.
/// </summary>
public static class MftScanner
{
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern SafeFileHandle CreateFile(string lpFileName, uint dwDesiredAccess, uint dwShareMode,
        IntPtr lpSecurityAttributes, uint dwCreationDisposition, uint dwFlagsAndAttributes, IntPtr hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool SetFilePointerEx(SafeFileHandle hFile, long liDistanceToMove, out long lpNewFilePointer, uint dwMoveMethod);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool ReadFile(SafeFileHandle hFile, byte[] lpBuffer, int nNumberOfBytesToRead, out int lpNumberOfBytesRead, IntPtr lpOverlapped);

    const uint GenericRead = 0x80000000;
    const uint ShareReadWrite = 0x1 | 0x2;
    const uint OpenExisting = 3;
    const int RootRecord = 5;
    const long RefMask = 0xFFFFFFFFFFFFL; // low 48 bits = record number

    // flags[] bits
    const byte InUse = 1, IsDirFlag = 2, DosName = 4;

    static void ReadAt(SafeFileHandle h, long offset, byte[] buf, int count)
    {
        if (!SetFilePointerEx(h, offset, out _, 0))
            throw new IOException($"Seek failed ({Marshal.GetLastWin32Error()})");
        if (!ReadFile(h, buf, count, out int read, IntPtr.Zero))
            throw new IOException($"Read failed ({Marshal.GetLastWin32Error()})");
        if (read < count) Array.Clear(buf, read, count - read);
    }

    public static ScanResult Scan(string driveRoot, StrongBox<long> counter, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        string letter = driveRoot.TrimEnd('\\').TrimEnd(':');

        using var h = CreateFile($@"\\.\{letter}:", GenericRead, ShareReadWrite, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
        if (h.IsInvalid) throw new UnauthorizedAccessException($"нет доступа к тому (код {Marshal.GetLastWin32Error()})");

        // ---- boot sector ----
        var boot = new byte[4096];
        ReadAt(h, 0, boot, boot.Length);
        if (Encoding.ASCII.GetString(boot, 3, 4) != "NTFS") throw new NotSupportedException("том не NTFS");
        int bytesPerSector = BitConverter.ToUInt16(boot, 0x0B);
        int spcRaw = boot[0x0D];
        int sectorsPerCluster = spcRaw <= 0x80 ? spcRaw : 1 << (256 - spcRaw);
        long cluster = (long)bytesPerSector * sectorsPerCluster;
        long mftLcn = BitConverter.ToInt64(boot, 0x30);
        sbyte cpr = unchecked((sbyte)boot[0x40]);
        int recSize = cpr > 0 ? (int)(cpr * cluster) : 1 << -cpr;
        if (cluster <= 0 || recSize < 512) throw new InvalidDataException("странная геометрия тома");

        // ---- $MFT record 0: where is the MFT itself ----
        int firstLen = (int)Math.Max(cluster, recSize);
        var first = new byte[firstLen];
        ReadAt(h, mftLcn * cluster, first, firstLen);
        if (!Fixup(first, 0, recSize)) throw new InvalidDataException("не читается запись $MFT");
        var (runs, mftBytes) = FindMftData(first, recSize);
        long total = mftBytes / recSize;
        if (total <= RootRecord || total > int.MaxValue) throw new InvalidDataException("странный размер MFT");
        int n = (int)total;

        var parent = new int[n];
        var size = new long[n];
        var name = new string?[n];
        var flags = new byte[n];
        Array.Fill(parent, -1);

        // ---- read the whole MFT, run by run, in 16 MB chunks ----
        int recsPerChunk = Math.Max(1, (int)((16L << 20) / recSize));
        var buf = new byte[recsPerChunk * recSize];
        long idx = 0;
        foreach (var (lcn, len) in runs)
        {
            long runBytes = len * cluster;
            long pos = 0;
            while (pos < runBytes && idx < n)
            {
                ct.ThrowIfCancellationRequested();
                int chunk = (int)Math.Min(buf.Length, runBytes - pos);
                int count = chunk / recSize;
                if (lcn < 0) { idx += count; pos += chunk; continue; } // sparse run
                ReadAt(h, lcn * cluster + pos, buf, chunk);
                for (int r = 0; r < count && idx < n; r++, idx++)
                    ParseRecord(buf, r * recSize, recSize, (int)idx, parent, size, name, flags);
                pos += chunk;
                counter.Value = idx;
            }
        }

        // ---- build the tree ----
        var nodes = new DNode?[n];
        var root = new DNode { Name = letter + ":\\", IsDir = true };
        for (int i = 0; i < n; i++)
            if ((flags[i] & (InUse | IsDirFlag)) == (InUse | IsDirFlag) && name[i] != null && i != RootRecord)
                nodes[i] = new DNode { Name = name[i]!, IsDir = true };
        nodes[RootRecord] = root;

        for (int i = 0; i < n; i++)
        {
            var node = nodes[i];
            if (node == null || i == RootRecord) continue;
            int pi = parent[i];
            var pn = (uint)pi < (uint)n ? nodes[pi] : null;
            if (pn == null || pn == node) continue; // orphan: parent folder is gone
            node.Parent = pn;
            (pn.Children ??= new List<DNode>()).Add(node);
        }

        var exts = new Dictionary<string, ExtStat>();
        long files = 0;
        for (int i = 0; i < n; i++)
        {
            if ((flags[i] & (InUse | IsDirFlag)) != InUse || name[i] == null) continue;
            int pi = parent[i];
            var pn = (uint)pi < (uint)n ? nodes[pi] : null;
            if (pn == null) continue;
            var nm = name[i]!;
            var ext = DiskTree.ExtOf(nm);
            DiskTree.AddExt(exts, ext, size[i]);
            DiskTree.AddFile(pn, nm, ext, size[i]);
            files++;
        }

        DiskTree.Complete(root);
        counter.Value = files;
        return new ScanResult { Root = root, Exts = exts, TotalFiles = files, Elapsed = sw.Elapsed, Mode = "MFT" };
    }

    static void ParseRecord(byte[] b, int off, int recSize, int idx, int[] parent, long[] size, string?[] name, byte[] flags)
    {
        if (b[off] != 'F' || b[off + 1] != 'I' || b[off + 2] != 'L' || b[off + 3] != 'E') return;
        if (!Fixup(b, off, recSize)) return;

        int recFlags = BitConverter.ToUInt16(b, off + 0x16);
        if ((recFlags & 1) == 0) return; // not in use

        long baseRef = BitConverter.ToInt64(b, off + 0x20) & RefMask;
        int t = baseRef != 0 ? (int)baseRef : idx; // extension records belong to their base record
        if ((uint)t >= (uint)parent.Length) return;
        if (baseRef == 0)
        {
            flags[t] |= InUse;
            if ((recFlags & 2) != 0) flags[t] |= IsDirFlag;
        }

        int p = off + BitConverter.ToUInt16(b, off + 0x14);
        int end = off + recSize;
        while (p + 16 <= end)
        {
            uint type = BitConverter.ToUInt32(b, p);
            if (type == 0xFFFFFFFF) break;
            int len = (int)BitConverter.ToUInt32(b, p + 4);
            if (len <= 0 || p + len > end) break;
            byte nonResident = b[p + 8];
            byte attrNameLen = b[p + 9];

            if (type == 0x30 && nonResident == 0) // $FILE_NAME
            {
                int v = p + BitConverter.ToUInt16(b, p + 0x14);
                if (v + 0x42 <= end)
                {
                    bool haveGoodName = name[t] != null && (flags[t] & DosName) == 0;
                    if (!haveGoodName)
                    {
                        int nl = b[v + 0x40];
                        byte ns = b[v + 0x41]; // 2 = DOS 8.3 short name
                        if (v + 0x42 + nl * 2 <= end)
                        {
                            name[t] = Encoding.Unicode.GetString(b, v + 0x42, nl * 2);
                            parent[t] = (int)(BitConverter.ToInt64(b, v) & RefMask);
                            if (ns == 2) flags[t] |= DosName;
                            else flags[t] = (byte)(flags[t] & ~DosName);
                        }
                    }
                }
            }
            else if (type == 0x80 && attrNameLen == 0) // unnamed $DATA = file contents
            {
                if (nonResident == 0) size[t] = BitConverter.ToUInt32(b, p + 0x10);
                else if (BitConverter.ToInt64(b, p + 0x10) == 0) size[t] = BitConverter.ToInt64(b, p + 0x30);
            }
            p += len;
        }
    }

    /// <summary>NTFS "update sequence" fixup: restores the last 2 bytes of every 512-byte block.</summary>
    static bool Fixup(byte[] b, int off, int recSize)
    {
        int usaOff = BitConverter.ToUInt16(b, off + 4);
        int usaCount = BitConverter.ToUInt16(b, off + 6);
        if (usaOff == 0 || usaCount < 2 || usaOff + usaCount * 2 > recSize) return false;
        byte u0 = b[off + usaOff], u1 = b[off + usaOff + 1];
        for (int i = 1; i < usaCount; i++)
        {
            int pos = off + i * 512 - 2;
            if (pos + 1 >= off + recSize) break;
            if (b[pos] != u0 || b[pos + 1] != u1) return false;
            b[pos] = b[off + usaOff + 2 * i];
            b[pos + 1] = b[off + usaOff + 2 * i + 1];
        }
        return true;
    }

    static (List<(long lcn, long len)> runs, long dataSize) FindMftData(byte[] b, int recSize)
    {
        int p = BitConverter.ToUInt16(b, 0x14);
        while (p + 16 <= recSize)
        {
            uint type = BitConverter.ToUInt32(b, p);
            if (type == 0xFFFFFFFF) break;
            int len = (int)BitConverter.ToUInt32(b, p + 4);
            if (len <= 0 || p + len > recSize) break;
            if (type == 0x80 && b[p + 8] != 0 && b[p + 9] == 0)
            {
                long dataSize = BitConverter.ToInt64(b, p + 0x30);
                int runOff = p + BitConverter.ToUInt16(b, p + 0x20);
                return (ParseRuns(b, runOff, p + len), dataSize);
            }
            p += len;
        }
        throw new InvalidDataException("не найден $DATA у $MFT");
    }

    static List<(long lcn, long len)> ParseRuns(byte[] b, int p, int end)
    {
        var runs = new List<(long, long)>();
        long lcn = 0;
        while (p < end && b[p] != 0)
        {
            int hdr = b[p++];
            int lenSize = hdr & 0xF, offSize = hdr >> 4;
            if (lenSize == 0 || p + lenSize + offSize > end) break;

            long len = 0;
            for (int i = 0; i < lenSize; i++) len |= (long)b[p + i] << (8 * i);
            p += lenSize;

            if (offSize == 0) { runs.Add((-1, len)); continue; } // sparse

            long delta = 0;
            for (int i = 0; i < offSize; i++) delta |= (long)b[p + i] << (8 * i);
            if ((b[p + offSize - 1] & 0x80) != 0)
                for (int i = offSize; i < 8; i++) delta |= 0xFFL << (8 * i);
            p += offSize;

            lcn += delta;
            runs.Add((lcn, len));
        }
        return runs;
    }
}

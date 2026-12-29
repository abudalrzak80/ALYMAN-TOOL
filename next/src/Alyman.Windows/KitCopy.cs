using System.Buffers;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Alyman.Core;
using Alyman.Core.Pc;

namespace Alyman.Windows;

/// <summary>A file found under a folder.</summary>
/// <param name="Rel">Its path from that folder.</param>
internal sealed record FoundFile(string Path, string Rel, long Bytes);

/// <summary>What lies under a folder.</summary>
/// <param name="Cloud">Files that are only in the cloud (OneDrive): opening one would download it.</param>
/// <param name="Denied">Folders that could not be looked into.</param>
internal sealed record FolderLook(IReadOnlyList<FoundFile> Files, int Cloud, IReadOnlyList<string> Denied)
{
    public long Bytes => Files.Sum(f => f.Bytes);
}

/// <summary>
/// Copies for the shop kit. After a format the kit is all there is, so a copy only counts when what lies on the drive
/// was read back and is the same: read from the drive itself, not from what Windows still has of it in memory.
/// </summary>
internal static class KitCopy
{
    private const int Block = 1 << 20;

    /// <summary>FILE_FLAG_NO_BUFFERING: the file cache is left out.</summary>
    private const FileOptions FromTheDrive = (FileOptions)0x20000000;

    // Offline | RecallOnOpen | RecallOnDataAccess: not on this disk
    private const FileAttributes NotHere = FileAttributes.Offline | (FileAttributes)0x00040000 | (FileAttributes)0x00400000;

    /// <summary>Copies one file and gives the fingerprint of what was read. A file another program has open is read all the same when it allows that.</summary>
    public static KitFile Copy(string from, string to, string name, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        byte[] buffer = ArrayPool<byte>.Shared.Rent(Block);
        long total = 0;
        bool whole = false;
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        try
        {
            using (var src = new FileStream(from, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.SequentialScan))
            using (var dst = new FileStream(to, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1))
            {
                try
                {
                    for (int n; (n = src.Read(buffer, 0, Block)) > 0; total += n)
                    {
                        ct.ThrowIfCancellationRequested();
                        sha.AppendData(buffer, 0, n);
                        dst.Write(buffer, 0, n);
                    }
                    whole = true;
                }
                finally { if (!whole) { dst.Dispose(); File.Delete(to); } }      // half a file is worse than none
            }
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
        try { File.SetLastWriteTimeUtc(to, File.GetLastWriteTimeUtc(from)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { }      // its date only
        return new KitFile(Convert.ToHexString(sha.GetHashAndReset()), total, name);
    }

    /// <summary>The fingerprint of a file as it lies on the drive.</summary>
    public static (string Sha256, long Bytes) Fingerprint(string path, CancellationToken ct)
    {
        try { return Fingerprint(path, FromTheDrive, ct); }
        catch (Exception e) when (e is IOException or ArgumentException or NotSupportedException && File.Exists(path)) { return Fingerprint(path, FileOptions.None, ct); }      // a drive that cannot do it
    }

    // one for each thread, not a new megabyte for each of thousands of small files
    [ThreadStatic] private static byte[]? _raw;

    private static (string, long) Fingerprint(string path, FileOptions how, CancellationToken ct)
    {
        using var file = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, how);
        long length = RandomAccess.GetLength(file), at = 0;
        // read past the cache, the memory has to begin at a sector: 4096 fits every drive
        byte[] raw = _raw ??= GC.AllocateUninitializedArray<byte>(Block + 4096, pinned: true);
        int start = (int)((4096 - (Marshal.UnsafeAddrOfPinnedArrayElement(raw, 0).ToInt64() & 4095)) & 4095);
        var span = raw.AsSpan(start, Block);
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        while (at < length)
        {
            ct.ThrowIfCancellationRequested();
            int n = RandomAccess.Read(file, span, at);
            if (n == 0) break;
            sha.AppendData(span[..n]);
            at += n;
        }
        return (Convert.ToHexString(sha.GetHashAndReset()), at);
    }

    /// <summary>Has Windows write everything it still holds for a drive ("E:\"). When it may not, unplugging it safely does the same.</summary>
    public static void Flush(string root)
    {
        try
        {
            using var volume = File.OpenHandle(@"\\.\" + root[..2], FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
            RandomAccess.FlushToDisk(volume);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { AppLog.Info("الحقيبة: " + e.Message); }
    }

    /// <summary>
    /// Every file under <paramref name="root"/>. Links are not followed; a OneDrive file that is on this disk counts, one that
    /// is only in the cloud is counted apart; <paramref name="leave"/> are folders left out, with all that is in them.
    /// </summary>
    public static FolderLook Look(string root, IReadOnlyCollection<string>? leave = null, bool deep = true, CancellationToken ct = default)
    {
        var files = new List<FoundFile>();
        var denied = new List<string>();
        int cloud = 0;
        var skip = (leave ?? []).Select(p => Path.TrimEndingDirectorySeparator(Path.GetFullPath(p))).ToHashSet(StringComparer.OrdinalIgnoreCase);
        string start = Path.GetFullPath(root);
        var open = new Stack<DirectoryInfo>([new DirectoryInfo(start)]);
        while (open.TryPop(out var dir))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                foreach (var e in dir.EnumerateFileSystemInfos("*", new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = false }))
                {
                    // a link, or one of Windows' old names ("Documents\My Music"), which nobody may open; OneDrive's folders are neither
                    if (e.Attributes.HasFlag(FileAttributes.ReparsePoint) && (e.Attributes.HasFlag(FileAttributes.System) || e.LinkTarget is not null)) continue;
                    if (e is DirectoryInfo d) { if (deep && !skip.Contains(d.FullName)) open.Push(d); }
                    else if (IsWindowsOwn(e.Name)) continue;
                    else if ((e.Attributes & NotHere) != 0) cloud++;
                    else files.Add(new FoundFile(e.FullName, Path.GetRelativePath(start, e.FullName), ((FileInfo)e).Length));
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { denied.Add(dir.FullName); }
        }
        return new FolderLook(files, cloud, denied);
    }

    /// <summary>Files Windows makes by itself in every folder.</summary>
    private static bool IsWindowsOwn(string name) =>
        name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase) || name.Equals("Thumbs.db", StringComparison.OrdinalIgnoreCase);

    /// <summary>A line now and then while many files go by: how many and how much.</summary>
    internal sealed class Pace(IJobLog log, string what, long all)
    {
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private long _bytes, _next = 10;
        private int _files;

        public void Add(long bytes)
        {
            _files++;
            _bytes += bytes;
            if (_clock.Elapsed.TotalSeconds < _next) return;
            _next = (long)_clock.Elapsed.TotalSeconds + 15;
            log.Write(LogKind.Progress, "  " + what + ": " + _files.ToString(CultureInfo.InvariantCulture) + " ملف  ·  " + FormatPlan.Size(_bytes)
                + (all > 0 ? " من " + FormatPlan.Size(all) : string.Empty));
        }
    }
}

using System.IO.Compression;

namespace Alyman.Core.Makers;

/// <summary>How the files inside a maker's package are packed.</summary>
public enum PackKind { None, Zip, SevenZip, Cab, Inno }

/// <summary>
/// Opens the files in which Dell, HP, Lenovo and ASUS hand out their drivers without running them: the files lie behind
/// the small program that would unpack them (as zip or 7-Zip), inside it as a cabinet, as an archive among its resources,
/// or in an Inno Setup program; or the whole file is a zip. Only what the archive says is written, inside one folder and nowhere else.
/// </summary>
public static class MakerFile
{
    /// <summary>More than any package holds; a broken or evil archive ends here.</summary>
    public const long MaxUnpacked = 12L << 30;
    private const int MaxFiles = 50_000;

    /// <summary>Where the packed files start in the program, and how many bytes they are.</summary>
    public static (PackKind Kind, long At, long Length) Find(Stream exe)
    {
        ArgumentNullException.ThrowIfNull(exe);
        var none = (PackKind.None, 0L, 0L);
        var head = Read(exe, 0, 4096);
        if (head.AsSpan().StartsWith("PK\u0003\u0004"u8)) return (PackKind.Zip, 0, exe.Length);
        if (head.Length >= 32 && SevenZipReader.StartsAt(head, 0)) return (PackKind.SevenZip, 0, exe.Length);
        if (head.Length < 512 || head[0] != 'M' || head[1] != 'Z') return none;
        int pe = BitConverter.ToInt32(head, 0x3C);
        if (pe < 64 || pe > head.Length - 0x120 || BitConverter.ToUInt32(head, pe) != 0x4550) return none;
        int count = BitConverter.ToUInt16(head, pe + 6), optional = BitConverter.ToUInt16(head, pe + 20), table = pe + 24 + optional;
        if (count is 0 or > 60 || table + 40 * count > head.Length) return none;
        int directories = pe + 24 + (BitConverter.ToUInt16(head, pe + 24) == 0x20B ? 112 : 96);
        long end = 0, resources = 0, resourceBytes = 0, address = 0;
        for (int i = 0; i < count; i++)
        {
            int s = table + 40 * i;
            uint size = BitConverter.ToUInt32(head, s + 16), at = BitConverter.ToUInt32(head, s + 20);
            if (size == 0) continue;
            end = Math.Max(end, (long)at + size);
            if (head.AsSpan(s, 6).SequenceEqual(".rsrc\0"u8)) (resources, resourceBytes, address) = (at, size, BitConverter.ToUInt32(head, s + 12));
        }
        // cut off before its resources: a download that did not come whole
        if (resourceBytes > 0 && resources >= exe.Length) return none;
        // ASUS: the drivers' archive is a resource of the program, next to an Inno Setup program that would install them
        if (resourceBytes > 0 && Resource(exe, resources, Math.Min(resourceBytes, exe.Length - resources), address, "ZIP") is var (zip, zipped))
        {
            var start = Read(exe, zip, 32);
            if (start.Length == 32 && SevenZipReader.StartsAt(start, 0)) return (PackKind.SevenZip, zip, zipped);
        }
        if (resourceBytes is > 0 and < 64 << 20)
        {
            var inside = Read(exe, resources, (int)Math.Min(resourceBytes, exe.Length - resources));
            for (int i = 0; inside.AsSpan(i).IndexOf(InnoReader.Magic) is >= 0 and var hit; i += hit + 1)
                if (InnoReader.StartsAt(inside, i + hit)) return (PackKind.Inno, resources + i + hit, 0);
        }
        // the signature is the last thing in the file, and not part of the package
        long signature = BitConverter.ToUInt32(head, directories + 32), last = signature > end && signature <= exe.Length ? signature : exe.Length;
        if (end < last)
        {
            // Dell's start right behind the program, HP's after some thousand bytes of settings
            var start = Read(exe, end, (int)Math.Min(last - end, 1 << 16));
            if (start.AsSpan().StartsWith("PK\u0003\u0004"u8)) return (PackKind.Zip, end, last - end);
            for (int i = 0; start.AsSpan(i).IndexOf(SevenZipReader.Magic) is >= 0 and var hit; i += hit + 1)
                if (SevenZipReader.StartsAt(start, i + hit)) return (PackKind.SevenZip, end + i + hit, last - end - i - hit);
            if (Cabinet(exe, end, last - end) is var (cab, bytes)) return (PackKind.Cab, cab, bytes);
        }
        return resourceBytes > 0 && Cabinet(exe, resources, Math.Min(resourceBytes, exe.Length - resources)) is var (from, length) ? (PackKind.Cab, from, length) : none;
    }

    /// <summary>The biggest resource of a program whose kind has this name.</summary>
    /// <param name="at">Where the resources are in the file.</param>
    /// <param name="address">Where they are once the program is loaded: the addresses inside count from there.</param>
    private static (long At, long Length)? Resource(Stream exe, long at, long length, long address, string kind)
    {
        if (length < 16) return null;
        // the tables stand in front of what they are about, and are small
        var b = Read(exe, at, (int)Math.Min(length, 1 << 16));
        (long, long)? best = null;
        IEnumerable<(uint Name, uint To)> Table(long t)
        {
            if (t < 0 || t + 16 > b.Length) yield break;
            int count = BitConverter.ToUInt16(b, (int)t + 12) + BitConverter.ToUInt16(b, (int)t + 14);
            for (int i = 0; i < Math.Min(count, 256) && t + 24 + 8L * i <= b.Length; i++) yield return (BitConverter.ToUInt32(b, (int)t + 16 + 8 * i), BitConverter.ToUInt32(b, (int)t + 20 + 8 * i));
        }
        bool Is(uint name)
        {
            long n = name & 0x7FFFFFFF;
            return (name & 0x80000000) != 0 && n + 2 + 2 * kind.Length <= b.Length && BitConverter.ToUInt16(b, (int)n) == kind.Length
                && System.Text.Encoding.Unicode.GetString(b, (int)n + 2, 2 * kind.Length).Equals(kind, StringComparison.OrdinalIgnoreCase);
        }
        foreach (var (name, names) in Table(0).Where(e => (e.To & 0x80000000) != 0 && Is(e.Name)))
            foreach (var (_, languages) in Table(names & 0x7FFFFFFF).Where(e => (e.To & 0x80000000) != 0))
                foreach (var (_, leaf) in Table(languages & 0x7FFFFFFF).Where(e => (e.To & 0x80000000) == 0 && e.To + 16L <= b.Length))
                {
                    long from = BitConverter.ToUInt32(b, (int)leaf) - address, size = BitConverter.ToUInt32(b, (int)leaf + 4);
                    if (from > 0 && size > 0 && from + size <= length && size > (best?.Item2 ?? 0)) best = (at + from, size);
                }
        return best;
    }

    /// <summary>The biggest cabinet in this stretch of the file.</summary>
    private static (long At, long Length)? Cabinet(Stream exe, long from, long length)
    {
        (long, long)? best = null;
        var b = new byte[(1 << 20) + 64];
        for (long at = 0; at < length; at += 1 << 20)
        {
            exe.Position = from + at;
            int n = exe.ReadAtLeast(b.AsSpan(0, (int)Math.Min(b.Length, length - at)), 1, throwOnEndOfStream: false);
            while (n < b.Length && at + n < length && exe.Read(b, n, (int)Math.Min(b.Length - n, length - at - n)) is > 0 and var more) n += more;
            for (int i = 0; ; i++)
            {
                int hit = b.AsSpan(i, n - i).IndexOf("MSCF\0\0\0\0"u8);
                if (hit < 0 || (i += hit) >= 1 << 20 || i + 36 > n) break;
                long size = BitConverter.ToUInt32(b, i + 8);
                // the header's own rules: reserved fields are 0, version 1.3, one cabinet that ends inside the program
                if (BitConverter.ToUInt32(b, i + 12) == 0 && b[i + 24] == 3 && b[i + 25] == 1 && size > 36 && at + i + size <= length && size > (best?.Item2 ?? 0)) best = (from + at + i, size);
            }
        }
        return best;
    }

    private static byte[] Read(Stream s, long at, int count)
    {
        s.Position = at;
        var b = new byte[count];
        int n = s.ReadAtLeast(b, count, throwOnEndOfStream: false);
        return n == count ? b : b[..n];
    }

    /// <summary>Unpacks a zip or 7-Zip package into the folder. For a cabinet see <see cref="CarveCab"/>: Windows opens those.</summary>
    /// <returns>How many files were written.</returns>
    /// <exception cref="InvalidDataException">The package is damaged, or wants to write outside of the folder.</exception>
    /// <exception cref="NotSupportedException">It is packed in a way that is not known here.</exception>
    public static int Unpack(Stream exe, (PackKind Kind, long At, long Length) pack, string folder, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(exe);
        string root = Path.GetFullPath(folder);
        int files = 0;
        long total = 0;
        Stream Open(string name, long size)
        {
            ct.ThrowIfCancellationRequested();
            if (++files > MaxFiles || (total += size) > MaxUnpacked) throw new InvalidDataException("package too big");
            string to = Path.Combine(root, SafeName(name) ?? throw new InvalidDataException("package with a wrong file name"));
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            return new Limited(new FileStream(to, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16), size, ct);
        }
        Directory.CreateDirectory(root);
        if (pack.Kind == PackKind.SevenZip) new SevenZipReader(exe, pack.At).Extract(i => Open(i.Name, i.Size));
        else if (pack.Kind == PackKind.Inno) new InnoReader(exe, pack.At).Extract(i => Open(i.Name, i.Size));
        else if (pack.Kind == PackKind.Zip)
        {
            exe.Position = 0;
            using var zip = new ZipArchive(exe, ZipArchiveMode.Read, leaveOpen: true);
            foreach (var e in zip.Entries)
            {
                if (e.FullName.EndsWith('/') || e.FullName.EndsWith('\\')) continue;
                using var to = Open(e.FullName, e.Length);
                using var from = e.Open();
                from.CopyTo(to);
            }
        }
        else throw new NotSupportedException("package " + pack.Kind);
        return files;
    }

    /// <summary>Copies the cabinet inside the program into a file of its own.</summary>
    public static void CarveCab(Stream exe, (PackKind Kind, long At, long Length) pack, string cab)
    {
        ArgumentNullException.ThrowIfNull(exe);
        exe.Position = pack.At;
        using var to = new FileStream(cab, FileMode.Create, FileAccess.Write, FileShare.None);
        Copy(exe, pack.Length, to);
    }

    /// <summary>Exactly this many bytes from one stream to the other.</summary>
    internal static void Copy(Stream from, long count, Stream to)
    {
        var b = new byte[1 << 16];
        for (int n; count > 0; count -= n)
        {
            if ((n = from.Read(b, 0, (int)Math.Min(count, b.Length))) == 0) throw new InvalidDataException("package is cut");
            to.Write(b, 0, n);
        }
    }

    private static readonly HashSet<string> Devices = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    /// <summary>A name from an archive as a path below a folder; null when it could mean any other place.</summary>
    internal static string? SafeName(string name)
    {
        var parts = name.Split('/', '\\').Where(p => p.Length > 0 && p != ".").ToList();
        if (parts.Count == 0 || name.Length > 400) return null;
        foreach (var p in parts)
            if (p == ".." || p.Any(c => c < ' ' || c is ':' or '*' or '?' or '"' or '<' or '>' or '|') || p[^1] is '.' or ' ' || Devices.Contains(p.Split('.')[0].TrimEnd())) return null;
        return Path.Combine([.. parts]);
    }

    /// <summary>A file that may not become longer than the archive said.</summary>
    private sealed class Limited(FileStream to, long size, CancellationToken ct) : WriteStream
    {
        private long _left = size;

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            ct.ThrowIfCancellationRequested();
            if ((_left -= buffer.Length) < 0) throw new InvalidDataException("a file is longer than the package says");
            to.Write(buffer);
        }

        protected override void Dispose(bool disposing) { if (disposing) to.Dispose(); base.Dispose(disposing); }
    }
}

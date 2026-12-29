using System.Text;

namespace Alyman.Core.Makers;

/// <summary>
/// Reads 7-Zip archives as PC makers write them: LZMA, LZMA2 and stored, with the filters for x86 and ARM64 programs. Every file is
/// checked against the archive's CRC; anything else in an archive (encryption, other methods) is refused, never guessed.
/// </summary>
internal sealed class SevenZipReader
{
    public static ReadOnlySpan<byte> Magic => [(byte)'7', (byte)'z', 0xBC, 0xAF, 0x27, 0x1C];

    /// <summary>One file of the archive. Folder = which packed stream it is in, -1 for an empty one.</summary>
    public sealed record Item(string Name, long Size, uint? Crc, int Folder);

    private sealed record Coder(ulong Method, byte[] Properties);
    /// <param name="Coders">In the order in which they are undone.</param>
    private sealed record Folder(List<Coder> Coders, List<long> Sizes, long At, long Packed, uint? Crc)
    {
        public long Size => Sizes[^1];
    }

    private const int MaxHeader = 64 << 20, MaxFiles = 100_000;
    private readonly Stream _file;
    private readonly long _start;
    private List<Folder> _folders = [];

    public IReadOnlyList<Item> Items { get; private set; } = [];

    /// <summary>Whether these bytes really are the start of an archive: it carries a CRC of its own.</summary>
    public static bool StartsAt(ReadOnlySpan<byte> data, int at) =>
        data.Length - at >= 32 && data.Slice(at, 6).SequenceEqual(Magic) && Crc32.Of(data.Slice(at + 12, 20)) == BitConverter.ToUInt32(data.Slice(at + 8, 4));

    /// <param name="file">The file the archive is in; it may start anywhere.</param>
    public SevenZipReader(Stream file, long start)
    {
        (_file, _start) = (file, start);
        var head = Take(start, 32);
        if (!StartsAt(head, 0) || head[6] != 0) throw new InvalidDataException("not a 7z archive");
        long at = BitConverter.ToInt64(head, 12), size = BitConverter.ToInt64(head, 20);
        if (size == 0) return;
        if (at < 0 || size is < 0 or > MaxHeader || at > file.Length) throw new InvalidDataException("7z header");
        var header = Take(start + 32 + at, (int)size);
        if (Crc32.Of(header) != BitConverter.ToUInt32(head, 28)) throw new InvalidDataException("7z header is damaged");
        for (int depth = 0; ; depth++)
        {
            var r = new Reader(header);
            int kind = r.Byte();
            if (kind == 1) { ReadHeader(r); return; }
            if (kind != 0x17 || depth > 4) throw new InvalidDataException("7z header");
            var (folders, _) = Streams(r);
            if (folders.Count != 1 || folders[0].Size > MaxHeader) throw new InvalidDataException("7z header");
            using var plain = new MemoryStream();
            Unpack(folders[0], plain);
            header = plain.ToArray();
            if (folders[0].Crc is { } crc && Crc32.Of(header) != crc) throw new InvalidDataException("7z header is damaged");
        }
    }

    private byte[] Take(long at, int count)
    {
        var b = new byte[count];
        _file.Position = at;
        _file.ReadExactly(b);
        return b;
    }

    // ---------- the header ----------

    private sealed class Reader(byte[] data)
    {
        private int _at;

        public int Byte() => _at < data.Length ? data[_at++] : throw new InvalidDataException("7z header is cut");

        /// <summary>A number as 7z writes it: the first byte says how many follow.</summary>
        public ulong Long()
        {
            int first = Byte();
            ulong value = 0;
            for (int i = 0, mask = 0x80; i < 8; i++, mask >>= 1)
            {
                if ((first & mask) == 0) return value + ((ulong)(first & mask - 1) << 8 * i);
                value |= (ulong)Byte() << 8 * i;
            }
            return value;
        }

        public int Count(int most) => Long() is var n && n <= (ulong)most ? (int)n : throw new InvalidDataException("7z count");
        public long Size() => Long() is var n && n <= long.MaxValue >> 8 ? (long)n : throw new InvalidDataException("7z size");
        public byte[] Bytes(int n)
        {
            if (n > data.Length - _at) throw new InvalidDataException("7z header is cut");
            _at += n;
            return data[(_at - n).._at];
        }

        public bool[] Bits(int n)
        {
            var bits = new bool[n];
            for (int i = 0, b = 0, mask = 0; i < n; i++, mask >>= 1)
            {
                if (mask == 0) { b = Byte(); mask = 0x80; }
                bits[i] = (b & mask) != 0;
            }
            return bits;
        }

        public uint?[] Digests(int n)
        {
            var known = Byte() != 0 ? Enumerable.Repeat(true, n).ToArray() : Bits(n);
            return known.Select(k => k ? BitConverter.ToUInt32(Bytes(4)) : (uint?)null).ToArray();
        }

        public void Skip() => Bytes(Count(MaxHeader));
    }

    private void ReadHeader(Reader r)
    {
        int id = r.Byte();
        if (id == 2) { while (r.Byte() != 0) r.Skip(); id = r.Byte(); }
        List<(int Folder, long Size, uint? Crc)> parts = [];
        if (id == 4) { (_folders, parts) = Streams(r); id = r.Byte(); }
        if (id == 0) return;
        if (id != 5) throw new InvalidDataException("7z header");
        int n = r.Count(MaxFiles);
        var names = new string[n];
        bool[] noStream = new bool[n], isFile = [];
        while ((id = r.Byte()) != 0)
        {
            int size = r.Count(MaxHeader);
            var data = r.Bytes(size);
            var p = new Reader(data);
            if (id == 0x0E) noStream = p.Bits(n);
            else if (id == 0x0F) isFile = p.Bits(noStream.Count(x => x));
            else if (id == 0x11)
            {
                if (p.Byte() != 0) throw new InvalidDataException("7z names");
                string all = Encoding.Unicode.GetString(data, 1, data.Length - 1);
                var each = all.Split('\0');
                if (each.Length != n + 1) throw new InvalidDataException("7z names");
                each.AsSpan(0, n).CopyTo(names);
            }
        }
        var items = new List<Item>();
        for (int i = 0, stream = 0, empty = 0; i < n; i++)
        {
            string name = names[i] ?? throw new InvalidDataException("7z names");
            if (!noStream[i])
            {
                if (stream >= parts.Count) throw new InvalidDataException("7z files");
                var (folder, size, crc) = parts[stream++];
                items.Add(new Item(name, size, crc, folder));
            }
            else if (empty < isFile.Length && isFile[empty++]) items.Add(new Item(name, 0, null, -1));      // the rest are directories
        }
        Items = items;
    }

    private static readonly Folder None = new([], [0], 0, 0, null);

    private static (List<Folder> Folders, List<(int Folder, long Size, uint? Crc)> Parts) Streams(Reader r)
    {
        long at = 0;
        List<long> packed = [];
        List<Folder> folders = [];
        List<(int, long, uint?)> parts = [];
        bool split = false;
        while (r.Byte() is var id && id != 0)
        {
            if (id == 6)
            {
                at = r.Size();
                int n = r.Count(MaxFiles);
                while ((id = r.Byte()) != 0)
                    if (id == 9) for (int i = 0; i < n; i++) packed.Add(r.Size());
                    else if (id == 0x0A) r.Digests(n);
                    else r.Skip();
                if (packed.Count != n) throw new InvalidDataException("7z packed sizes");
            }
            else if (id == 7)
            {
                if (r.Byte() != 0x0B) throw new InvalidDataException("7z folders");
                int n = r.Count(MaxFiles);
                if (r.Byte() != 0) throw new InvalidDataException("7z folders");
                var chains = Enumerable.Range(0, n).Select(_ => Chain(r)).ToList();
                if (r.Byte() != 0x0C) throw new InvalidDataException("7z sizes");
                var sizes = chains.Select(c => c.Order.Select(_ => r.Size()).ToArray()).ToList();
                uint?[] crcs = new uint?[n];
                while ((id = r.Byte()) != 0) if (id == 0x0A) crcs = r.Digests(n); else r.Skip();
                if (packed.Count != n) throw new InvalidDataException("7z packed streams");
                long from = 32 + at;
                for (int i = 0; i < n; i++)
                {
                    var (coders, order) = chains[i];
                    folders.Add(None with { Coders = order.Select(c => coders[c]).ToList(), Sizes = order.Select(c => sizes[i][c]).ToList(), At = from, Packed = packed[i], Crc = crcs[i] });
                    from += packed[i];
                }
            }
            else if (id == 8) { parts = Parts(r, folders); split = true; }
            else throw new InvalidDataException("7z streams");
        }
        if (!split) parts = folders.Select((f, i) => (i, f.Size, f.Crc)).ToList();
        return (folders, parts);
    }

    /// <summary>The coders of one folder and the order in which to undo them: each takes what the one before gives.</summary>
    private static (Coder[] Coders, int[] Order) Chain(Reader r)
    {
        int n = r.Count(4);
        if (n == 0) throw new InvalidDataException("7z coders");
        var coders = new Coder[n];
        for (int i = 0; i < n; i++)
        {
            int flags = r.Byte();
            if ((flags & 0xD0) != 0 || (flags & 15) > 8) throw new NotSupportedException("7z coder with several streams");
            ulong method = r.Bytes(flags & 15).Aggregate(0UL, (m, b) => m << 8 | b);
            coders[i] = new Coder(method, (flags & 0x20) != 0 ? r.Bytes(r.Count(1 << 10)) : []);
        }
        var fedBy = Enumerable.Repeat(-1, n).ToArray();
        for (int i = 0; i < n - 1; i++)
        {
            int into = r.Count(n - 1), from = r.Count(n - 1);
            if (fedBy[into] >= 0 || fedBy.Contains(from) || into == from) throw new InvalidDataException("7z coders");
            fedBy[into] = from;
        }
        var order = new List<int> { Array.IndexOf(fedBy, -1) };
        while (order.Count < n)
        {
            int next = Array.IndexOf(fedBy, order[^1]);
            if (next < 0 || order.Contains(next)) throw new InvalidDataException("7z coders");
            order.Add(next);
        }
        return (coders, order.ToArray());
    }

    private static List<(int, long, uint?)> Parts(Reader r, List<Folder> folders)
    {
        var counts = Enumerable.Repeat(1, folders.Count).ToArray();
        int id = r.Byte();
        if (id == 0x0D) { for (int i = 0; i < counts.Length; i++) counts[i] = r.Count(MaxFiles); id = r.Byte(); }
        if (counts.Sum(c => (long)c) > MaxFiles) throw new InvalidDataException("7z files");
        var parts = new List<(int Folder, long Size, uint? Crc)>();
        for (int f = 0; f < folders.Count; f++)
        {
            if (counts[f] == 0) continue;
            long left = folders[f].Size;
            for (int i = 0; i < counts[f] - 1; i++)
            {
                long size = id == 9 ? r.Size() : throw new InvalidDataException("7z file sizes");
                parts.Add((f, size, null));
                left -= size;
            }
            if (left < 0) throw new InvalidDataException("7z file sizes");
            parts.Add((f, left, counts[f] == 1 ? folders[f].Crc : null));
        }
        if (id == 9) id = r.Byte();
        for (; id != 0; id = r.Byte())
        {
            if (id != 0x0A) { r.Skip(); continue; }
            var unknown = Enumerable.Range(0, parts.Count).Where(i => parts[i].Crc is null).ToList();
            var crcs = r.Digests(unknown.Count);
            for (int i = 0; i < unknown.Count; i++) parts[unknown[i]] = parts[unknown[i]] with { Crc = crcs[i] };
        }
        return parts;
    }

    // ---------- the files ----------

    private void Unpack(Folder folder, Stream to)
    {
        _file.Position = _start + folder.At;
        // undone in this order, so built from the last one back
        var filters = new List<CodeFilter>();
        for (int i = folder.Coders.Count - 1; i > 0; i--)
        {
            var next = filters.Count == 0 ? to : filters[^1];
            CodeFilter? f = folder.Coders[i] switch { { Method: 0x03030103 or 4 } => new X86Filter(next), { Method: 0x0A, Properties.Length: 0 } => new Arm64Filter(next), _ => null };
            if (f is null || folder.Sizes[i] != folder.Sizes[i - 1]) throw new NotSupportedException("7z filter " + folder.Coders[i].Method.ToString("X", null));
            filters.Add(f);
        }
        var sink = filters.Count == 0 ? to : filters[^1];
        var first = folder.Coders[0];
        switch (first.Method)
        {
            case 0x21: Lzma.Decode2(_file, folder.Packed, first.Properties, folder.Sizes[0], sink); break;
            case 0x030101: Lzma.Decode(_file, folder.Packed, first.Properties, folder.Sizes[0], sink); break;
            case 0 when folder.Packed == folder.Sizes[0]: MakerFile.Copy(_file, folder.Packed, sink); break;
            default: throw new NotSupportedException("7z method " + first.Method.ToString("X", null));
        }
        for (int i = filters.Count - 1; i >= 0; i--) filters[i].Finish();
    }

    /// <summary>Writes the wanted files. A file whose CRC is not right, or that has none, ends it with an exception.</summary>
    /// <param name="open">Where a file goes; null to leave it out.</param>
    public void Extract(Func<Item, Stream?> open)
    {
        foreach (var i in Items.Where(i => i.Folder < 0)) open(i)?.Dispose();
        for (int f = 0; f < _folders.Count; f++)
        {
            var mine = Items.Where(i => i.Folder == f).ToList();
            if (mine.Count == 0) continue;
            using var cut = new Cutter(mine, open);
            Unpack(_folders[f], cut);
            cut.Finish();
        }
    }

    /// <summary>Cuts what a folder unpacks to into its files.</summary>
    private sealed class Cutter(List<Item> items, Func<Item, Stream?> open) : WriteStream
    {
        private readonly Crc32 _crc = new();
        private int _i = -1;
        private long _left;
        private Stream? _to;

        private void Advance()
        {
            while (_left == 0)
            {
                Close(_i);
                if (++_i >= items.Count) return;
                _left = items[_i].Size;
                _to = open(items[_i]);
            }
        }

        private void Close(int i)
        {
            if (i < 0 || i >= items.Count) return;
            _to?.Dispose();
            _to = null;
            if (_crc.Value != (items[i].Crc ?? (items[i].Size == 0 ? 0u : throw new InvalidDataException("7z file without a CRC: " + items[i].Name))))
                throw new InvalidDataException("7z file is damaged: " + items[i].Name);
            _crc.Reset();
        }

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            while (buffer.Length > 0)
            {
                if (_left == 0) Advance();
                if (_i >= items.Count) throw new InvalidDataException("7z folder is longer than its files");
                int n = (int)Math.Min(_left, buffer.Length);
                _crc.Append(buffer[..n]);
                _to?.Write(buffer[..n]);
                buffer = buffer[n..];
                _left -= n;
            }
        }

        public void Finish() { if (_left == 0) Advance(); if (_i < items.Count) throw new InvalidDataException("7z folder is shorter than its files"); }
        protected override void Dispose(bool disposing) { if (disposing) _to?.Dispose(); base.Dispose(disposing); }
    }
}

/// <summary>The CRC-32 that 7-Zip and zip use.</summary>
internal sealed class Crc32
{
    private static readonly uint[] Table = Make();
    private uint _crc = uint.MaxValue;

    private static uint[] Make()
    {
        var t = new uint[4 * 256];
        for (uint i = 0; i < 256; i++)
        {
            uint c = i;
            for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ c >> 1 : c >> 1;
            t[i] = c;
        }
        for (int i = 256; i < t.Length; i++) t[i] = t[i - 256] >> 8 ^ t[t[i - 256] & 0xFF];
        return t;
    }

    public uint Value => ~_crc;
    public void Reset() => _crc = uint.MaxValue;

    public void Append(ReadOnlySpan<byte> data)
    {
        uint c = _crc;
        var t = Table;
        while (data.Length >= 4)
        {
            c ^= BitConverter.ToUInt32(data);
            c = t[768 + (c & 0xFF)] ^ t[512 + (c >> 8 & 0xFF)] ^ t[256 + (c >> 16 & 0xFF)] ^ t[c >> 24];
            data = data[4..];
        }
        foreach (byte b in data) c = t[(c ^ b) & 0xFF] ^ c >> 8;
        _crc = c;
    }

    public static uint Of(ReadOnlySpan<byte> data) { var c = new Crc32(); c.Append(data); return c.Value; }
}

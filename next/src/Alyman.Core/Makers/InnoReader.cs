using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Alyman.Core.Makers;

/// <summary>
/// Reads the files out of an Inno Setup program (data versions 5.5.0 and 5.5.7), which is how Lenovo hands out its
/// drivers, without starting it. The layout is a public fact (see the innoextract project). Everything is checked with the
/// program's own sums: a header by its CRC, every file by its SHA-1. Other versions and encrypted ones are refused.
/// </summary>
internal sealed partial class InnoReader
{
    /// <summary>What stands in front of the table that says where the parts of the program are.</summary>
    public static ReadOnlySpan<byte> Magic => [(byte)'r', (byte)'D', (byte)'l', (byte)'P', (byte)'t', (byte)'S', 0xCD, 0xE6, 0xD7, (byte)'{', 0x0B, (byte)'*'];

    /// <summary>One file as it is packed. Chunk = where its packed stream starts, At = where it lies in what comes out of that.</summary>
    private sealed record Data(long Chunk, long Packed, long At, long Size, byte[] Sha1, bool Calls, bool Compressed);

    public sealed record Item(string Name, long Size);

    private const int MaxHeader = 64 << 20, MaxEntries = 100_000, Block = 4096;
    private const byte Stored = 0, Lzma1 = 3, Lzma2 = 4;

    private readonly Stream _file;
    private readonly long _data;
    private readonly List<Data> _packed = [];
    private readonly List<(string Name, int Location)> _names = [];
    private readonly byte _compression;

    public IReadOnlyList<Item> Items => _names.Select(n => new Item(n.Name, _packed[n.Location].Size)).ToList();

    [GeneratedRegex(@"^Inno Setup Setup Data \(5\.5\.(?<v>[07])\)(?<u> \(u\))?$", RegexOptions.CultureInvariant)]
    private static partial Regex Version();

    [GeneratedRegex(@"\{(\w+)[^{}]*\}", RegexOptions.CultureInvariant)]
    private static partial Regex Constant();

    /// <summary>Whether a table that is whole stands here (it carries a CRC of its own).</summary>
    public static bool StartsAt(ReadOnlySpan<byte> data, int at) =>
        data.Length - at >= 44 && data.Slice(at, 12).SequenceEqual(Magic) && Crc32.Of(data.Slice(at, 40)) == BinaryPrimitives.ReadUInt32LittleEndian(data[(at + 40)..]);

    /// <param name="file">The program.</param>
    /// <param name="table">Where its table is.</param>
    public InnoReader(Stream file, long table)
    {
        _file = file;
        var t = Take(table, 44);
        if (!StartsAt(t, 0)) throw new InvalidDataException("not an Inno Setup program");
        long header = BitConverter.ToUInt32(t, 32);
        _data = BitConverter.ToUInt32(t, 36);
        var word = Take(header, 64);
        string name = Encoding.Latin1.GetString(word).Split('\0')[0].TrimEnd();
        if (Version().Match(name) is not { Success: true } v) throw new NotSupportedException("Inno Setup: " + name);
        bool late = v.Groups["v"].Value == "7", wide = v.Groups["u"].Success;
        _file.Position = header + 64;
        var head = new Reader(HeaderBlock(), wide);
        var sums = new Reader(HeaderBlock(), wide);

        _compression = ReadHeader(head, late, out int files, out int data);
        for (int i = 0; i < files; i++)
        {
            head.Skip(1);                                   // source
            string to = head.Text();
            head.Skip(2 + 6);                               // font, assembly; components, tasks, languages, check, after, before
            head.Bytes(20);                                 // Windows versions
            int location = head.Int();
            head.Bytes(4 + 8 + 2 + 4 + 1);                  // attributes, size outside, permission, options, type
            if (location == -1) continue;                   // the uninstaller, or a file next to the program
            if (location < 0 || location >= data) throw new InvalidDataException("Inno Setup: file entry");
            _names.Add((Constant().Replace(to, "$1"), location));
        }
        for (int i = 0; i < data; i++)
        {
            if (sums.Int() != 0 | sums.Int() != 0) throw new NotSupportedException("Inno Setup: several files");
            long chunk = (uint)sums.Int(), at = sums.Long(), size = sums.Long(), packed = sums.Long();
            var sha1 = sums.Bytes(20);
            sums.Bytes(8 + 8);                              // time, version
            var flags = sums.Bytes(2);
            if ((flags[0] & 0x40) != 0) throw new NotSupportedException("Inno Setup: encrypted");
            if (at < 0 || size < 0 || packed < 0 || at > long.MaxValue - size) throw new InvalidDataException("Inno Setup: data entry");
            _packed.Add(new Data(chunk, packed, at, size, sha1, (flags[0] & 0x10) != 0, (flags[0] & 0x80) != 0));
        }
        if (!sums.AtEnd) throw new InvalidDataException("Inno Setup: data entries");
    }

    private byte[] Take(long at, int count)
    {
        var b = new byte[count];
        _file.Position = at;
        _file.ReadExactly(b);
        return b;
    }

    /// <summary>A part of the header: stored in pieces with a CRC each, and packed with LZMA.</summary>
    private byte[] HeaderBlock()
    {
        var h = new byte[9];
        _file.ReadExactly(h);
        long stored = BitConverter.ToUInt32(h, 4);
        if (Crc32.Of(h.AsSpan(4, 5)) != BitConverter.ToUInt32(h, 0) || stored is < 5 or > MaxHeader) throw new InvalidDataException("Inno Setup: header block");
        using var whole = new MemoryStream();
        var piece = new byte[Block + 4];
        for (long left = stored; left > 0;)
        {
            int n = (int)Math.Min(left, piece.Length);
            if (n < 5) throw new InvalidDataException("Inno Setup: header piece");
            _file.ReadExactly(piece, 0, n);
            if (Crc32.Of(piece.AsSpan(4, n - 4)) != BitConverter.ToUInt32(piece, 0)) throw new InvalidDataException("Inno Setup: header is damaged");
            whole.Write(piece, 4, n - 4);
            left -= n;
        }
        if (h[8] == 0) return whole.ToArray();
        var properties = new byte[5];
        whole.Position = 0;
        whole.ReadExactly(properties);
        using var plain = new MemoryStream();
        Lzma.DecodeToEnd(whole, whole.Length - 5, properties, MaxHeader, plain);
        return plain.ToArray();
    }

    /// <summary>Goes through the header up to the list of files.</summary>
    private static byte ReadHeader(Reader r, bool late, out int files, out int data)
    {
        r.Skip(27 + (late ? 1 : 0) + 3 + 1);                // the program's texts, its licence and notes, its script
        if (!r.Wide) r.Bytes(32);                           // lead bytes
        int languages = r.Count(), messages = r.Count(), permissions = r.Count(), types = r.Count(), components = r.Count(), tasks = r.Count(), directories = r.Count();
        files = r.Count();
        data = r.Count();
        r.Bytes(7 * 4);                                     // icons, INI, registry… : behind the files, not needed
        r.Bytes(20 + 8 + (late ? 1 : 4) + 28 + 12 + 5);     // Windows versions, colours, password, disk space, five settings
        byte compression = r.Bytes(1)[0];
        r.Bytes(2 + 2 + 8);
        if ((r.Bytes(6)[37 / 8] >> 37 % 8 & 1) != 0) throw new NotSupportedException("Inno Setup: encrypted");
        for (int i = 0; i < languages; i++) { r.Skip(10); r.Bytes(4 + (r.Wide ? 0 : 4) + 16 + 1); }
        for (int i = 0; i < messages; i++) { r.Skip(2); r.Bytes(4); }
        for (int i = 0; i < permissions; i++) r.Skip(1);
        for (int i = 0; i < types; i++) { r.Skip(4); r.Bytes(20 + 1 + 1 + 8); }
        for (int i = 0; i < components; i++) { r.Skip(5); r.Bytes(8 + 4 + 1 + 20 + 1 + 8); }
        for (int i = 0; i < tasks; i++) { r.Skip(6); r.Bytes(4 + 1 + 20 + 1); }
        for (int i = 0; i < directories; i++) { r.Skip(7); r.Bytes(4 + 20 + 2 + 1); }
        return compression;
    }

    private sealed class Reader(byte[] data, bool wide)
    {
        private int _at;
        public bool Wide => wide;
        public bool AtEnd => _at == data.Length;

        public byte[] Bytes(int n)
        {
            if (n < 0 || n > data.Length - _at) throw new InvalidDataException("Inno Setup: header is cut");
            _at += n;
            return data[(_at - n).._at];
        }

        public int Int() => BitConverter.ToInt32(Bytes(4));
        public long Long() => BitConverter.ToInt64(Bytes(8));
        public int Count() => Int() is >= 0 and <= MaxEntries and var n ? n : throw new InvalidDataException("Inno Setup: count");
        public string Text() => (wide ? Encoding.Unicode : Encoding.Latin1).GetString(Bytes(Int()));
        public void Skip(int texts) { while (texts-- > 0) Bytes(Int()); }
    }

    // ---------- the files ----------

    /// <summary>Writes the files. A file whose SHA-1 is not right ends it with an exception.</summary>
    public void Extract(Func<Item, Stream> open)
    {
        // a file the program puts in several places is packed once
        var names = _names.GroupBy(n => n.Location).ToDictionary(g => g.Key, g => g.Select(n => n.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToList());
        foreach (var chunk in _packed.Select((d, i) => (Data: d, Index: i)).GroupBy(x => x.Data.Chunk))
        {
            var files = chunk.OrderBy(x => x.Data.At).ThenBy(x => x.Data.Size).ToList();
            if (!files.Any(f => names.ContainsKey(f.Index))) continue;
            var first = files[0].Data;
            if (files.Any(f => f.Data.Packed != first.Packed || f.Data.Compressed != first.Compressed)) throw new InvalidDataException("Inno Setup: chunk");
            using var cut = new Cutter(files, i => names.GetValueOrDefault(i.Index, []).Select(n => open(new Item(n, i.Data.Size))).ToList());
            _file.Position = _data + first.Chunk;
            var id = new byte[4];
            _file.ReadExactly(id);
            if (!id.AsSpan().SequenceEqual("zlb\u001A"u8)) throw new InvalidDataException("Inno Setup: chunk start");
            long size = files.Max(f => f.Data.At + f.Data.Size);
            byte method = first.Compressed ? _compression : Stored;
            if (method == Lzma2)
            {
                var p = new byte[1];
                _file.ReadExactly(p);
                Lzma.Decode2(_file, first.Packed - 1, p, size, cut);
            }
            else if (method == Lzma1)
            {
                var p = new byte[5];
                _file.ReadExactly(p);
                Lzma.Decode(_file, first.Packed - 5, p, size, cut);
            }
            else if (method == Stored && first.Packed == size) MakerFile.Copy(_file, size, cut);
            else throw new NotSupportedException("Inno Setup: compression " + method.ToString("X2", null));
            cut.Finish();
        }
    }

    /// <summary>Cuts what a chunk unpacks to into its files, one after the other.</summary>
    private sealed class Cutter : WriteStream
    {
        private readonly List<(Data Data, int Index)> _files;
        private readonly Func<(Data Data, int Index), List<Stream>> _open;
        private int _i = -1;
        private long _left, _at;
        private Whole? _to;

        public Cutter(List<(Data Data, int Index)> files, Func<(Data Data, int Index), List<Stream>> open)
        {
            (_files, _open) = (files, open);
            for (long at = 0; Next(at); at += _left) if (_left > 0) break;      // empty files in front
        }

        private bool Next(long at)
        {
            _to?.Finish();
            _to = null;
            if (++_i >= _files.Count) return false;
            var d = _files[_i].Data;
            if (d.At != at) throw new InvalidDataException("Inno Setup: files of a chunk do not follow each other");
            _left = d.Size;
            _to = new Whole(_open(_files[_i]), d);
            return true;
        }

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            while (buffer.Length > 0)
            {
                while (_left == 0) if (!Next(_at)) throw new InvalidDataException("Inno Setup: chunk is longer than its files");
                int n = (int)Math.Min(_left, buffer.Length);
                _to!.Write(buffer[..n]);
                buffer = buffer[n..];
                _left -= n;
                _at += n;
            }
        }

        public void Finish()
        {
            if (_left == 0) while (Next(_at) && _left == 0) { }
            if (_i < _files.Count) throw new InvalidDataException("Inno Setup: chunk is shorter than its files");
        }

        protected override void Dispose(bool disposing) { if (disposing) _to?.Dispose(); base.Dispose(disposing); }
    }

    /// <summary>One file: its calls put back as they were, its sum taken, and written to every place it belongs to.</summary>
    private sealed class Whole(List<Stream> to, Data data) : WriteStream
    {
        private const int Page = 0x10000;
        private readonly IncrementalHash _sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
        private readonly byte[] _buffer = new byte[Page];
        private int _have;
        private uint _at;

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            while (buffer.Length > 0)
            {
                int n = Math.Min(buffer.Length, Page - _have);
                buffer[..n].CopyTo(_buffer.AsSpan(_have));
                buffer = buffer[n..];
                if ((_have += n) == Page) Pass();
            }
        }

        /// <summary>No call is taken for one that goes over the end of a page, so each page is whole by itself.</summary>
        private void Pass()
        {
            for (int i = 0; data.Calls && i + 5 <= _have; i++)
            {
                if ((_buffer[i] & 0xFE) != 0xE8) continue;
                if (_buffer[i + 4] is 0 or 0xFF)
                {
                    uint rel = (uint)(_buffer[i + 1] | _buffer[i + 2] << 8 | _buffer[i + 3] << 16) - (_at + (uint)i + 5 & 0xFFFFFF);
                    (_buffer[i + 1], _buffer[i + 2], _buffer[i + 3]) = ((byte)rel, (byte)(rel >> 8), (byte)(rel >> 16));
                    if ((rel & 0x800000) != 0) _buffer[i + 4] = (byte)~_buffer[i + 4];
                }
                i += 4;
            }
            var done = _buffer.AsSpan(0, _have);
            _sha.AppendData(done);
            foreach (var t in to) t.Write(done);
            _at += (uint)_have;
            _have = 0;
        }

        public void Finish()
        {
            Pass();
            bool good = _sha.GetHashAndReset().AsSpan().SequenceEqual(data.Sha1);
            Dispose();
            if (!good) throw new InvalidDataException("Inno Setup: a file is damaged");
        }

        protected override void Dispose(bool disposing) { if (disposing) { foreach (var t in to) t.Dispose(); _sha.Dispose(); } base.Dispose(disposing); }
    }
}

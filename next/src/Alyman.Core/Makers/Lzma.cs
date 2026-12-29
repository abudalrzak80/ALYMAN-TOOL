namespace Alyman.Core.Makers;

/// <summary>
/// The LZMA and LZMA2 decoders (the public LZMA specification), for the packages PC makers pack with 7-Zip: opening one
/// here means that no program of theirs has to run. What comes out is checked against the archive's own CRC of every file,
/// so a mistake anywhere shows, and nothing is used then.
/// </summary>
internal sealed class Lzma
{
    /// <summary>The biggest window taken: it is memory, and the makers use 64 MB at most.</summary>
    private const uint MaxWindow = 1u << 28;

    private const int StateCount = 12, PosStatesMax = 16, LenToPosStates = 4, EndPosModel = 14, FullDistances = 1 << (EndPosModel >> 1), AlignBits = 4, MatchMinLen = 2;
    private const ushort Half = 1024;

    private readonly Stream _in, _out;
    private readonly byte[] _buffer = new byte[1 << 16], _window;
    private int _at, _end;
    /// <summary>Compressed bytes that may still be read; for LZMA2 what is left of this chunk.</summary>
    private long _left;
    /// <summary>The length is not known beforehand.</summary>
    private bool _open;

    private int _pos;            // the next byte of the window
    private int _flushed;        // what of the window is written out already
    private bool _full;          // the window has gone round once

    private uint _range, _code;
    private int _lc, _lp, _pb, _state;
    private uint _rep0, _rep1, _rep2, _rep3;

    private ushort[] _literal = [];
    private readonly ushort[] _isMatch = new ushort[StateCount * PosStatesMax], _isRep = new ushort[StateCount], _isRepG0 = new ushort[StateCount], _isRepG1 = new ushort[StateCount],
        _isRepG2 = new ushort[StateCount], _isRep0Long = new ushort[StateCount * PosStatesMax], _posSlot = new ushort[LenToPosStates << 6], _posSpecial = new ushort[1 + FullDistances - EndPosModel],
        _align = new ushort[1 << AlignBits];
    private readonly LengthModel _len = new(), _repLen = new();

    private sealed class LengthModel
    {
        public readonly ushort[] Choice = new ushort[2], Low = new ushort[PosStatesMax << 3], Mid = new ushort[PosStatesMax << 3], High = new ushort[1 << 8];
        public void Reset() { Array.Fill(Choice, Half); Array.Fill(Low, Half); Array.Fill(Mid, Half); Array.Fill(High, Half); }
    }

    private Lzma(Stream from, long packed, Stream to, uint window)
    {
        if (window > MaxWindow) throw new InvalidDataException("LZMA window too big");
        (_in, _out, _left) = (from, to, packed);
        _window = new byte[Math.Max(window, 1u << 12) + 15 & ~15u];
    }

    /// <summary>One LZMA stream of a known length.</summary>
    public static void Decode(Stream from, long packed, ReadOnlySpan<byte> properties, long size, Stream to)
    {
        if (properties.Length != 5) throw new InvalidDataException("LZMA properties");
        var d = new Lzma(from, packed, to, BitConverter.ToUInt32(properties[1..]));
        d.Properties(properties[0]);
        d.ResetState();
        d.StartRange();
        d.Symbols(size);
        d.Flush();
    }

    /// <summary>One LZMA stream whose length is not known: it goes on to its end mark, or to the end of what there is.</summary>
    public static void DecodeToEnd(Stream from, long packed, ReadOnlySpan<byte> properties, long most, Stream to)
    {
        if (properties.Length != 5) throw new InvalidDataException("LZMA properties");
        var d = new Lzma(from, packed, to, BitConverter.ToUInt32(properties[1..])) { _open = true };
        d.Properties(properties[0]);
        d.ResetState();
        d.StartRange();
        try { d.Symbols(most); }
        catch (EndOfStreamException) { }      // no end mark: what came out is all there was (its reader checks it)
        d.Flush();
    }

    /// <summary>LZMA2: LZMA in chunks, each with its own lengths.</summary>
    public static void Decode2(Stream from, long packed, ReadOnlySpan<byte> properties, long size, Stream to)
    {
        if (properties.Length != 1 || properties[0] > 40) throw new InvalidDataException("LZMA2 properties");
        int bits = properties[0];
        var d = new Lzma(from, packed, to, bits == 40 ? uint.MaxValue : (uint)(2 | bits & 1) << bits / 2 + 11);
        bool window = false, props = false, state = false;
        long total = packed;
        while (true)
        {
            d._left = total;
            int control = d.Next();
            if (control == 0) break;
            if (control < 0x80)
            {
                if (control > 2) throw new InvalidDataException("LZMA2 chunk");
                int raw = (d.Next() << 8 | d.Next()) + 1;
                if (control == 1) { d.ResetWindow(); window = true; }
                else if (!window) throw new InvalidDataException("LZMA2 chunk without a window");
                if ((size -= raw) < 0) throw new InvalidDataException("LZMA2 is longer than it says");
                for (int i = 0; i < raw; i++) d.Put((byte)d.Next());
                total = d._left;
                continue;
            }
            int unpacked = ((control & 0x1F) << 16 | d.Next() << 8 | d.Next()) + 1, chunk = (d.Next() << 8 | d.Next()) + 1, reset = control >> 5 & 3;
            if (reset == 3) { d.ResetWindow(); window = true; }
            if (reset >= 2) { d.Properties(d.Next()); props = true; }
            if (reset >= 1) { d.ResetState(); state = true; }
            if (!window || !props || !state) throw new InvalidDataException("LZMA2 chunk before its start");
            if ((size -= unpacked) < 0) throw new InvalidDataException("LZMA2 is longer than it says");
            total = d._left - chunk;
            if (total < 0) throw new InvalidDataException("LZMA2 ends too early");
            d._left = chunk;
            d.StartRange();
            d.Symbols(unpacked);
            if (d._left != 0) throw new InvalidDataException("LZMA2 chunk length");
        }
        if (size != 0) throw new InvalidDataException("LZMA2 is shorter than it says");
        d.Flush();
    }

    // ---------- in and out ----------

    private int Next()
    {
        if (_left-- <= 0) throw _open ? new EndOfStreamException() : new InvalidDataException("LZMA ends too early");
        if (_at == _end)
        {
            _at = 0;
            _end = _in.Read(_buffer, 0, _buffer.Length);
            if (_end == 0) throw new InvalidDataException("LZMA ends too early");
        }
        return _buffer[_at++];
    }

    private void Put(byte b)
    {
        _window[_pos++] = b;
        if (_pos == _window.Length) { Flush(); _pos = _flushed = 0; _full = true; }
    }

    private void Flush()
    {
        if (_pos > _flushed) _out.Write(_window, _flushed, _pos - _flushed);
        _flushed = _pos;
    }

    private void ResetWindow() { Flush(); _pos = _flushed = 0; _full = false; }

    private void Properties(int b)
    {
        if (b >= 9 * 5 * 5) throw new InvalidDataException("LZMA properties");
        (_lc, _lp, _pb) = (b % 9, b / 9 % 5, b / 45);
        int size = 0x300 << _lc + _lp;
        if (_literal.Length != size) _literal = new ushort[size];
    }

    private void ResetState()
    {
        _state = 0;
        _rep0 = _rep1 = _rep2 = _rep3 = 0;
        foreach (var m in new[] { _literal, _isMatch, _isRep, _isRepG0, _isRepG1, _isRepG2, _isRep0Long, _posSlot, _posSpecial, _align }) Array.Fill(m, Half);
        _len.Reset();
        _repLen.Reset();
    }

    // ---------- the range decoder ----------

    private void StartRange()
    {
        if (Next() != 0) throw new InvalidDataException("LZMA start");
        _range = uint.MaxValue;
        _code = 0;
        for (int i = 0; i < 4; i++) _code = _code << 8 | (uint)Next();
        if (_code == _range) throw new InvalidDataException("LZMA start");
    }

    private int Bit(ref ushort p)
    {
        uint bound = (_range >> 11) * p;
        int bit;
        if (_code < bound) { _range = bound; p += (ushort)(2048 - p >> 5); bit = 0; }
        else { _range -= bound; _code -= bound; p -= (ushort)(p >> 5); bit = 1; }
        if (_range < 1u << 24) { _range <<= 8; _code = _code << 8 | (uint)Next(); }
        return bit;
    }

    private int Tree(ushort[] models, int start, int bits)
    {
        int m = 1;
        for (int i = 0; i < bits; i++) m = m << 1 | Bit(ref models[start + m]);
        return m - (1 << bits);
    }

    private int TreeReverse(ushort[] models, int start, int bits)
    {
        int m = 1, symbol = 0;
        for (int i = 0; i < bits; i++) { int b = Bit(ref models[start + m]); m = m << 1 | b; symbol |= b << i; }
        return symbol;
    }

    private uint Direct(int bits)
    {
        uint r = 0;
        while (bits-- > 0)
        {
            _range >>= 1;
            _code -= _range;
            uint t = 0 - (_code >> 31);
            _code += _range & t;
            if (_range < 1u << 24) { _range <<= 8; _code = _code << 8 | (uint)Next(); }
            r = (r << 1) + t + 1;
        }
        return r;
    }

    private int Length(LengthModel m, int posState)
    {
        if (Bit(ref m.Choice[0]) == 0) return Tree(m.Low, posState << 3, 3);
        if (Bit(ref m.Choice[1]) == 0) return 8 + Tree(m.Mid, posState << 3, 3);
        return 16 + Tree(m.High, 0, 8);
    }

    private uint Distance(int len)
    {
        int slot = Tree(_posSlot, Math.Min(len, LenToPosStates - 1) << 6, 6);
        if (slot < 4) return (uint)slot;
        int direct = (slot >> 1) - 1;
        uint d = (uint)(2 | slot & 1) << direct;
        if (slot < EndPosModel) return d + (uint)TreeReverse(_posSpecial, (int)d - slot, direct);
        d += Direct(direct - AlignBits) << AlignBits;
        return d + (uint)TreeReverse(_align, 0, AlignBits);
    }

    // ---------- the symbols ----------

    private byte Back(uint distance)
    {
        long i = _pos - (long)distance - 1;
        if (i < 0) { if (!_full || (i += _window.Length) < _pos) throw new InvalidDataException("LZMA looks back too far"); }
        return _window[i];
    }

    private void Copy(uint distance, int len)
    {
        long from = _pos - (long)distance - 1;
        if (from < 0 || _pos + len >= _window.Length) { for (int i = 0; i < len; i++) Put(Back(distance)); return; }
        var w = _window;
        for (int i = (int)from, to = _pos, end = _pos + len; to < end; i++, to++) w[to] = w[i];      // byte by byte: a match may repeat what it writes
        _pos += len;
    }

    private void Symbols(long left)
    {
        long written = _pos;      // only its lowest four bits count, and the window is a multiple of 16
        while (left > 0)
        {
            int posState = (int)written & (1 << _pb) - 1;
            if (Bit(ref _isMatch[(_state << 4) + posState]) == 0)
            {
                int previous = _pos > 0 || _full ? Back(0) : 0;
                int at = 0x300 * ((((int)written & (1 << _lp) - 1) << _lc) + (previous >> 8 - _lc)), symbol = 1;
                if (_state >= 7)
                {
                    int match = Back(_rep0);
                    do
                    {
                        int want = match >> 7 & 1;
                        match <<= 1;
                        int got = Bit(ref _literal[at + ((1 + want) << 8) + symbol]);
                        symbol = symbol << 1 | got;
                        if (want != got) break;
                    } while (symbol < 0x100);
                }
                while (symbol < 0x100) symbol = symbol << 1 | Bit(ref _literal[at + symbol]);
                Put((byte)symbol);
                _state = _state < 4 ? 0 : _state < 10 ? _state - 3 : _state - 6;
                written++;
                left--;
                continue;
            }

            int len;
            if (Bit(ref _isRep[_state]) != 0)
            {
                if (_pos == 0 && !_full) throw new InvalidDataException("LZMA repeats nothing");
                if (Bit(ref _isRepG0[_state]) == 0)
                {
                    if (Bit(ref _isRep0Long[(_state << 4) + posState]) == 0)
                    {
                        _state = _state < 7 ? 9 : 11;
                        Put(Back(_rep0));
                        written++;
                        left--;
                        continue;
                    }
                }
                else
                {
                    uint d;
                    if (Bit(ref _isRepG1[_state]) == 0) d = _rep1;
                    else
                    {
                        if (Bit(ref _isRepG2[_state]) == 0) d = _rep2;
                        else { d = _rep3; _rep3 = _rep2; }
                        _rep2 = _rep1;
                    }
                    _rep1 = _rep0;
                    _rep0 = d;
                }
                len = Length(_repLen, posState);
                _state = _state < 7 ? 8 : 11;
            }
            else
            {
                (_rep3, _rep2, _rep1) = (_rep2, _rep1, _rep0);
                len = Length(_len, posState);
                _state = _state < 7 ? 7 : 10;
                _rep0 = Distance(len);
                if (_rep0 == uint.MaxValue) { if (_open) return; throw new InvalidDataException("LZMA ends before its length"); }
            }
            len += MatchMinLen;
            if (len > left) throw new InvalidDataException("LZMA is longer than it says");
            Copy(_rep0, len);
            written += len;
            left -= len;
        }
    }
}

/// <summary>Undoes one of 7-Zip's filters for programs, which write the targets of calls as whole addresses, because these repeat more often.</summary>
internal abstract class CodeFilter(Stream to) : WriteStream
{
    protected byte[] Data { get; } = new byte[1 << 17];
    /// <summary>How much of it is filled.</summary>
    protected int Have { get; private set; }
    /// <summary>Where in the program it begins.</summary>
    protected uint Ip { get; private set; }

    /// <summary>Undoes what can be undone of what is there.</summary>
    /// <returns>How many bytes are done; the others wait for more.</returns>
    protected abstract int Convert();

    public override void Write(ReadOnlySpan<byte> buffer)
    {
        while (buffer.Length > 0)
        {
            int n = Math.Min(buffer.Length, Data.Length - Have);
            buffer[..n].CopyTo(Data.AsSpan(Have));
            buffer = buffer[n..];
            Have += n;
            Pass(Convert());
        }
    }

    /// <summary>The last bytes, too few to hold a call.</summary>
    public void Finish() { Convert(); Pass(Have); to.Flush(); }

    private void Pass(int done)
    {
        to.Write(Data, 0, done);
        Have -= done;
        Buffer.BlockCopy(Data, done, Data, 0, Have);
        Ip += (uint)done;
    }
}

/// <summary>
/// The filter for ARM64 programs, which ASUS' newer packages also hold: calls (BL) and page addresses (ADRP), one
/// instruction every four bytes. (The algorithm of the LZMA SDK, which is in the public domain.)
/// </summary>
internal sealed class Arm64Filter(Stream to) : CodeFilter(to)
{
    private const uint Near = 1 << 20;

    protected override int Convert()
    {
        int end = Have & ~3;
        for (int at = 0; at < end; at += 4)
        {
            uint v = BitConverter.ToUInt32(Data, at), ip = Ip + (uint)at;
            if (v >> 26 == 0x25) v = 0x94000000 | v - (ip >> 2) & 0x03FFFFFF;
            else if ((v & 0x9F000000) == 0x90000000)
            {
                // the page number, 21 bits in two places of the instruction; only one of a page less than 512 MB away was changed
                uint moved = v - 0x90000000 + Near;
                if ((moved & 0x00E00000) != 0) continue;
                uint page = (moved & 0xFFFFFFE0 | moved >> 26) - (ip >> 9 & ~7u);
                v = v & 0x1F | 0x90000000 | page << 26 | (page & (Near << 1) - 1) - Near & 0x00FFFFE0;
            }
            else continue;
            BitConverter.TryWriteBytes(Data.AsSpan(at), v);
        }
        return end;
    }
}

/// <summary>
/// Undoes 7-Zip's filter for x86 programs, which writes the targets of calls and jumps as whole addresses: what is written
/// to it comes out as it was before. (The algorithm of the LZMA SDK, which is in the public domain.)
/// </summary>
internal sealed class X86Filter(Stream to) : CodeFilter(to)
{
    private static readonly bool[] Allowed = [true, true, true, false, true, false, false, false];
    private static readonly int[] BitNumber = [0, 1, 2, 2, 3, 3, 3, 3];

    private uint _mask;

    private static bool Edge(byte b) => b is 0 or 0xFF;

    protected override int Convert()
    {
        if (Have < 5) return 0;
        byte[] data = Data;
        uint ip = Ip + 5;
        int at = 0, previous = -1, limit = Have - 4;
        while (true)
        {
            while (at < limit && (data[at] & 0xFE) != 0xE8) at++;
            if (at >= limit) break;
            int gap = at - previous;
            if (gap > 3) _mask = 0;
            else
            {
                _mask = _mask << gap - 1 & 7;
                if (_mask != 0 && (!Allowed[_mask] || Edge(data[at + 4 - BitNumber[_mask]])))
                {
                    previous = at++;
                    _mask = _mask << 1 & 7 | 1;
                    continue;
                }
            }
            previous = at;
            if (!Edge(data[at + 4])) { _mask = _mask << 1 & 7 | 1; at++; continue; }

            uint from = BitConverter.ToUInt32(data, at + 1), dest;
            while (true)
            {
                dest = from - (ip + (uint)at);
                if (_mask == 0) break;
                int index = BitNumber[_mask] * 8;
                if (!Edge((byte)(dest >> 24 - index))) break;
                from = dest ^ (1u << 32 - index) - 1;
            }
            data[at + 4] = (dest >> 24 & 1) != 0 ? (byte)0xFF : (byte)0;
            data[at + 3] = (byte)(dest >> 16);
            data[at + 2] = (byte)(dest >> 8);
            data[at + 1] = (byte)dest;
            at += 5;
        }
        int rest = at - previous;
        _mask = rest > 3 ? 0 : _mask << rest - 1 & 7;
        return at;
    }

}

using System.Buffers.Binary;
using System.IO.Compression;

namespace Alyman.Core.Programs;

/// <summary>
/// Reads what Windows' Compression API writes with MSZIP, which is how Microsoft's program list (winget) keeps the
/// versions of each program: a header, then blocks of at most 32 KB, each a deflate stream that may refer to the block
/// before it.
/// </summary>
public static class MsZip
{
    private const uint Magic = 0xC0E5510A;
    private const int Header = 24, MsZipAlgorithm = 2, Window = 32768;

    /// <summary>The bytes that were packed; null when it is another format, damaged, or longer than <paramref name="max"/>.</summary>
    public static byte[]? Open(ReadOnlySpan<byte> file, int max)
    {
        if (file.Length < Header || BinaryPrimitives.ReadUInt32LittleEndian(file) != Magic || BinaryPrimitives.ReadUInt16LittleEndian(file[4..]) != Header
            || file[7] != MsZipAlgorithm) return null;
        ulong size = BinaryPrimitives.ReadUInt64LittleEndian(file[8..]);
        if (size > (ulong)max) return null;
        byte[] all = new byte[size];
        int at = 0, p = Header;
        while (at < all.Length)
        {
            if (file.Length - p < 6) return null;
            uint n = BinaryPrimitives.ReadUInt32LittleEndian(file[p..]);
            p += 4;
            if (n < 2 || n > file.Length - p || file[p] != 'C' || file[p + 1] != 'K') return null;
            int got = Block(file.Slice(p + 2, (int)n - 2), all, at);
            if (got <= 0) return null;
            at += got;
            p += (int)n;
        }
        return all;
    }

    /// <summary>
    /// One block. .NET's reader begins every stream with an empty memory, so what came before is put in front of it as a
    /// stored block, and left out of the answer again.
    /// </summary>
    private static int Block(ReadOnlySpan<byte> packed, byte[] all, int at)
    {
        int before = Math.Min(at, Window), room = Math.Min(Window, all.Length - at);
        using var stream = new MemoryStream(before + packed.Length + 5);
        if (before > 0)
        {
            Span<byte> stored = [0, (byte)before, (byte)(before >> 8), (byte)~before, (byte)(~before >> 8)];
            stream.Write(stored);
            stream.Write(all, at - before, before);
        }
        stream.Write(packed);
        stream.Position = 0;
        try
        {
            using var inflate = new DeflateStream(stream, CompressionMode.Decompress);
            byte[] skip = new byte[before];
            inflate.ReadExactly(skip);
            return inflate.ReadAtLeast(all.AsSpan(at, room), room, throwOnEndOfStream: false);
        }
        catch (Exception e) when (e is InvalidDataException or EndOfStreamException) { return -1; }
    }
}

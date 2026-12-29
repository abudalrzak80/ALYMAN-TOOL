using System.Buffers.Binary;
using System.Text;

namespace Alyman.Core.Programs;

/// <summary>
/// Reads the rows of one table out of an SQLite file, without SQLite: Microsoft's program list (winget) comes as such a
/// file. Only what that needs: ordinary tables, from the first row to the last.
/// </summary>
public sealed class SqliteTable
{
    private readonly byte[] _file;
    private readonly int _page, _usable;

    private SqliteTable(byte[] file, int page, int usable) { _file = file; _page = page; _usable = usable; }

    /// <summary>The rows of a table: numbers as <see cref="long"/>, texts as <see cref="string"/>, others as bytes or null. Null when the file is damaged or has no such table.</summary>
    public static IReadOnlyList<object?[]>? Rows(byte[] file, string table)
    {
        ArgumentNullException.ThrowIfNull(file);
        if (file.Length < 512 || !file.AsSpan(0, 16).SequenceEqual("SQLite format 3\0"u8)) return null;
        int page = BinaryPrimitives.ReadUInt16BigEndian(file.AsSpan(16));
        if (page == 1) page = 65536;
        if (page < 512 || !int.IsPow2(page) || BinaryPrimitives.ReadInt32BigEndian(file.AsSpan(56)) != 1) return null;      // 1: its texts are UTF-8
        var db = new SqliteTable(file, page, page - file[20]);
        try
        {
            // the first page lists the tables: type, name, table, first page, how it was made
            foreach (var t in db.Walk(1))
                if (t is ["table", string name, _, long root, ..] && name.Equals(table, StringComparison.OrdinalIgnoreCase)) return db.Walk(checked((int)root)).ToList();
            return null;
        }
        catch (Exception e) when (e is ArgumentOutOfRangeException or IndexOutOfRangeException or InvalidDataException or OverflowException) { return null; }
    }

    private ReadOnlySpan<byte> Page(int number) => _file.AsSpan(checked((number - 1) * _page), _page);

    private IEnumerable<object?[]> Walk(int root)
    {
        // no page twice: a damaged file must not send the reader in circles
        var seen = new HashSet<int>();
        var open = new Stack<int>([root]);
        while (open.TryPop(out int number))
        {
            if (number < 1 || !seen.Add(number)) throw new InvalidDataException("page");
            var (rows, below) = Look(number);
            foreach (var r in rows) yield return r;
            for (int i = below.Count - 1; i >= 0; i--) open.Push(below[i]);
        }
    }

    private (List<object?[]> Rows, List<int> Below) Look(int number)
    {
        var page = Page(number);
        int head = number == 1 ? 100 : 0;
        int kind = page[head], cells = BinaryPrimitives.ReadUInt16BigEndian(page[(head + 3)..]);
        var rows = new List<object?[]>();
        var below = new List<int>();
        if (kind is not (5 or 13)) throw new InvalidDataException("kind");
        int list = head + (kind == 5 ? 12 : 8);
        for (int i = 0; i < cells; i++)
        {
            int at = BinaryPrimitives.ReadUInt16BigEndian(page[(list + 2 * i)..]);
            if (kind == 5) below.Add(BinaryPrimitives.ReadInt32BigEndian(page[at..]));
            else rows.Add(Row(Payload(page, at, out long id), id));
        }
        if (kind == 5) below.Add(BinaryPrimitives.ReadInt32BigEndian(page[(head + 8)..]));
        return (rows, below);
    }

    /// <summary>A row's bytes: what does not fit on its page goes on in others, one after the other.</summary>
    private byte[] Payload(ReadOnlySpan<byte> page, int at, out long id)
    {
        long size = Number(page, ref at);
        id = Number(page, ref at);
        if (size < 0 || size > _file.Length) throw new InvalidDataException("size");
        int all = (int)size, most = _usable - 35, least = (_usable - 12) * 32 / 255 - 23, here = all;
        if (all > most) { here = least + (all - least) % (_usable - 4); if (here > most) here = least; }
        byte[] row = new byte[all];
        page.Slice(at, here).CopyTo(row);
        int next = here < all ? BinaryPrimitives.ReadInt32BigEndian(page[(at + here)..]) : 0;
        while (here < all)
        {
            var more = Page(next);
            int n = Math.Min(all - here, _usable - 4);
            more.Slice(4, n).CopyTo(row.AsSpan(here));
            here += n;
            next = BinaryPrimitives.ReadInt32BigEndian(more);
        }
        return row;
    }

    private static object?[] Row(byte[] row, long id)
    {
        int at = 0;
        int end = checked((int)Number(row, ref at)), data = end;
        var values = new List<object?>();
        while (at < end)
        {
            long kind = Number(row, ref at);
            int n = kind switch { 0 or 8 or 9 => 0, <= 4 and > 0 => (int)kind, 5 => 6, 6 or 7 => 8, >= 12 => checked((int)((kind - 12) / 2)), _ => throw new InvalidDataException("column") };
            var bytes = row.AsSpan(data, n);
            data += n;
            values.Add(kind switch
            {
                // the first column of such a table is its row number, which stands beside the row
                0 => values.Count == 0 ? id : null,
                8 => 0L, 9 => 1L,
                <= 6 => Whole(bytes),
                7 => BitConverter.Int64BitsToDouble(Whole(bytes)),
                _ => (kind & 1) == 1 ? Encoding.UTF8.GetString(bytes) : bytes.ToArray(),
            });
        }
        return [.. values];
    }

    private static long Whole(ReadOnlySpan<byte> bytes)
    {
        long v = (sbyte)bytes[0];
        for (int i = 1; i < bytes.Length; i++) v = v << 8 | bytes[i];
        return v;
    }

    /// <summary>A number of one to nine bytes, seven bits in each but the ninth.</summary>
    private static long Number(ReadOnlySpan<byte> b, ref int at)
    {
        long v = 0;
        for (int i = 0; i < 8; i++)
        {
            byte x = b[at++];
            v = v << 7 | (uint)(x & 0x7F);
            if (x < 0x80) return v;
        }
        return v << 8 | b[at++];
    }
}

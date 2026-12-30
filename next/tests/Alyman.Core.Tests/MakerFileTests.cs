using System.Security.Cryptography;
using Alyman.Core.Makers;

namespace Alyman.Core.Tests;

/// <summary>
/// The programs in which PC makers hand out drivers are opened without running them. The small packages come from
/// Fixtures/packs/make.py, with files made up there; the makers' real ones are opened by the "Driver packages" workflow.
/// </summary>
public sealed class MakerFileTests : IDisposable
{
    private readonly string _to = Path.Combine(Path.GetTempPath(), "alyman-maker-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { if (Directory.Exists(_to)) Directory.Delete(_to, recursive: true); }

    private static byte[] Pack(string name) => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "packs", name));

    /// <summary>A program of the plainest kind: code, resources, and what is put behind it.</summary>
    private static MemoryStream Exe(byte[]? resources = null, byte[]? behind = null, byte[]? signature = null)
    {
        resources ??= new byte[100];
        var b = new byte[1024 + 512 + resources.Length];
        "MZ"u8.CopyTo(b);
        BitConverter.TryWriteBytes(b.AsSpan(0x3C), 0x80);
        "PE\0\0"u8.CopyTo(b.AsSpan(0x80));
        BitConverter.TryWriteBytes(b.AsSpan(0x86), (ushort)2);
        BitConverter.TryWriteBytes(b.AsSpan(0x94), (ushort)0xE0);
        BitConverter.TryWriteBytes(b.AsSpan(0x98), (ushort)0x10B);
        void Section(int i, ReadOnlySpan<byte> name, int size, int at)
        {
            int s = 0x98 + 0xE0 + 40 * i;
            name.CopyTo(b.AsSpan(s));
            BitConverter.TryWriteBytes(b.AsSpan(s + 16), size);
            BitConverter.TryWriteBytes(b.AsSpan(s + 20), at);
        }
        Section(0, ".text"u8, 512, 1024);
        Section(1, ".rsrc"u8, resources.Length, 1536);
        resources.CopyTo(b, 1536);
        if (signature is not null)
        {
            BitConverter.TryWriteBytes(b.AsSpan(0x98 + 96 + 32), b.Length + (behind?.Length ?? 0));
            BitConverter.TryWriteBytes(b.AsSpan(0x98 + 96 + 36), signature.Length);
        }
        return new MemoryStream([.. b, .. behind ?? [], .. signature ?? []]);
    }

    private static List<(string Sum, int Size, string Name)> Made() => File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "Fixtures", "packs", "sums.txt"))
        .Select(l => l.Split(' ', 3)).Select(p => (p[0], int.Parse(p[1], System.Globalization.CultureInfo.InvariantCulture), p[2])).ToList();

    private static string Sum(byte[] b) => Convert.ToHexStringLower(SHA256.HashData(b));

    [Theory]
    [InlineData("lzma2.7z", PackKind.SevenZip)]
    [InlineData("lzma2-bcj.7z", PackKind.SevenZip)]
    [InlineData("lzma2-arm64.7z", PackKind.SevenZip)]
    [InlineData("lzma1-parts.7z", PackKind.SevenZip)]
    [InlineData("plain.zip", PackKind.Zip)]
    public void What_lies_behind_a_program_is_unpacked_byte_for_byte(string pack, PackKind kind)
    {
        using var exe = Exe(behind: Pack(pack), signature: new byte[2000]);
        var found = MakerFile.Find(exe);
        Assert.Equal((kind, 1636L), (found.Kind, found.At));
        IsAllThere(exe, found);
    }

    private void IsAllThere(Stream s, (PackKind Kind, long At, long Length) found)
    {
        MakerFile.Unpack(s, found, _to, CancellationToken.None);
        var made = Made();
        Assert.Equal(5, made.Count);
        Assert.All(made, f => Assert.Equal((f.Size, f.Sum), (File.ReadAllBytes(Path.Combine(_to, f.Name)).Length, Sum(File.ReadAllBytes(Path.Combine(_to, f.Name))))));
        Assert.Equal(5, Directory.EnumerateFiles(_to, "*", SearchOption.AllDirectories).Count());
    }

    /// <summary>ASUS' older packages are plain archives, no programs.</summary>
    [Theory]
    [InlineData("plain.zip", PackKind.Zip)]
    [InlineData("lzma2.7z", PackKind.SevenZip)]
    public void A_plain_archive_is_opened_as_it_is(string pack, PackKind kind)
    {
        using var s = kind == PackKind.Zip ? Bare(Pack(pack)) : new MemoryStream(Pack(pack));
        var found = MakerFile.Find(s);
        Assert.Equal((kind, 0L, s.Length), (found.Kind, found.At, found.Length));
        IsAllThere(s, found);
    }

    /// <summary>The made-up zip counts from the start of the program it lies behind; here it is one on its own.</summary>
    private static MemoryStream Bare(byte[] behind)
    {
        var to = new MemoryStream();
        using (var from = new System.IO.Compression.ZipArchive(new MemoryStream([.. new byte[1636], .. behind])))
        using (var zip = new System.IO.Compression.ZipArchive(to, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
            foreach (var e in from.Entries)
            {
                using Stream a = e.Open(), b = zip.CreateEntry(e.FullName).Open();
                a.CopyTo(b);
            }
        return to;
    }

    /// <summary>A program's resources: a table of kinds, in it one of numbers, in it one of languages, and there where it lies.</summary>
    private static byte[] Resources(uint address, params (string Kind, byte[] Data)[] all)
    {
        var names = new List<byte>();
        int tables = 16 + 8 * all.Length + all.Length * (24 + 24 + 16), at = tables + all.Sum(a => 2 + 2 * a.Kind.Length);
        at += -at & 15;
        var b = new byte[at + all.Sum(a => a.Data.Length)];
        void Put(int where, uint value) => BitConverter.TryWriteBytes(b.AsSpan(where), value);
        BitConverter.TryWriteBytes(b.AsSpan(12), (ushort)all.Length);
        int name = tables;
        for (int i = 0; i < all.Length; i++)
        {
            int ids = 16 + 8 * all.Length + i * 64, langs = ids + 24, entry = langs + 24;
            Put(16 + 8 * i, 0x80000000 | (uint)name); Put(20 + 8 * i, 0x80000000 | (uint)ids);
            BitConverter.TryWriteBytes(b.AsSpan(name), (ushort)all[i].Kind.Length);
            System.Text.Encoding.Unicode.GetBytes(all[i].Kind).CopyTo(b, name + 2);
            name += 2 + 2 * all[i].Kind.Length;
            BitConverter.TryWriteBytes(b.AsSpan(ids + 14), (ushort)1); Put(ids + 16, 101 + (uint)i); Put(ids + 20, 0x80000000 | (uint)langs);
            BitConverter.TryWriteBytes(b.AsSpan(langs + 14), (ushort)1); Put(langs + 16, 1033); Put(langs + 20, (uint)entry);
            Put(entry, address + (uint)at); Put(entry + 4, (uint)all[i].Data.Length);
            all[i].Data.CopyTo(b, at);
            at += all[i].Data.Length;
        }
        return b;
    }

    /// <summary>ASUS' newer ones: a program with two others in its resources, a setup of a kind that is not read, and a 7-Zip archive with the drivers.</summary>
    [Fact]
    public void The_archive_among_a_programs_resources_is_found_by_its_name()
    {
        const uint address = 0x5000;
        byte[] setup = Pack("inno557u-locked.bin"), zip = Pack("lzma2-arm64.7z");
        MemoryStream With(params (string, byte[])[] all)
        {
            var s = Exe(resources: Resources(address, all));
            s.Position = 0x98 + 0xE0 + 40 + 12;      // where the section stands in memory
            s.Write(BitConverter.GetBytes(address));
            return s;
        }
        using (var exe = With(("EXE", setup), ("ZIP", zip)))
        {
            var found = MakerFile.Find(exe);
            Assert.Equal((PackKind.SevenZip, (long)zip.Length), (found.Kind, found.Length));
            IsAllThere(exe, found);
        }
        // by its name, and only if it is one
        foreach (var (kind, data) in new[] { ("ZAP", zip), ("ZIP", new byte[500]) })
            using (var exe = With((kind, data))) Assert.Equal(PackKind.None, MakerFile.Find(exe).Kind);
        // tables that lead in a circle or out of the file
        foreach (int at in new[] { 1536 + 20, 1536 + 24 + 20, 1536 + 24 + 24 + 20, 1536 + 24 + 48, 1536 + 24 + 52 })
            foreach (uint bad in new uint[] { 0x80000000, 0x8000FFF0, 0x7FFFFFFF, 0xFFFFFFFF })
            {
                using var exe = With(("ZIP", zip));
                exe.Position = at;
                exe.Write(BitConverter.GetBytes(bad));
                Assert.Equal(PackKind.None, MakerFile.Find(exe).Kind);
            }
    }

    /// <summary>ASUS lists packages without a sum: one that did not come whole is no package, and nothing worse.</summary>
    [Fact]
    public void A_program_that_was_cut_off_anywhere_is_no_package()
    {
        byte[] whole = Exe(resources: Resources(0, ("ZIP", Pack("lzma2-arm64.7z"))), behind: new byte[3000]).ToArray();
        for (int length = 0; length < 1536 + 200; length += 7)
        {
            using var cut = new MemoryStream(whole[..length]);
            Assert.Equal(PackKind.None, MakerFile.Find(cut).Kind);
        }
        foreach (uint at in new uint[] { (uint)whole.Length, 0x7FFFFFFF, 0xFFFFFFFF })
        {
            using var exe = new MemoryStream((byte[])whole.Clone()) { Position = 0x98 + 0xE0 + 40 + 20 };      // where the resources are said to be
            exe.Write(BitConverter.GetBytes(at));
            Assert.Equal(PackKind.None, MakerFile.Find(exe).Kind);
        }
    }

    /// <summary>HP's programs keep their settings in front of the archive, and name the archive's own mark in them.</summary>
    [Fact]
    public void An_archive_behind_settings_is_found_and_a_false_mark_is_not()
    {
        byte[] settings = [.. "7z\u00BC\u00AF'\u001C"u8, .. new byte[20_000]];
        settings[2] = 0xBC; settings[3] = 0xAF; settings[4] = 0x27; settings[5] = 0x1C;
        using var exe = Exe(behind: [.. settings, .. Pack("stored.7z")]);
        var found = MakerFile.Find(exe);
        Assert.Equal((PackKind.SevenZip, 1636L + settings.Length), (found.Kind, found.At));
        Assert.Equal(3, MakerFile.Unpack(exe, found, _to, CancellationToken.None));
        Assert.Contains("DriverVer=03/05/2024,1.2.3.4", File.ReadAllText(Path.Combine(_to, "drivers", "x64", "test.inf")), StringComparison.Ordinal);
        using var none = Exe(behind: settings);
        Assert.Equal(PackKind.None, MakerFile.Find(none).Kind);
    }

    /// <summary>Lenovo's: Inno Setup, in the versions and character sets it was seen in.</summary>
    [Theory]
    [InlineData("inno557u-lzma2.bin")]
    [InlineData("inno557-lzma1.bin")]
    [InlineData("inno550u-lzma2.bin")]
    public void An_inno_setup_program_is_opened_without_running_it(string pack)
    {
        byte[] exe = Exe(resources: Pack(pack)).ToArray();
        using var s = new MemoryStream(exe);
        var found = MakerFile.Find(s);
        Assert.Equal((PackKind.Inno, 1536L), (found.Kind, found.At));
        Assert.Equal(5, MakerFile.Unpack(s, found, _to, CancellationToken.None));      // four files, one of them put in two places
        foreach (var (sum, size, name) in Made().Where(f => f.Name != "read me.txt"))
        {
            byte[] b = File.ReadAllBytes(Path.Combine(_to, "code", name));
            if (name.EndsWith("long.txt", StringComparison.Ordinal)) { Assert.Equal(3000, b.Length); Assert.StartsWith("the same line", System.Text.Encoding.ASCII.GetString(b), StringComparison.Ordinal); }
            else Assert.Equal((name, size, sum), (name, b.Length, Sum(b)));
        }
        Assert.Equal(File.ReadAllBytes(Path.Combine(_to, "code", "drivers", "x64", "test.inf")), File.ReadAllBytes(Path.Combine(_to, "app", "copy", "test.inf")));

        // one wrong byte in the packed files: refused, not installed
        exe[^2000] ^= 1;
        Directory.Delete(_to, recursive: true);
        using var broken = new MemoryStream(exe);
        Assert.Throws<InvalidDataException>(() => MakerFile.Unpack(broken, MakerFile.Find(broken), _to, CancellationToken.None));
    }

    [Theory]
    [InlineData("lzma2.7z")]
    [InlineData("lzma2-bcj.7z")]
    [InlineData("lzma2-arm64.7z")]
    [InlineData("lzma1-parts.7z")]
    public void A_damaged_package_is_refused(string pack)
    {
        byte[] b = Pack(pack);
        for (int at = 200; at < b.Length - 200; at += b.Length / 9)
        {
            byte[] bad = [.. b];
            bad[at] ^= 0x10;
            using var exe = Exe(behind: bad);
            var found = MakerFile.Find(exe);
            Assert.Equal(PackKind.SevenZip, found.Kind);
            var e = Assert.ThrowsAny<Exception>(() => MakerFile.Unpack(exe, found, _to, CancellationToken.None));
            Assert.True(e is InvalidDataException or EndOfStreamException or NotSupportedException, e.GetType().Name);
        }
    }

    [Fact]
    public void What_is_packed_in_another_way_or_wants_out_of_the_folder_is_refused()
    {
        using var ppmd = Exe(behind: Pack("ppmd.7z"));
        Assert.Throws<NotSupportedException>(() => MakerFile.Unpack(ppmd, MakerFile.Find(ppmd), _to, CancellationToken.None));
        using var evil = Exe(behind: Pack("evil.zip"));
        Assert.Throws<InvalidDataException>(() => MakerFile.Unpack(evil, MakerFile.Find(evil), _to, CancellationToken.None));
        Assert.False(File.Exists(Path.Combine(_to, "..", "outside.txt")));
        using var locked = Exe(resources: Pack("inno557u-locked.bin"));
        Assert.Throws<NotSupportedException>(() => MakerFile.Unpack(locked, MakerFile.Find(locked), _to, CancellationToken.None));
    }

    [Fact]
    public void A_cabinet_is_taken_out_of_the_program_for_windows_to_open()
    {
        byte[] cab = [.. "MSCF"u8, .. new byte[4], 200, 0, 0, 0, .. new byte[12], 3, 1, .. new byte[174]];
        cab[40] = 77;
        foreach (var exe in new[] { Exe(resources: [.. new byte[300], .. cab, .. new byte[50]]), Exe(behind: [.. new byte[70_000], .. cab], signature: new byte[900]) })
            using (exe)
            {
                var found = MakerFile.Find(exe);
                Assert.Equal((PackKind.Cab, 200L), (found.Kind, found.Length));
                Directory.CreateDirectory(_to);
                MakerFile.CarveCab(exe, found, Path.Combine(_to, "a.cab"));
                Assert.Equal(cab, File.ReadAllBytes(Path.Combine(_to, "a.cab")));
            }
    }

    [Fact]
    public void Anything_else_is_no_package()
    {
        foreach (var b in new byte[][] { [], [77, 90], new byte[5000], "<html>not found</html>"u8.ToArray(), [.. "7z"u8, .. new byte[100]], [0, .. Pack("lzma2.7z")] })
            using (var s = new MemoryStream(b)) Assert.Equal(PackKind.None, MakerFile.Find(s).Kind);
        using var plain = Exe();
        Assert.Equal(PackKind.None, MakerFile.Find(plain).Kind);
        using var cut = new MemoryStream(Exe(behind: Pack("lzma2.7z")).ToArray()[..9000]);
        Assert.Throws<InvalidDataException>(() => MakerFile.Unpack(cut, MakerFile.Find(cut), _to, CancellationToken.None));
    }
}

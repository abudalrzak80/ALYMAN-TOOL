using Alyman.Core;
using Alyman.Core.Pc;
using Alyman.Core.Reports;
using Alyman.Windows;

namespace Alyman.Windows.Tests;

/// <summary>The weekly copy on a real disk: what goes along, what is kept of before, what happens when it is cut off, and the way back.</summary>
public sealed class ShopBackupStoreTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("alyman-weekly-").FullName;
    private readonly MemoryLog _log = new();
    private readonly string _shop, _disk, _folder;
    private BackupInfo _info;

    public ShopBackupStoreTests()
    {
        _shop = Path.Combine(_dir, "shop");
        _disk = Path.Combine(_dir, "disk");
        Directory.CreateDirectory(_shop);
        Directory.CreateDirectory(_disk);
        _info = ShopBackupStore.Begin(_disk, out _folder);
        JobBookStore.Change(_shop, f => JobBook.Observe(f, new DateTime(2026, 12, 20, 10, 0, 0), [new SeenPhone("VID_04E8&PID_6860", "Samsung", "MTP", "SM-A546E")]));
        Put(@"Drivers\mtk\a.inf", "one");
        Put(@"Reports\r.html", "report");
        Put(@"logs\alyman-1.log", "log");
        Put("ALYMAN.exe", "exe");
        Put("alyman-update-private-key.pem", "secret");
        Put(@"Tools\my-private-key.txt", "secret");
    }

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private sealed class MemoryLog : IJobLog
    {
        private readonly List<string> _lines = [];
        public void Write(LogKind kind, string text) { lock (_lines) _lines.Add(kind + "|" + text); }
        public string Text { get { lock (_lines) return string.Join('\n', _lines); } }
    }

    private string Put(string rel, string text)
    {
        string path = Path.Combine(_shop, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    private string Data(string rel) => Path.Combine(_folder, "Data", rel);
    private List<string> OldOnes() => Directory.Exists(Path.Combine(_folder, "Old")) ? KitCopy.Look(Path.Combine(_folder, "Old")).Files.Select(f => f.Rel[(f.Rel.IndexOf('\\', StringComparison.Ordinal) + 1)..]).Order(StringComparer.Ordinal).ToList() : [];

    private ShopBackupStore.BackupEnd Run(CancellationToken ct = default)
    {
        var end = ShopBackupStore.Copy(_shop, _folder, _info, _log, ct);
        _info = ShopBackupStore.Info(_folder)!;
        return end;
    }

    [Fact]
    public void The_first_copy_takes_the_shop_and_leaves_logs_and_keys()
    {
        var end = Run();
        Assert.Empty(end.Failed);
        Assert.Equal("one", File.ReadAllText(Data(@"Drivers\mtk\a.inf")));
        Assert.Equal(File.ReadAllText(Path.Combine(_shop, "Jobs", "visits.json")), File.ReadAllText(Data(@"Jobs\visits.json")));
        Assert.True(File.Exists(Data(@"Backups\Data\visits-last.json")));
        Assert.False(File.Exists(Data(@"logs\alyman-1.log")));
        Assert.False(File.Exists(Data("ALYMAN.exe")));
        Assert.DoesNotContain(KitCopy.Look(_folder).Files, f => f.Rel.Contains("private-key", StringComparison.Ordinal));
        Assert.NotNull(_info.Finished);
        Assert.Equal((end.Files, end.Bytes), (_info.Files, _info.Bytes));
        Assert.Equal(end.Files, KitCopy.Look(Path.Combine(_folder, "Data")).Files.Count);
        Assert.Empty(OldOnes());
        Assert.Contains("رجّع", File.ReadAllText(Path.Combine(_folder, "READ-ME.txt")), StringComparison.Ordinal);
    }

    [Fact]
    public void The_next_one_writes_only_what_changed_and_keeps_what_it_replaces()
    {
        int all = Run().Files;
        Assert.Equal((all, 0, 0), Run() is var same ? (same.Files, same.Written, same.Dropped) : default);

        Put(@"Drivers\mtk\a.inf", "two");
        Put(@"Drivers\new\b.inf", "new");
        File.Delete(Path.Combine(_shop, "Reports", "r.html"));
        var end = Run();
        Assert.Equal((all, 2, 1), (end.Files, end.Written, end.Dropped));
        Assert.Equal("two", File.ReadAllText(Data(@"Drivers\mtk\a.inf")));
        Assert.False(Directory.Exists(Data("Reports")));
        Assert.Equal([@"Drivers\mtk\a.inf", @"Reports\r.html"], OldOnes());
        Assert.Equal("one", File.ReadAllText(Directory.EnumerateFiles(Path.Combine(_folder, "Old"), "a.inf", SearchOption.AllDirectories).Single()));
    }

    [Fact]
    public void A_file_that_was_only_touched_leaves_no_old_version()
    {
        Run();
        File.SetLastWriteTimeUtc(Path.Combine(_shop, "Drivers", "mtk", "a.inf"), new DateTime(2026, 12, 25, 0, 0, 0, DateTimeKind.Utc));
        Assert.Equal(1, Run().Written);
        Assert.Empty(OldOnes());
        Assert.Equal(0, Run().Written);
    }

    [Fact]
    public async Task What_rotted_on_the_disk_is_found_and_written_again()
    {
        Run();
        File.WriteAllText(Data(@"Drivers\mtk\a.inf"), "onx");                 // the same size: only the fingerprint tells
        Assert.False((await ShopBackupStore.CheckAsync(_folder, _log, default)).Ok);
        Assert.Contains(@"Drivers\mtk\a.inf", _log.Text, StringComparison.Ordinal);
        var end = Run();
        Assert.Equal((1, 0), (end.Mended, end.Failed.Count));
        Assert.Equal("one", File.ReadAllText(Data(@"Drivers\mtk\a.inf")));
        Assert.Empty(OldOnes());
        Assert.True((await ShopBackupStore.CheckAsync(_folder, _log, default)).Ok);
    }

    [Fact]
    public void One_that_was_cut_off_goes_on_from_where_it_was()
    {
        int all = Run().Files;
        // the power went between two files: a half file, and one that is in place but not on the list yet
        File.WriteAllText(Data(@"Drivers\mtk\a.inf") + ShopBackup.PartSuffix, "on");
        Put(@"Drivers\new\b.inf", "new");
        Directory.CreateDirectory(Data(@"Drivers\new"));
        File.WriteAllText(Data(@"Drivers\new\b.inf"), "new");
        var end = Run();
        Assert.Equal((all + 1, 0), (end.Files, end.Failed.Count));
        Assert.DoesNotContain(KitCopy.Look(_folder).Files, f => f.Rel.EndsWith(ShopBackup.PartSuffix, StringComparison.Ordinal));
        Assert.Empty(OldOnes());

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Put(@"Drivers\new\c.inf", "c");
        Assert.ThrowsAny<OperationCanceledException>(() => Run(cts.Token));
        Assert.Equal(all + 2, Run().Files);
    }

    [Fact]
    public void A_file_nobody_may_read_keeps_its_last_copy_and_is_told()
    {
        Run();
        string path = Put(@"Reports\r.html", "newer report");
        using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var end = Run();
            Assert.Equal(@"Reports\r.html", Assert.Single(end.Failed).What);
            Assert.Equal("report", File.ReadAllText(Data(@"Reports\r.html")));
        }
        Assert.Empty(Run().Failed);
        Assert.Equal("newer report", File.ReadAllText(Data(@"Reports\r.html")));
    }

    [Fact]
    public void An_empty_shop_never_empties_the_copy()
    {
        Run();
        Assert.Throws<KitWriter.StoppedException>(() => ShopBackupStore.Copy(Path.Combine(_dir, "nothing"), _folder, _info, _log, default));
        Assert.True(File.Exists(Data(@"Jobs\visits.json")));
    }

    [Fact]
    public void On_a_new_Windows_the_shop_comes_back_and_nothing_there_is_lost()
    {
        Put("settings.json", "{\"autoHeal\":false}");
        Put(@"Drivers\driver-guard.json", DriverGuardText);
        Run();
        string next = Path.Combine(_dir, "next");
        JobBookStore.Change(next, f => JobBook.Observe(f, new DateTime(2026, 12, 28, 9, 0, 0), [new SeenPhone("VID_2717&PID_FF40", "Xiaomi", "MTP", "2201117TY")]));
        Directory.CreateDirectory(Path.Combine(next, "Reports"));
        File.WriteAllText(Path.Combine(next, "Reports", "r.html"), "another one");

        Assert.True(ShopBackupStore.Return(next, _folder, _info with { Here = "OLD-PC|1" }, _log, default), _log.Text);
        Assert.Equal(["2201117TY", "SM-A546E"], JobBookStore.Read(next).Visits.Select(v => v.Model));
        Assert.Equal("one", File.ReadAllText(Path.Combine(next, "Drivers", "mtk", "a.inf")));
        Assert.Equal("report", File.ReadAllText(Path.Combine(next, "Reports", "r.html")));
        Assert.Equal("another one", File.ReadAllText(Directory.EnumerateFiles(Path.Combine(next, "Backups"), "r.html", SearchOption.AllDirectories).Single()));
        Assert.False(File.Exists(Path.Combine(next, "settings.json")));
        Assert.False(File.Exists(Path.Combine(next, "Drivers", "driver-guard.json")));       // it names the drivers of the other Windows
        Assert.True(ShopBackupStore.Return(next, _folder, _info, _log, default), _log.Text);
        Assert.True(File.Exists(Path.Combine(next, "Drivers", "driver-guard.json")));
        Assert.Equal(2, JobBookStore.Read(next).Visits.Count);
    }

    private const string DriverGuardText = """{"Version":1,"Entries":[{"Key":"USB\\VID_0E8D&PID_2000","Label":"x","Inf":"oem1.inf","Description":"MediaTek","Provider":"MediaTek","Version":"1","LearnedAt":"2026-12-01T00:00:00"}]}""";

    [Fact]
    public void Only_what_is_missing_needs_room()
    {
        string big = Put(@"Reports\big.bin", new string('x', 300_000)), small = Put(@"Reports\small.txt", "small");
        Run();
        long room = Alyman.Core.Pc.ShopKit.Margin + 50_000;
        File.Delete(small);
        File.WriteAllText(Data(@"Reports\big.bin"), "rotten");      // the one here is right: what became of its copy is no matter
        Assert.True(ShopBackupStore.Return(_shop, _folder, _info, _log, default, room), _log.Text);
        Assert.Equal("small", File.ReadAllText(small));
        Assert.False(Directory.Exists(Path.Combine(_shop, "Backups")) && Directory.EnumerateFiles(Path.Combine(_shop, "Backups"), "big.bin", SearchOption.AllDirectories).Any());

        File.WriteAllText(Data(@"Reports\big.bin"), new string('x', 300_000));
        File.Delete(small);
        File.WriteAllText(big, new string('y', 300_000));           // as long as the other, and not the same
        Assert.False(ShopBackupStore.Return(_shop, _folder, _info, _log, default, room));
        Assert.False(File.Exists(small));
        Assert.True(ShopBackupStore.Return(_shop, _folder, _info, _log, default), _log.Text);
        Assert.Equal('x', File.ReadAllText(big)[0]);
    }

    [Fact]
    public void A_file_that_rotted_on_the_disk_never_goes_over_the_one_here()
    {
        Run();
        File.WriteAllText(Data(@"Reports\r.html"), "rotten");
        Put(@"Reports\r.html", "newer");
        Assert.False(ShopBackupStore.Return(_shop, _folder, _info, _log, default));
        Assert.Equal("newer", File.ReadAllText(Path.Combine(_shop, "Reports", "r.html")));
    }

    [Fact]
    public void The_disk_of_Windows_and_unknown_disks_are_refused()
    {
        string sys = Path.GetPathRoot(Environment.SystemDirectory)!;
        Assert.NotNull(ShopBackupStore.Choose(_shop, sys));
        Assert.NotNull(ShopBackupStore.Choose(_shop, "?:\\"));
        Assert.Null(ShopBackupStore.Choice(_shop));
        Assert.DoesNotContain(ShopBackupStore.Targets(_shop), t => t.Root.Equals(sys, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Without_its_disk_a_run_says_so_and_changes_nothing()
    {
        AppSettings.Change(_shop, s => s with { Weekly = new BackupChoice("not-there", "TOSHIBA (E:)", "x", DateTime.UtcNow) });
        Assert.False((await ShopBackupStore.RunAsync(_shop, _log, default)).Ok);
        Assert.Contains("TOSHIBA (E:)", _log.Text, StringComparison.Ordinal);
        Assert.Equal((string.Empty, null), ShopBackupStore.Choice(_shop) is { } c ? (c.Problem, c.At) : ("?", null));
        Assert.Equal(BackupLevel.Warn, ShopBackupStore.State(_shop).Level);
    }
}

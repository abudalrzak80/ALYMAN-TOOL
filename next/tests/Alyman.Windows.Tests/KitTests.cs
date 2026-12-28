using Alyman.Core;
using Alyman.Core.Drivers;
using Alyman.Core.Pc;
using Alyman.Windows;

namespace Alyman.Windows.Tests;

public sealed class KitTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "alyman-kit-" + Guid.NewGuid().ToString("N"));
    private readonly MemoryLog _log = new();

    public KitTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true); }

    private sealed class MemoryLog : IJobLog
    {
        private readonly List<string> _lines = [];
        public void Write(LogKind kind, string text) { lock (_lines) _lines.Add(kind + "|" + text); }
        public string Text { get { lock (_lines) return string.Join('\n', _lines); } }
    }

    private string At(params string[] parts) => Path.Combine([_dir, .. parts]);

    private string Put(string rel, string text)
    {
        string path = At(rel);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(511)]
    [InlineData(4096)]
    [InlineData((1 << 20) + 7)]
    [InlineData(3 << 20)]
    public void A_file_reads_back_from_the_drive_as_it_was_written(int size)
    {
        byte[] data = new byte[size];
        new Random(size).NextBytes(data);
        File.WriteAllBytes(At("a.bin"), data);
        string sha = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(data));
        var copied = KitCopy.Copy(At("a.bin"), At("sub", "b.bin"), "b.bin", default);
        Assert.Equal((sha, (long)size), (copied.Sha256, copied.Bytes));
        Assert.Equal((sha, (long)size), KitCopy.Fingerprint(At("sub", "b.bin"), default));
        Assert.Equal(File.GetLastWriteTimeUtc(At("a.bin")), File.GetLastWriteTimeUtc(At("sub", "b.bin")));
        Assert.Throws<IOException>(() => KitCopy.Copy(At("a.bin"), At("sub", "b.bin"), "b.bin", default));      // never over another file
    }

    [Fact]
    public void A_stopped_copy_leaves_no_half_file()
    {
        File.WriteAllBytes(At("a.bin"), new byte[3 << 20]);
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() => KitCopy.Copy(At("a.bin"), At("b.bin"), "b.bin", cts.Token));
        Assert.False(File.Exists(At("b.bin")));
    }

    [Fact]
    public void A_look_takes_everything_but_links_and_what_was_left_out()
    {
        Put(@"x\one.txt", "1"); Put(@"x\deep\two.txt", "22"); Put(@"x\left\three.txt", "333"); Put(@"x\desktop.ini", "no"); Put(@"other\four.txt", "4444");
        string link = At("x", "link");
        var r = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{At("other")}\"") { CreateNoWindow = true })!;
        r.WaitForExit();
        Assert.True(Directory.Exists(link));
        var look = KitCopy.Look(At("x"), [At("x", "left")]);
        Assert.Equal([@"deep\two.txt", "one.txt"], look.Files.Select(f => f.Rel).Order(StringComparer.Ordinal));
        Assert.Equal(3, look.Bytes);
        Assert.Empty(look.Denied);
        Assert.Equal(["one.txt"], KitCopy.Look(At("x"), deep: false).Files.Select(f => f.Rel));
        Directory.Delete(link);
    }

    [Fact]
    public void What_the_drive_gives_back_wrong_is_written_again_or_counts_as_failed()
    {
        Directory.CreateDirectory(At("kit"));
        var w = new KitWriter(At("kit"), default);
        Assert.True(w.Add(Put("good.txt", "good"), "good.txt"));
        Assert.True(w.Add(Put("bad.txt", "right"), @"sub\bad.txt"));
        Put(@"kit\made\list.txt", "list");
        w.AddMade(At("kit", "made"));
        Assert.Equal(3, w.Files.Count);

        File.WriteAllText(At("kit", "sub", "bad.txt"), "wrong");       // as a worn-out stick does
        File.WriteAllText(At("kit", "made", "list.txt"), "lost");
        w.Check(new KitCopy.Pace(_log, "x", 0), _log);
        Assert.Equal("right", File.ReadAllText(At("kit", "sub", "bad.txt")));
        Assert.Equal([@"made\list.txt"], w.Failed.Select(f => f.What));
        Assert.Equal(["good.txt", @"sub\bad.txt"], w.Files.Select(f => f.Path).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void A_file_no_one_may_read_is_named_and_the_rest_goes_on()
    {
        Directory.CreateDirectory(At("kit"));
        var w = new KitWriter(At("kit"), default);
        string held = Put("held.pst", "mail");
        using (new FileStream(held, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) Assert.False(w.Add(held, "held.pst"));
        Assert.True(w.Add(held, "later.pst"));
        Assert.Equal(held, Assert.Single(w.Failed).What);
        Assert.False(File.Exists(At("kit", "held.pst")));
    }

    [Fact]
    public void An_export_is_held_against_the_original()
    {
        Put(@"kit\DriverBackup\x\a.inf_1\a.inf", "damaged"); Put(@"store\a.inf_1\a.inf", "original");
        var w = new KitWriter(At("kit"), default);
        w.AddMade(At("kit", "DriverBackup", "x"), f => At("store", Path.GetFileName(f)));
        w.Check(new KitCopy.Pace(_log, "x", 0), _log);
        Assert.Empty(w.Failed);
        Assert.Equal("original", File.ReadAllText(At("kit", "DriverBackup", "x", "a.inf_1", "a.inf")));
    }

    private string MakeKit(string build)
    {
        string kit = At("ALYMAN-Kit_OLD_2026-12-28_1000");
        var w = new KitWriter(kit, default);
        foreach (var (rel, text) in new[] { ("settings.json", "{ \"autoHeal\": false }"), (@"Drivers\Vault\v.txt", "vault"), (@"Jobs\visits.json", "[1]"), (@"logs\Driver-Needed.json", "[]"), (@"Files\C-Files\n.txt", "n") })
            Assert.True(w.Add(Put(@"src\" + rel, text), rel));
        File.WriteAllText(Path.Combine(kit, KitRules.ListName), KitRules.WriteList(w.Files));
        File.WriteAllText(ShopKitStore.ManifestPath(kit), $$"""{ "version": 2, "machine": "OLD", "source": "OLD|1", "windows": "Windows 10 (build {{build}})", "created": "2026-12-28T10:00:00", "files": {{w.Files.Count}}, "complete": true }""");
        return kit;
    }

    [Fact]
    public void The_station_moves_to_its_place_and_loses_nothing_that_was_there()
    {
        string kit = MakeKit("19044"), home = At("home"), exe = Put("ALYMAN.exe", "program");
        Put(@"home\settings.json", "{ \"mine\": 1 }"); Put(@"home\Drivers\Vault\v.txt", "vault"); Put(@"home\own.txt", "own");
        Assert.True(ShopKitStore.MoveIn(kit, home, exe, _log, default));
        Assert.Equal("{ \"autoHeal\": false }", File.ReadAllText(At("home", "settings.json")));
        Assert.Equal("[1]", File.ReadAllText(At("home", "Jobs", "visits.json")));
        Assert.True(File.Exists(At("home", "logs", "Driver-Needed.json")));
        Assert.Equal("own", File.ReadAllText(At("home", "own.txt")));
        Assert.Equal("program", File.ReadAllText(At("home", "ALYMAN.exe")));
        Assert.False(Directory.Exists(At("home", "Files")));
        string aside = Assert.Single(Directory.GetDirectories(At("home", "Backups"), "BeforeKit-*"));
        Assert.Equal(["settings.json"], Directory.GetFiles(aside, "*", SearchOption.AllDirectories).Select(Path.GetFileName));
        Assert.Equal("OLD", ShopKitStore.Read(home)!.Machine);
        Assert.Empty(Directory.GetFiles(home, "*.kit-part", SearchOption.AllDirectories));
        Assert.DoesNotContain("خرب", _log.Text, StringComparison.Ordinal);

        Assert.True(ShopKitStore.MoveIn(kit, home, exe, _log, default));       // a second time changes nothing
        Assert.Single(Directory.GetDirectories(At("home", "Backups"), "BeforeKit-*"));
    }

    [Fact]
    public async Task A_kit_is_checked_again_any_time_and_damage_is_told_from_use()
    {
        string kit = MakeKit("19044"), visits = Path.Combine(kit, "Jobs", "visits.json");
        var made = File.GetLastWriteTimeUtc(ShopKitStore.ManifestPath(kit));
        Assert.True((await ShopKitStore.VerifyAsync(kit, _log, default)).Ok, _log.Text);

        File.WriteAllText(Path.Combine(kit, "settings.json"), "{ }");           // the program ran from the kit
        File.SetLastWriteTimeUtc(Path.Combine(kit, "settings.json"), made.AddHours(1));
        Assert.True((await ShopKitStore.VerifyAsync(kit, _log, default)).Ok, _log.Text);

        File.WriteAllText(visits, "[2]");                                       // the drive lost it: its date is the old one
        File.SetLastWriteTimeUtc(visits, made.AddDays(-1));
        Assert.False((await ShopKitStore.VerifyAsync(kit, _log, default)).Ok);
        Assert.Contains(@"Jobs\visits.json  ·  خربان", _log.Text, StringComparison.Ordinal);
        File.Delete(visits);
        Assert.False((await ShopKitStore.VerifyAsync(kit, _log, default)).Ok);
        Assert.Contains(@"Jobs\visits.json  ·  ناقص", _log.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Every_folder_has_its_place_on_the_new_windows()
    {
        static KitFiles F(string kind, string name, string user, bool mine) => new("Files", kind, name, user, mine, 0, 0);
        string me = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        Assert.Equal(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), ShopKitStore.PlaceOf(F("desktop", "Desktop", "x", true)), ignoreCase: true);
        Assert.Equal(Path.Combine(me, ".android"), ShopKitStore.PlaceOf(F("home", ".android", "x", true)), ignoreCase: true);
        Assert.Equal(me, ShopKitStore.PlaceOf(F("homefiles", "", "x", true)), ignoreCase: true);
        Assert.Equal(Path.Combine(documents, "ملفات OneDrive"), ShopKitStore.PlaceOf(F("home", "OneDrive", "x", true)), ignoreCase: true);
        Assert.Equal(Path.Combine(documents, "ملفات سامي", "Desktop"), ShopKitStore.PlaceOf(F("desktop", "Desktop", "سامي", false)), ignoreCase: true);
        Assert.Equal(@"C:\Users\Public\Desktop", ShopKitStore.PlaceOf(F("desktop", "Desktop", "Public", false)), ignoreCase: true);
        Assert.Equal(@"C:\Firmware", ShopKitStore.PlaceOf(F("root", "Firmware", "", false)), ignoreCase: true);
        Assert.Equal(@"C:\", ShopKitStore.PlaceOf(F("files", "", "", false)), ignoreCase: true);
        // a kit.json that was meddled with leads nowhere
        Assert.Null(ShopKitStore.PlaceOf(F("root", "Windows", "", false)));
        Assert.Null(ShopKitStore.PlaceOf(F("root", @"..\x", "", false)));
        Assert.Null(ShopKitStore.PlaceOf(F("home", @"a\b", "x", true)));
        Assert.Null(ShopKitStore.PlaceOf(F("desktop", "Desktop", "..", false)));
        Assert.Null(ShopKitStore.PlaceOf(F("startup", "x", "x", true)));
    }

    [Fact]
    public void The_technicians_files_come_back_beside_what_is_there()
    {
        string user = "alyman-test-" + Guid.NewGuid().ToString("N")[..8], place = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "ملفات " + user);
        try
        {
            string folder = $@"Files\Users\{user}\Desktop";
            Put(folder + @"\a.txt", "from the kit"); Put(folder + @"\sub\b.txt", "b");
            var kit = new KitManifest(2, "OLD", "", "", DateTime.Now, "", "", 0, [], Personal: [new KitFiles(folder, "desktop", "Desktop", user, false, 2, 13), new KitFiles(@"Files\C\Windows", "root", "Windows", "", false, 0, 0)]);
            Assert.True(ShopKitStore.FilesBack(_dir, kit, _log, default), _log.Text);
            Assert.Equal("b", File.ReadAllText(Path.Combine(place, "Desktop", "sub", "b.txt")));

            File.WriteAllText(Path.Combine(place, "Desktop", "a.txt"), "mine is newer");
            for (int i = 0; i < 2; i++) Assert.True(ShopKitStore.FilesBack(_dir, kit, _log, default), _log.Text);       // and a third time adds no third copy
            Assert.Equal("mine is newer", File.ReadAllText(Path.Combine(place, "Desktop", "a.txt")));
            Assert.Equal("from the kit", File.ReadAllText(Path.Combine(place, "Desktop", "a (من الحقيبة).txt")));
            Assert.Equal(2, Directory.GetFiles(Path.Combine(place, "Desktop")).Length);

            Directory.CreateDirectory(At("moved"));                                  // the station on C: has the list, not the folders
            Assert.False(ShopKitStore.FilesBack(At("moved"), kit, _log, default));
            Put(@"Files\C\Windows\evil.dll", "x");
            Assert.False(ShopKitStore.FilesBack(_dir, kit, _log, default));
            Assert.False(File.Exists(@"C:\Windows\evil.dll"));
        }
        finally { if (Directory.Exists(place)) Directory.Delete(place, recursive: true); }
    }

    [Fact]
    public void Old_drivers_are_chosen_as_windows_does()
    {
        static KitDrivers.Found D(string inf, int year, params string[] ids) => new(inf, "x", ids.ToHashSet(StringComparer.OrdinalIgnoreCase), NetStickDoctor.NetClass, new DateTime(year, 1, 1), "1");
        var part = new PcPart(@"PCI\VEN_10EC&DEV_8168\1", "Ethernet", "Net", string.Empty, [@"PCI\VEN_10EC&DEV_8168&SUBSYS_E0001458&REV_15", @"PCI\VEN_10EC&DEV_8168&SUBSYS_E0001458", @"PCI\VEN_10EC&DEV_8168&REV_15", @"PCI\VEN_10EC&DEV_8168"], 28, "", "", "", null, "");
        var found = KitDrivers.For(part, [D("general", 2025, @"PCI\VEN_10EC&DEV_8168"), D("exact-old", 2019, @"PCI\VEN_10EC&DEV_8168&SUBSYS_E0001458"), D("exact", 2021, @"PCI\VEN_10EC&DEV_8168&SUBSYS_E0001458"), D("other", 2026, @"PCI\VEN_8086&DEV_1533")]);
        Assert.Equal(["exact", "exact-old", "general"], found.Select(f => f.Inf));
    }

    [Fact]
    public void This_pc_can_be_read()
    {
        var f = FormatCheck.Read();
        Assert.NotNull(f.Uefi);
        Assert.NotEmpty(f.Cpu);
        Assert.True(f.RamGb > 1, f.RamGb.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Assert.True(f.Build > 17000);
        var disk = Assert.Single(f.Disks, d => d.HasWindows);
        Assert.Contains(disk.Partitions, p => p is { Kind: PartitionKind.Windows, Letter: "C:" });
        Assert.True(disk.Bytes > 1L << 30);
        Assert.NotEmpty(FormatPlan.Evaluate(f));
        Assert.Contains("[امسحه]", FormatPlan.MapText(f), StringComparison.Ordinal);
    }
}

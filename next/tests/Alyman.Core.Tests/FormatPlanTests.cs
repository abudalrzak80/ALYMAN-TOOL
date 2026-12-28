using Alyman.Core.Pc;

namespace Alyman.Core.Tests;

public sealed class FormatPlanTests
{
    // ---------- the processor ----------

    [Theory]
    [InlineData("Intel(R) Core(TM) i5-8400 CPU @ 2.80GHz")]
    [InlineData("Intel(R) Core(TM) i7-9700K CPU @ 3.60GHz")]
    [InlineData("Intel(R) Core(TM) i5-10400F CPU @ 2.90GHz")]
    [InlineData("Intel(R) Core(TM) i7-1065G7 CPU @ 1.30GHz")]
    [InlineData("11th Gen Intel(R) Core(TM) i5-1135G7 @ 2.40GHz")]
    [InlineData("12th Gen Intel(R) Core(TM) i5-12400")]
    [InlineData("13th Gen Intel(R) Core(TM) i7-1365U")]
    [InlineData("Intel(R) Core(TM) i7-14700K")]
    [InlineData("Intel(R) Core(TM) m3-8100Y CPU @ 1.10GHz")]
    [InlineData("Intel(R) Core(TM) 5 120U")]
    [InlineData("Intel(R) Core(TM) Ultra 7 155H")]
    [InlineData("Intel(R) Pentium(R) Gold G5400 CPU @ 3.70GHz")]
    [InlineData("Intel(R) Pentium(R) Silver N5000 CPU @ 1.10GHz")]
    [InlineData("Intel(R) Celeron(R) N4020 CPU @ 1.10GHz")]
    [InlineData("Intel(R) Celeron(R) G4930 CPU @ 3.20GHz")]
    [InlineData("AMD Ryzen 5 2600 Six-Core Processor")]
    [InlineData("AMD Ryzen 7 2700X Eight-Core Processor")]
    [InlineData("AMD Ryzen 5 3600 6-Core Processor")]
    [InlineData("AMD Ryzen 3 3200G with Radeon Vega Graphics")]
    [InlineData("AMD Ryzen 5 3500U with Radeon Vega Mobile Gfx")]
    [InlineData("AMD Ryzen 7 5800X3D 8-Core Processor")]
    [InlineData("AMD Ryzen 5 PRO 4650G with Radeon Graphics")]
    [InlineData("AMD Ryzen AI 9 HX 370 w/ Radeon 890M")]
    [InlineData("AMD 3020e with Radeon Graphics")]
    [InlineData("AMD Athlon 3000G with Radeon Vega Graphics")]
    [InlineData("AMD Athlon Silver 3050U with Radeon Graphics")]
    public void Processors_of_microsofts_list(string name) => Assert.True(Windows11Cpu.Supported(name));

    [Theory]
    [InlineData("Intel(R) Core(TM) i5-7500 CPU @ 3.40GHz")]
    [InlineData("Intel(R) Core(TM) i7-6700K CPU @ 4.00GHz")]
    [InlineData("Intel(R) Core(TM) i5-4590 CPU @ 3.30GHz")]
    [InlineData("Intel(R) Core(TM) i3-2120 CPU @ 3.30GHz")]
    [InlineData("Intel(R) Core(TM) i7 CPU         920  @ 2.67GHz")]
    [InlineData("Intel(R) Core(TM) i5 CPU       M 520  @ 2.40GHz")]
    [InlineData("Intel(R) Core(TM) m3-7Y30 CPU @ 1.00GHz")]
    [InlineData("Intel(R) Core(TM)2 Quad CPU    Q6600  @ 2.40GHz")]
    [InlineData("Intel(R) Pentium(R) CPU G4560 @ 3.50GHz")]
    [InlineData("Intel(R) Pentium(R) CPU N4200 @ 1.10GHz")]
    [InlineData("Intel(R) Celeron(R) CPU N3350 @ 1.10GHz")]
    [InlineData("AMD Ryzen 5 1600 Six-Core Processor")]
    [InlineData("AMD Ryzen 5 2400G with Radeon Vega Graphics")]
    [InlineData("AMD Ryzen 5 2500U with Radeon Vega Mobile Gfx")]
    [InlineData("AMD FX(tm)-8350 Eight-Core Processor")]
    [InlineData("AMD A10-7850K Radeon R7, 12 Compute Cores 4C+8G")]
    [InlineData("AMD Athlon(tm) II X2 250 Processor")]
    public void Processors_that_are_not_on_it(string name) => Assert.False(Windows11Cpu.Supported(name));

    [Theory]
    [InlineData("Intel(R) Core(TM) i7-7820HQ CPU @ 2.90GHz")]      // on the list for some PCs only
    [InlineData("Intel(R) Core(TM) i9-7900X CPU @ 3.30GHz")]
    [InlineData("Intel(R) Xeon(R) CPU E5-2680 v4 @ 2.40GHz")]
    [InlineData("Intel(R) Celeron(R) CPU 3867U @ 1.80GHz")]
    [InlineData("Intel(R) N100")]
    [InlineData("AMD Athlon 200GE with Radeon Vega Graphics")]
    [InlineData("AMD EPYC 7302 16-Core Processor")]
    [InlineData("AMD Ryzen Threadripper 2950X 16-Core Processor")]
    [InlineData("QEMU Virtual CPU version 2.5+")]
    [InlineData("")]
    [InlineData(null)]
    public void A_name_that_does_not_settle_it_is_never_guessed(string? name) => Assert.Null(Windows11Cpu.Supported(name));

    // ---------- the rest ----------

    private const long Gb = 1L << 30, Mb = 1L << 20;

    private static PlanDisk System(bool? gpt = true, params PlanPartition[] more) => new(0, "SSD 500", 465 * Gb, gpt, false,
        [new(1, 100 * Mb, "", PartitionKind.Efi), new(2, 16 * Mb, "", PartitionKind.Reserved), new(3, 200 * Gb, "C:", PartitionKind.Windows), new(4, 600 * Mb, "", PartitionKind.Recovery), .. more]);

    private static FormatFacts Good(PlanDisk? disk = null) =>
        new(true, 20, true, 16, "AMD Ryzen 5 3600 6-Core Processor", 19044, "IoTEnterpriseS", "OEM_NONSLP", true, "Professional", [disk ?? System()], [], string.Empty);

    private static ReadinessRow Row(FormatFacts f, string key) => FormatPlan.Evaluate(f).Single(r => r.Key == key);

    [Fact]
    public void A_pc_that_has_everything_is_ready()
    {
        var rows = FormatPlan.Evaluate(Good());
        Assert.All(rows, r => Assert.Equal(Readiness.Ok, r.Level));
        Assert.Equal(Readiness.Ok, FormatPlan.Verdict(rows).Level);
    }

    [Fact]
    public void What_the_setup_would_refuse_comes_first()
    {
        Assert.Equal(Readiness.Warn, Row(Good() with { Tpm = 0 }, "tpm").Level);
        Assert.Contains("fTPM", Row(Good() with { Tpm = 0 }, "tpm").Fix, StringComparison.Ordinal);
        Assert.Equal(Readiness.Warn, Row(Good() with { Tpm = 12 }, "tpm").Level);
        Assert.Equal(Readiness.Info, Row(Good() with { Tpm = null }, "tpm").Level);
        Assert.Equal(Readiness.Warn, Row(Good() with { Uefi = false }, "uefi").Level);
        Assert.Equal(Readiness.Warn, Row(Good() with { Cpu = "Intel(R) Core(TM) i5-4590 CPU @ 3.30GHz" }, "cpu").Level);
        Assert.Equal(Readiness.Warn, Row(Good() with { RamGb = 2 }, "ram").Level);
        Assert.Equal(Readiness.Info, Row(Good() with { SecureBoot = false }, "secureboot").Level);      // it has to be able to, no more
        Assert.Equal(Readiness.Warn, Row(Good() with { LockedDrives = ["D:"] }, "bitlocker").Level);

        var two = FormatPlan.Verdict(FormatPlan.Evaluate(Good() with { Tpm = 0, Uefi = false }));
        Assert.Equal(Readiness.Warn, two.Level);
        Assert.Contains("2", two.Text, StringComparison.Ordinal);
        Assert.Equal(Readiness.Info, FormatPlan.Verdict(FormatPlan.Evaluate(Good() with { SecureBoot = false })).Level);
    }

    [Theory]
    [InlineData("IoTEnterpriseS", "OEM_NONSLP", true, "", Readiness.Info, "LTSC")]          // its key is for nothing else
    [InlineData("IoTEnterpriseS", "OEM_NONSLP", true, "Professional OEM:DM", Readiness.Ok, "باللوحة")]
    [InlineData("Professional", "RETAIL", true, "", Readiness.Ok, "مفعّل")]
    [InlineData("Professional", "RETAIL", false, "", Readiness.Info, "ما في رخصة")]
    [InlineData("Professional", "VOLUME_KMSCLIENT", true, "", Readiness.Info, "Volume")]
    [InlineData("Core", "OEM_DM", true, "Core OEM:DM", Readiness.Info, "Core")]
    public void The_licence_is_told_as_it_is(string edition, string channel, bool on, string board, Readiness level, string word)
    {
        var row = Row(Good() with { Edition = edition, Channel = channel, Activated = on, BoardKey = board }, "licence");
        Assert.Equal(level, row.Level);
        Assert.Contains(word, row.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void Files_beside_windows_are_never_marked_for_wiping()
    {
        var f = Good(System(true, new PlanPartition(5, 264 * Gb, "D:", PartitionKind.Data)))
            with { Disks = [System(true, new PlanPartition(5, 264 * Gb, "D:", PartitionKind.Data)), new(1, "HDD", 931 * Gb, true, false, [new(1, 931 * Gb, "F:", PartitionKind.Data)])] };
        var map = FormatPlan.Map(f);
        Assert.Equal([1, 2, 3, 4], map.Where(l => l.Wipe).Select(l => l.Partition));
        Assert.All(map.Where(l => l.Letter is "D:" or "F:"), l => Assert.False(l.Wipe));
        Assert.Contains("D:", Row(f, "samedisk").Detail, StringComparison.Ordinal);
        Assert.Equal(Readiness.Ok, Row(f, "disk").Level);

        string text = FormatPlan.MapText(f);
        Assert.Contains("[امسحه]     Partition 3", text, StringComparison.Ordinal);
        Assert.Contains("[لا تلمسه]  Partition 5", text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_disk_that_must_become_gpt_takes_its_other_partitions_with_it()
    {
        PlanDisk Mbr(params PlanPartition[] more) => new(0, "HDD", 465 * Gb, false, false, [new(1, 500 * Mb, "", PartitionKind.Reserved), new(2, 200 * Gb, "C:", PartitionKind.Windows), .. more]);
        Assert.Equal(Readiness.Info, Row(Good(Mbr()), "disk").Level);
        var both = Good(Mbr(new PlanPartition(3, 265 * Gb, "D:", PartitionKind.Data)));
        Assert.Equal(Readiness.Warn, Row(both, "disk").Level);
        Assert.Contains("mbr2gpt", Row(both, "disk").Fix, StringComparison.Ordinal);
        Assert.All(FormatPlan.Map(both), l => Assert.True(l.Wipe));
        Assert.DoesNotContain(FormatPlan.Evaluate(both), r => r.Key == "samedisk");      // said once, not twice
    }

    [Fact]
    public void Boot_files_on_another_disk_are_told()
    {
        var f = Good() with
        {
            Disks = [new(0, "HDD", 931 * Gb, true, false, [new(1, 100 * Mb, "", PartitionKind.Efi), new(2, 900 * Gb, "D:", PartitionKind.Data)]),
                new(1, "SSD", 465 * Gb, true, false, [new(1, 464 * Gb, "C:", PartitionKind.Windows)])],
        };
        Assert.Equal(Readiness.Info, Row(f, "bootdisk").Level);
    }

    [Theory]
    [InlineData(0, "0 MB"), InlineData(1000, "1 MB"), InlineData(104857600, "100 MB"), InlineData(1610612736, "1.5 GB"), InlineData(500107862016, "466 GB")]
    public void Sizes_read_as_the_setup_shows_them(long bytes, string text) => Assert.Equal(text, FormatPlan.Size(bytes));

    [Fact]
    public void The_steps_never_let_the_kit_and_windows_share_a_stick()
    {
        var before = FormatPlan.Steps[0].Steps;
        Assert.Contains(before, s => s.Contains("فلاشة تانية", StringComparison.Ordinal) && s.Contains("بتمسح", StringComparison.Ordinal));
        Assert.Equal(3, FormatPlan.Steps.Count);
    }

    // ---------- the kit's rules ----------

    [Theory]
    [InlineData("Drivers", true), InlineData("Tools", true), InlineData("Portable", true), InlineData("Screenshots", true), InlineData("Claude", true)]
    [InlineData("logs", false), InlineData("Logs", false), InlineData("Temp", false), InlineData("NetStick", false), InlineData("DriverBackup", false), InlineData("ALYMAN-Kit_X_2026-12-10_1430", false)]
    public void Folders_of_the_station_that_travel(string name, bool goes) => Assert.Equal(goes, KitRules.TakesFolder(name));

    [Theory]
    [InlineData("settings.json", true), InlineData("shop-tools.json", true), InlineData("my notes.txt", true)]
    [InlineData("update-private-key.txt", false)]
    [InlineData("ALYMAN.exe", false), InlineData("ALYMAN.exe.old", false), InlineData("ALYMAN.exe.next", false), InlineData("kit.json", false), InlineData("kit-files.txt", false)]
    public void Files_of_the_station_that_travel(string name, bool goes) => Assert.Equal(goes, KitRules.TakesFile(name));

    [Theory]
    [InlineData(@"Files\Desktop\صورة.jpg", true), InlineData("ALYMAN.exe", true)]
    [InlineData(@"..\x", false), InlineData(@"a\..\..\x", false), InlineData(@"C:\Windows\x", false), InlineData(@"\x", false), InlineData(@"a\\b", false), InlineData("a/b", false), InlineData("", false), InlineData(null, false)]
    public void Only_a_path_inside_the_kit_counts(string? path, bool ok) => Assert.Equal(ok, KitRules.IsInside(path));

    [Fact]
    public void The_list_comes_back_as_it_was_written_and_nothing_else_does()
    {
        string a = new('A', 64), b = new('B', 64);
        var files = new List<KitFile> { new(a, 5, @"Tools\x.exe"), new(b, 5_000_000_000, @"Files\Desktop\ملف كبير.zip") };
        Assert.Equal(files.OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase), KitRules.ReadList(KitRules.WriteList(files)));
        Assert.Empty(KitRules.ReadList(a + "\t5\t..\\..\\Windows\\x.dll\n" + a + "\t-5\tx\n" + "zz\t5\tx\n" + a + " 5 x\n"));
        Assert.Empty(KitRules.ReadList(null));
    }

    [Fact]
    public void Own_folders_have_one_place_each_in_the_kit()
    {
        WipedItem I(string kind, string name = "", string user = "ali", bool mine = true) => new("k1", kind, name, user, mine, @"C:\x", 1, 1, 0);
        Assert.Equal(@"Files\Desktop", KitRules.FolderFor(I("desktop")));
        Assert.Equal(@"Files\Users\sami\Desktop", KitRules.FolderFor(I("desktop", user: "sami", mine: false)));
        Assert.Equal(@"Files\Home\Odin", KitRules.FolderFor(I("home", "Odin")));
        Assert.Equal(@"Files\C\Firmware", KitRules.FolderFor(I("root", "Firmware", "", false)));
        Assert.Equal(@"Files\C-Files", KitRules.FolderFor(I("files", "", "", false)));
        Assert.Equal(@"Files\Home-Files", KitRules.FolderFor(I("homefiles", "")));
        Assert.Equal(@"Files\Users\sami\Home-Files", KitRules.FolderFor(I("homefiles", "", "sami", false)));
        Assert.All(KitRules.KnownKinds, k => Assert.True(KitRules.IsInside(KitRules.FolderFor(I(k)))));
    }

    [Theory]
    [InlineData("Realtek PCIe GbE Family Controller", "Realtek PCIe GbE Family Controller")]
    [InlineData("Intel(R) Ethernet Connection (7) I219-V", "Intel R Ethernet Connection 7 I219-V")]
    [InlineData(@"..\..\x", "x")]
    [InlineData("كرت الشبكة", "Driver")]
    [InlineData(null, "Driver")]
    public void A_part_has_a_folder_name_the_setup_can_show(string? name, string folder) => Assert.Equal(folder, KitRules.SafeName(name));

    [Theory]
    [InlineData("Windows", true), InlineData("Program Files (x86)", true), InlineData("$WINDOWS.~BT", true), InlineData("Firmware", false), InlineData("SP_Flash_Tool", false)]
    public void What_lies_at_the_root_of_the_drive(string name, bool windows) => Assert.Equal(windows, KitRules.IsOfWindows(name));

    [Fact]
    public void Old_drivers_wait_only_for_things_that_are_plugged_in()
    {
        Assert.True(KitRules.IsForPlugged(new HashSet<string> { @"USB\VID_0403&PID_6001", @"FTDIBUS\COMPORT&VID_0403&PID_6001" }));
        Assert.False(KitRules.IsForPlugged(new HashSet<string> { @"PCI\VEN_10DE&DEV_1C82" }));
        Assert.False(KitRules.IsForPlugged(new HashSet<string> { @"USB\VID_0403&PID_6001", @"ACPI\PNP0501" }));
        Assert.False(KitRules.IsForPlugged(new HashSet<string>()));
    }

    [Theory]
    [InlineData(19044, 19045, true), InlineData(26200, 26300, true), InlineData(19044, 26300, false), InlineData(26300, 19045, false), InlineData(0, 26300, false)]
    public void All_drivers_go_back_only_on_the_same_windows(int from, int to, bool same) => Assert.Equal(same, ShopKit.SameWindows(from, to));

    [Fact]
    public void An_old_kit_says_its_windows_in_its_name()
    {
        var old = new KitManifest(1, "OLD", "OLD|1", "Windows 10 22H2 (build 19045)", DateTime.Now, "11.10.0", "", 0, []);
        Assert.Equal(19045, ShopKit.BuildOf(old));
        Assert.Equal(26300, ShopKit.BuildOf(old with { Build = 26300 }));
        Assert.Equal(0, ShopKit.BuildOf(old with { Windows = "?" }));
        Assert.False(old.Complete);
    }
}

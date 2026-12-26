using Alyman.Core;
using Alyman.Core.Makers;
using Alyman.Core.Pc;
using Alyman.Windows;

namespace Alyman.Windows.Tests;

/// <summary>The PC makers' own sites and their real packages, on a real Windows, where it is asked for.</summary>
[Collection("the driver store of this Windows")]      // one after the other: each looks at what it added there
public sealed class MakerStoreTests : IDisposable
{
    private sealed class Log : IJobLog
    {
        public List<string> Lines { get; } = [];
        public void Write(LogKind kind, string text) { lock (Lines) Lines.Add(kind + ": " + text); Console.WriteLine(text); }
    }

    private static bool Asked => OperatingSystem.IsWindows() && Environment.GetEnvironmentVariable("ALYMAN_REAL_DRIVERS") is { Length: > 0 };

    private readonly string _root = Directory.CreateTempSubdirectory("alyman-maker-").FullName;
    public void Dispose() { try { Directory.Delete(_root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }

    private static PcPart Missing(string name, params string[] ids) => new(ids[0] + @"\TEST", name, string.Empty, string.Empty, ids, 28, string.Empty, string.Empty, string.Empty, null, string.Empty);
    private static PcPart Pci(string name, string chip, string subsys, string rev) =>
        Missing(name, @"PCI\" + chip + "&SUBSYS_" + subsys + "&REV_" + rev, @"PCI\" + chip + "&SUBSYS_" + subsys, @"PCI\" + chip + "&REV_" + rev, @"PCI\" + chip);
    private static PcPart Usb(string name, string id, string rev) => Missing(name, @"USB\" + id + "&REV_" + rev, @"USB\" + id);

    [Fact]
    public void This_pcs_model_is_read()
    {
        if (!OperatingSystem.IsWindows()) return;
        var m = MakerSite.Model();
        Console.WriteLine(m);
        Assert.Equal(m.Maker == PcMaker.None, m.Code.Length == 0 && m.Name.Length == 0);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task A_list_is_read_out_of_a_cabinet_with_one_file_and_with_two(int files)
    {
        if (!OperatingSystem.IsWindows()) return;
        string xml = Path.Combine(_root, "The List.xml"), other = Path.Combine(_root, "readme.txt"), plan = Path.Combine(_root, "plan.ddf"), cab = Path.Combine(_root, "index.cab");
        File.WriteAllText(xml, "<List>" + new string('x', 5000) + "</List>");
        File.WriteAllText(other, "read me");
        File.WriteAllLines(plan, [".Set CabinetNameTemplate=index.cab", ".Set DiskDirectoryTemplate=\"" + _root + "\"", ".Set Cabinet=on", ".Set Compress=on", .. new[] { other, xml }.Skip(2 - files).Select(f => "\"" + f + "\"")]);
        using (var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("makecab.exe", ["/F", plan]) { WorkingDirectory = _root, UseShellExecute = false, CreateNoWindow = true })!)
            await p.WaitForExitAsync();
        Assert.True(File.Exists(cab));
        string got = await MakerSite.XmlOfAsync(cab, CancellationToken.None);
        Assert.Equal(await File.ReadAllTextAsync(xml), await File.ReadAllTextAsync(got));
    }

    public static TheoryData<PcMaker, string, string> Models => new() { { PcMaker.Dell, "0816", "Latitude 5490" }, { PcMaker.Dell, "", "Latitude 5490" }, { PcMaker.Hp, "8723", "HP ProBook 450 G7" }, { PcMaker.Lenovo, "20L5", "20L5CTO1WW" } };

    private static PcPart[] PartsOf(PcMaker maker) => maker switch
    {
        PcMaker.Dell => [Usb("Bluetooth", "VID_8087&PID_0AAA", "0002"), Pci("LAN", "VEN_8086&DEV_15D8", "08161028", "21"), Missing("Intel HID events", @"ACPI\VEN_INT&DEV_33D5", @"ACPI\INT33D5", "*INT33D5")],
        PcMaker.Hp => [Missing("Intel HID events", @"ACPI\VEN_INT&DEV_33D5", @"ACPI\INT33D5", "*INT33D5"), Usb("Bluetooth", "VID_8087&PID_0026", "0002"), Usb("Smart card", "VID_058F&PID_9540", "0120"), Usb("Fingerprint", "VID_06CB&PID_00C4", "0000")],
        _ => [Pci("LAN", "VEN_8086&DEV_15D8", "225D17AA", "21"), Usb("Card reader", "VID_0BDA&PID_0316", "0204"), Missing("Power management", @"ACPI\VEN_LEN&DEV_0268", @"ACPI\LEN0268", "*LEN0268")],
    };

    /// <summary>The model's list, the package for each part, its sum, what is in it, and Microsoft's signature on the driver.</summary>
    [Theory]
    [MemberData(nameof(Models))]
    public async Task The_makers_site_has_signed_drivers_for_a_models_parts(PcMaker maker, string code, string name)
    {
        if (!Asked) return;
        var log = new Log();
        var model = new PcModel(maker, code, name);
        using var store = new MakerStore(_root);
        foreach (int build in new[] { 19045, 26100 })
        {
            var all = await MakerSite.PackagesAsync(model, log, CancellationToken.None, build);
            Assert.NotNull(all);
            Console.WriteLine($"{model} on {build}: {all.Count} packages");
            Assert.True(all.Count >= 10, "only " + all.Count);
            int good = 0;
            var parts = PartsOf(maker);
            foreach (var part in parts)
            {
                var tries = new MakerTries(MakerPackages.Worth(part, all, build));
                while (tries.Next() is { } p)
                {
                    var look = await store.LookAsync(p, part, build, log, CancellationToken.None);
                    Console.WriteLine($"  {part.Name}: {p.Title} [{p.Id}] -> " + (look is var (c, n) ? $"{string.Join(", ", c.Drivers.Select(Path.GetFileName))} + {c.Extras.Count} of {n} INFs, named {c.Named}" : "could not be opened"));
                    if (look is { Choice.Drivers.Count: > 0 }) { good++; break; }
                    if (look is { Choice.Named: false }) tries.NotForPart(p);
                }
            }
            // the lists change; that most parts are served does not
            Assert.True(good >= parts.Length - 1, $"{good} of {parts.Length} on {build}\n" + string.Join('\n', log.Lines));
        }
        store.Dispose();
        Assert.Empty(Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories));      // nothing of the packages stays
    }

    /// <summary>Windows takes the driver out of the maker's package; for a part that still does not work with it, it is taken out again.</summary>
    [Fact]
    public async Task A_makers_driver_goes_into_windows_and_one_that_does_not_help_comes_out()
    {
        if (!Asked) return;
        var log = new Log();
        var before = PcCatalog.StoreNames()!;
        using (var store = new MakerStore(_root))
        {
            // a part that is not in this machine: it can never start to work
            var (outcome, restart) = await store.FixAsync(new PcModel(PcMaker.Lenovo, "20L5", "20L5CTO1WW"), PartsOf(PcMaker.Lenovo)[0], () => Task.FromResult<int?>(28), log, CancellationToken.None);
            Assert.Equal((WebOutcome.Failed, false), (outcome, restart));
        }
        Assert.Contains(log.Lines, l => l.Contains("شلته من ويندوز", StringComparison.Ordinal));      // so Windows had taken it
        Assert.Empty(PcCatalog.StoreNames()!.Except(before, StringComparer.OrdinalIgnoreCase));
        Assert.Empty(Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories));
        // a part the maker has nothing for: nothing is downloaded
        using var none = new MakerStore(_root);
        Assert.Equal((WebOutcome.NotFound, false), await none.FixAsync(new PcModel(PcMaker.Lenovo, "20L5", "20L5CTO1WW"), Pci("none", "VEN_FFFE&DEV_FFFE", "00000000", "00"), () => Task.FromResult<int?>(28), log, CancellationToken.None));
    }
}

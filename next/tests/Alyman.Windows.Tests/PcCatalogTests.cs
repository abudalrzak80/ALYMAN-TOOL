using Alyman.Core;
using Alyman.Core.Drivers;
using Alyman.Core.Pc;
using Alyman.Windows;

namespace Alyman.Windows.Tests;

/// <summary>The PC's own parts on a real Windows; and, where it is asked for, the real library and its real packages.</summary>
[Collection("the driver store of this Windows")]      // one after the other: each looks at what it added there
public sealed class PcCatalogTests
{
    private sealed class Log : IJobLog
    {
        public List<string> Lines { get; } = [];
        public void Write(LogKind kind, string text) { lock (Lines) Lines.Add(kind + ": " + text); Console.WriteLine(text); }
    }

    private static bool Asked => OperatingSystem.IsWindows() && Environment.GetEnvironmentVariable("ALYMAN_REAL_DRIVERS") is { Length: > 0 };

    private static PcPart Missing(string name, params string[] ids) => new(ids[0] + @"\TEST", name, string.Empty, string.Empty, ids, 28, string.Empty, string.Empty, string.Empty, null, string.Empty);

    [Fact]
    public void Every_part_of_this_pc_is_read_with_its_driver()
    {
        if (!OperatingSystem.IsWindows()) return;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var parts = PcCatalog.ReadParts();
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(10), "took " + clock.Elapsed);
        Assert.True(parts.Count > 10, "only " + parts.Count);
        Assert.Contains(parts, p => p.Ids.Count > 0 && p.Name.Length > 0);
        var driven = parts.Where(p => p.Inf.Length > 0).ToList();
        Assert.True(driven.Count > 5, "only " + driven.Count + " with a driver");
        Assert.All(driven, p => Assert.EndsWith(".inf", p.Inf, StringComparison.OrdinalIgnoreCase));
        Assert.Contains(driven, p => p.Version.Length > 0 && p.Provider.Length > 0 && p.MatchedId.Length > 0);
        // Windows' own drivers carry the date it gives them all
        Assert.Contains(driven, p => p.Date is { Year: 2006, Month: 6 });
        Assert.All(driven.Where(p => p.Date is not null), p => Assert.InRange(p.Date!.Value.Year, 1960, 2100));
        Assert.Null(DeviceProps.Part(@"USB\VID_FFFF&PID_FFFF\NOT_THERE"));
    }

    [Fact]
    public async Task The_library_has_drivers_for_common_parts_and_none_for_what_does_not_exist()
    {
        if (!Asked) return;
        var log = new Log();
        PcPart[] parts =
        [
            Missing("LAN", @"PCI\VEN_10EC&DEV_8168&SUBSYS_E0001458&REV_16", @"PCI\VEN_10EC&DEV_8168&SUBSYS_E0001458", @"PCI\VEN_10EC&DEV_8168&REV_16", @"PCI\VEN_10EC&DEV_8168"),
            Missing("WiFi", @"PCI\VEN_8086&DEV_A0F0&SUBSYS_00748086&REV_20", @"PCI\VEN_8086&DEV_A0F0&SUBSYS_00748086", @"PCI\VEN_8086&DEV_A0F0"),
            Missing("USB LAN", @"USB\VID_0BDA&PID_8153&REV_3100", @"USB\VID_0BDA&PID_8153"),
            Missing("nothing", @"PCI\VEN_FFFE&DEV_FFFE&SUBSYS_00000000&REV_00", @"PCI\VEN_FFFE&DEV_FFFE"),
        ];
        var scan = await PcCatalog.ScanAsync(parts, log, CancellationToken.None);
        Assert.NotNull(scan);
        var (found, unanswered) = scan.Value;
        Assert.Equal(0, unanswered);
        Assert.Equal(["LAN", "USB LAN", "WiFi"], found.Select(f => f.Device).Order(StringComparer.Ordinal));
        Assert.All(found, f => { Assert.Equal("Net", f.Class); Assert.Equal(UpdateAdvice.Recommended, f.Advice); Assert.Equal(DriverSource.Catalog, f.Source); Assert.NotEmpty(f.NewVersion); });
    }

    /// <summary>The library refuses questions that come too fast; a whole laptop after a format asks for hundreds of pages.</summary>
    [Fact]
    public async Task A_laptop_without_any_driver_is_answered_to_the_last_part()
    {
        if (!Asked) return;
        static PcPart Pci(string name, string chip, string subsys, string rev) =>
            Missing(name, @"PCI\" + chip + "&SUBSYS_" + subsys + "&REV_" + rev, @"PCI\" + chip + "&SUBSYS_" + subsys, @"PCI\" + chip + "&REV_" + rev, @"PCI\" + chip);
        PcPart[] parts =
        [
            Pci("LAN", "VEN_10EC&DEV_8168", "E0001458", "16"), Pci("LAN Intel", "VEN_8086&DEV_15BC", "860F1043", "10"), Pci("WiFi Intel", "VEN_8086&DEV_2723", "00848086", "1A"),
            Pci("WiFi Realtek", "VEN_10EC&DEV_C821", "C82110EC", "00"), Pci("WiFi Broadcom", "VEN_14E4&DEV_43A0", "061914E4", "03"), Pci("WiFi MediaTek", "VEN_14C3&DEV_7961", "796114C3", "00"),
            Pci("Intel HD 630", "VEN_8086&DEV_5912", "D0001458", "04"), Pci("GTX 1050 Ti", "VEN_10DE&DEV_1C82", "37471458", "A1"), Pci("RX 580", "VEN_1002&DEV_67DF", "E3871DA2", "E7"),
            Pci("Intel ME", "VEN_8086&DEV_A2BA", "50011458", "00"), Pci("Intel SMBus", "VEN_8086&DEV_A2A3", "50011458", "00"), Pci("Card reader", "VEN_10EC&DEV_522A", "387A17AA", "01"),
            Pci("none 1", "VEN_1022&DEV_1484", "14841022", "00"), Pci("none 2", "VEN_1217&DEV_8621", "00021179", "01"), Pci("none 3", "VEN_168C&DEV_0036", "0300168C", "01"),
            Missing("USB LAN", @"USB\VID_0BDA&PID_8153&REV_3100", @"USB\VID_0BDA&PID_8153"), Missing("Bluetooth", @"USB\VID_8087&PID_0026&REV_0002", @"USB\VID_8087&PID_0026"),
            Missing("CH340", @"USB\VID_1A86&PID_7523&REV_0264", @"USB\VID_1A86&PID_7523"),
            Missing("Sound", @"HDAUDIO\FUNC_01&VEN_10EC&DEV_0887&SUBSYS_1458A182&REV_1003", @"HDAUDIO\FUNC_01&VEN_10EC&DEV_0887&SUBSYS_1458A182"),
        ];
        var log = new Log();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var scan = await PcCatalog.ScanAsync(parts, log, CancellationToken.None);
        Console.WriteLine("whole laptop: " + scan?.Found.Count + " of " + parts.Length + " in " + clock.Elapsed.TotalSeconds.ToString("0", System.Globalization.CultureInfo.InvariantCulture) + " s");
        foreach (var f in scan?.Found ?? []) Console.WriteLine("  " + f.Device + "  " + f.NewVersion + "  " + f.Class);
        Assert.NotNull(scan);
        // the build machines share their addresses with many others: some days the library refuses them for longer than anybody waits.
        // Then the scan has to say so, for every part it does not know about
        if (scan.Value.Unanswered > 0)
        {
            Assert.Contains(log.Lines, l => l.Contains("طلبت نستنّى", StringComparison.Ordinal));
            Console.WriteLine("::warning::the library kept refusing this machine, unanswered: " + scan.Value.Unanswered);
        }
        Assert.InRange(scan.Value.Unanswered, 0, 3);
        Assert.True(scan.Value.Found.Count + scan.Value.Unanswered >= 12, "only " + scan.Value.Found.Count);
    }

    [Fact]
    public async Task A_real_package_is_downloaded_checked_and_accepted_by_windows()
    {
        if (!Asked) return;
        var log = new Log();
        var part = Missing("USB LAN", @"USB\VID_0BDA&PID_8153&REV_3100", @"USB\VID_0BDA&PID_8153");
        var scan = (await PcCatalog.ScanAsync([part], log, CancellationToken.None))!.Value;
        if (scan.Unanswered > 0)
        {
            // refused for longer than anybody waits, as in the test above: then the scan has to have said so
            Assert.Contains(log.Lines, l => l.Contains("طلبت نستنّى", StringComparison.Ordinal));
            Console.WriteLine("::warning::the library kept refusing this machine: its package was not tried");
            return;
        }
        var update = Assert.Single(scan.Found);
        string root = Directory.CreateTempSubdirectory("alyman-pc-").FullName;
        try
        {
            var package = await PcCatalog.FetchAsync(update, [part], Path.Combine(root, "0"), log, CancellationToken.None);
            Assert.True(package is { Infs.Count: > 0 }, string.Join('\n', log.Lines));
            foreach (var inf in package!.Infs)
            {
                var r = await ProcessRunner.RunAsync(Path.Combine(Environment.SystemDirectory, "pnputil.exe"), ["/add-driver", inf, "/install"], TimeSpan.FromMinutes(3), ProcessRunner.Oem, CancellationToken.None);
                Assert.True(InstallResult.PnpAddOk(r.ExitCode), r.ExitCode + "\n" + string.Join('\n', r.Lines));
            }
            // the same package for another kind of part is not given to Windows
            var sound = part with { ClassGuid = "{4d36e96c-e325-11ce-bfc1-08002be10318}" };
            Assert.Empty(PcCatalog.InfsFor(Path.Combine(root, "0"), [sound], log));
            // and a part that is not there gets nothing
            var (ok, bad, _) = await PcCatalog.InstallAsync(root, [update], log, CancellationToken.None);
            Assert.Equal((0, 1), (ok, bad));
        }
        finally { try { Directory.Delete(root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
    }

    [Fact]
    public async Task This_very_pc_is_looked_through_to_the_end()
    {
        if (!Asked) return;
        var log = new Log();
        var parts = PcCatalog.ReadParts();
        foreach (var p in parts.Where(p => PcParts.Need(p) != PartNeed.None)) Console.WriteLine(PcParts.Need(p) + "  " + p.Class + "  " + p.Name + "  " + p.Ids[0] + "  " + p.Inf + " " + p.Version);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var scan = await PcCatalog.ScanAsync(parts, log, CancellationToken.None);
        Assert.NotNull(scan);
        var found = scan.Value.Found;
        Assert.True(clock.Elapsed < TimeSpan.FromMinutes(4), "took " + clock.Elapsed);
        foreach (var f in found) Console.WriteLine(f.Advice + "  " + f.Device + "  " + f.CurrentVersion + " -> " + f.NewVersion + "  " + f.HardwareId);
        Assert.All(found, f => Assert.True(PcDrivers.IsNewer(f) || f.Code != 0, f.Title));
    }

    [Fact]
    public async Task A_real_update_goes_in_and_comes_out_again()
    {
        if (!Asked) return;
        var log = new Log();
        var offer = (await PcCatalog.ScanAsync(PcCatalog.ReadParts(), log, CancellationToken.None))!.Value.Found.FirstOrDefault(f => f.Code == 0);
        if (offer is null) { Console.WriteLine("nothing to update on this machine"); return; }
        var was = offer.Parts!.Select(DeviceProps.Part).OfType<PcPart>().ToList();
        string root = Directory.CreateTempSubdirectory("alyman-up-").FullName;
        try
        {
            var before = PcCatalog.StoreNames()!;
            var (ok, bad, restart) = await PcCatalog.InstallAsync(root, [offer], log, CancellationToken.None);
            var added = PcCatalog.StoreNames()!.Except(before, StringComparer.OrdinalIgnoreCase).ToList();
            var now = was.Select(p => DeviceProps.Part(p.InstanceId)).ToList();
            foreach (var n in now) Console.WriteLine("after install: " + n?.Name + "  code " + n?.Code + "  " + n?.Inf + " " + n?.Version + "  restart " + restart);
            Assert.True((ok, bad) == (1, 0), string.Join('\n', log.Lines));
            Assert.NotEmpty(added);
            if (!restart) Assert.All(now, n => { Assert.Equal(0, n?.Code); Assert.Equal(offer.NewVersion, n?.Version); });
            Assert.Empty(Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories));      // nothing of the download stays

            // the way back, as when the part had stopped working
            Assert.True(await PcCatalog.TakeOutAsync(added, was));
            foreach (var p in was)
            {
                var back = DeviceProps.Part(p.InstanceId);
                Console.WriteLine("after the way back: " + back?.Name + "  code " + back?.Code + "  " + back?.Inf + " " + back?.Version);
                Assert.Equal((0, p.Version, p.Inf), (back?.Code ?? -1, back?.Version, back?.Inf));
            }
            Assert.Empty(PcCatalog.StoreNames()!.Except(before, StringComparer.OrdinalIgnoreCase));
        }
        finally { try { Directory.Delete(root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
    }
}

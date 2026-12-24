using Alyman.Core;
using Alyman.Core.Pc;
using Alyman.Windows;

namespace Alyman.Windows.Tests;

/// <summary>Drivers that came with tools elsewhere on the PC: found by the device, then kept in the vault once they work.</summary>
public sealed class PcInfIndexTests : IDisposable
{
    private sealed class Log : IJobLog { public List<string> Lines { get; } = []; public void Write(LogKind kind, string text) => Lines.Add(text); }

    private readonly string _root = Path.Combine(Path.GetTempPath(), "alyman-pc-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true); }

    private const string SpdInf = """
        [Version]
        Signature="$WINDOWS NT$"
        Class=Ports
        [Manufacturer]
        %Mfg%=Spd,NTamd64
        [Spd.NTamd64]
        %Diag%=Install, USB\VID_1782&PID_4D00
        %Diag2%=Install, USB\VID_1782&PID_4D01&MI_00
        [Strings]
        Mfg="Unisoc"
        Diag="SPRD U2S Diag"
        Diag2="SPRD Diag"
        """;

    private string Put(string rel, string text)
    {
        string f = Path.Combine(_root, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(f)!);
        File.WriteAllText(f, text);
        return f;
    }

    [Fact]
    public void Infs_in_tool_folders_are_indexed_and_found_by_the_device()
    {
        string spd = Put(Path.Combine("tools", "SPD_Upgrade_Tool", "Driver", "x64", "sprd_diag.inf"), SpdInf);
        Put(Path.Combine("tools", "notes", "readme.inf"), "[Version]\nSignature=\"$WINDOWS NT$\"\n");           // names no device
        Put(Path.Combine("station", "Drivers", "same.inf"), SpdInf);                                              // the station is searched elsewhere
        Put(Path.Combine("tools", "app", "node_modules", "x", "dev.inf"), SpdInf);                                // never inside package caches

        var index = PcInfIndex.Build([_root], [Path.Combine(_root, "station")], TimeSpan.FromSeconds(20), CancellationToken.None);
        Assert.Equal([spd], PcInfIndex.Find(index, AutoHeal.Keys([@"USB\VID_1782&PID_4D00&REV_0100"])));
        Assert.Equal([spd], PcInfIndex.Find(index, AutoHeal.Keys([@"USB\VID_1782&PID_4D01&MI_00"])));
        Assert.Empty(PcInfIndex.Find(index, AutoHeal.Keys([@"USB\VID_1782&PID_4D02"])));
        Assert.Empty(PcInfIndex.Find(index, []));
    }

    [Fact]
    public void The_index_is_kept_on_disk_and_a_broken_file_is_no_index()
    {
        Assert.Null(PcInfIndex.Load(_root));
        PcInfIndex.Save(_root, new(DateTime.UtcNow, [new(@"C:\SPD\a.inf", @"usb\vid_1782&pid_4d00")]));
        Assert.Equal(@"C:\SPD\a.inf", Assert.Single(PcInfIndex.Load(_root)!.List).Path);
        PcInfIndex.Save(_root, new(DateTime.UtcNow.AddDays(3), []));                  // made while the clock was wrong
        Assert.Null(PcInfIndex.Load(_root));
        Put(Path.Combine("logs", "pc-infs.json"), "{\"List\":[null]}");
        Assert.Null(PcInfIndex.Load(_root));
        Put(Path.Combine("logs", "pc-infs.json"), "not json");
        Assert.Null(PcInfIndex.Load(_root));
    }

    [Fact]
    public void A_driver_that_worked_is_kept_in_the_vault_once()
    {
        string station = Path.Combine(_root, "station");
        string spd = Put(Path.Combine("tools", "SPD", "Driver", "sprd_diag.inf"), SpdInf);
        Put(Path.Combine("tools", "SPD", "Driver", "sprd.sys"), "driver bytes");
        var found = new LocalInf(spd, "على الكمبيوتر · " + spd, null, OnPc: true);

        var log = new Log();
        LocalDrivers.Learn(station, [found], log, CancellationToken.None);
        var pkg = Assert.Single(VaultStore.Read(station).Packages);
        Assert.Equal("SPD - Driver", pkg.Name);
        Assert.Equal(2, pkg.Files.Count);
        Assert.Contains(log.Lines, l => l.Contains("انحفظ بخزنة اليمان", StringComparison.Ordinal));

        LocalDrivers.Learn(station, [found], new Log(), CancellationToken.None);           // already covered: not added twice
        Assert.Single(VaultStore.Read(station).Packages);
        LocalDrivers.Learn(station, [found with { OnPc = false }], new Log(), CancellationToken.None);
        Assert.Single(VaultStore.Read(station).Packages);

        // the shared search now finds it in the vault first, checked and labelled
        var hit = LocalDrivers.Find(station, AutoHeal.Keys([@"USB\VID_1782&PID_4D00"]), new Log(), CancellationToken.None);
        Assert.NotNull(Assert.Single(hit).Signature);
    }
}

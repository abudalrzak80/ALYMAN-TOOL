using Alyman.Core.Drivers;
using Alyman.Core.Pc;

namespace Alyman.Core.Tests;

public class DriverInstallTests
{
    [Theory]
    [InlineData("samsung", InstallMethod.Winget, "Samsung.SmartSwitch")]
    [InlineData("ADB", InstallMethod.Winget, "ClockworkMod.UniversalADBDriver")]
    [InlineData("huawei", InstallMethod.Winget, "Huawei.HiSuite")]
    [InlineData("apple", InstallMethod.Winget, "Apple.AppleMobileDeviceSupport")]
    [InlineData("mtk", InstallMethod.InfFolder, "MediaTek")]
    [InlineData("qc", InstallMethod.InfFolder, "Qualcomm")]
    [InlineData("spd", InstallMethod.InfFolder, "Unisoc-SPD")]
    [InlineData("usbdk", InstallMethod.WithTool, "")]
    public void Every_family_has_its_plan(string key, InstallMethod m, string target)
    {
        var p = DriverInstallPlan.For(key)!;
        Assert.Equal(m, p.Method);
        Assert.Equal(target, p.Target);
    }

    [Fact]
    public void Inf_plans_have_an_https_help_page_and_others_do_not()
    {
        foreach (var k in DriverInstallPlan.Keys)
        {
            var p = DriverInstallPlan.For(k)!;
            if (p.Method == InstallMethod.InfFolder) Assert.StartsWith("https://", p.HelpUrl, StringComparison.Ordinal);
            else Assert.Equal(string.Empty, p.HelpUrl);
        }
    }

    [Fact]
    public void Every_health_family_except_mtp_has_a_plan()
    {
        var snap = new DriverStoreSnapshot(Array.Empty<DriverPackage>(), new Dictionary<string, string>(), true, Array.Empty<string>());
        foreach (var f in DriverHealth.Evaluate(snap))
            Assert.True(f.Key == "mtp" || DriverInstallPlan.For(f.Key) is not null, f.Key);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("mtp")]
    [InlineData("../x")]
    public void Unknown_keys_have_no_plan(string? key) => Assert.Null(DriverInstallPlan.For(key));

    [Theory]
    [InlineData(0, "", InstallOutcome.Installed)]
    [InlineData(-1978335189, "", InstallOutcome.AlreadyInstalled)]
    [InlineData(-1978335135, "", InstallOutcome.AlreadyInstalled)]
    [InlineData(1, "Found an existing package already installed.", InstallOutcome.AlreadyInstalled)]
    [InlineData(-1978335212, "No package found matching input criteria.", InstallOutcome.Failed)]
    public void Winget_outcome(int code, string line, InstallOutcome want) => Assert.Equal(want, InstallResult.Winget(code, new[] { line }));

    [Theory]
    [InlineData(0, true, false)]
    [InlineData(259, true, false)]
    [InlineData(3010, true, true)]
    [InlineData(1, false, false)]
    [InlineData(-536870353, false, false)]
    public void Pnputil_add_driver(int code, bool ok, bool restart)
    {
        Assert.Equal(ok, InstallResult.PnpAddOk(code));
        Assert.Equal(restart, InstallResult.PnpNeedsRestart(code));
    }
}

public class PcTests
{
    [Fact]
    public void Problem_code_28_on_a_mediatek_port()
    {
        var p = DeviceProblem.From("MT65xx Preloader", @"USB\VID_0E8D&PID_2000\5&1", 28);
        Assert.Equal("لا يوجد تعريف", p.Meaning);
        Assert.Contains("تعاريف الجوال", p.Fix, StringComparison.Ordinal);
        Assert.NotNull(p.Phone);
        Assert.True(p.IsReal);
    }

    [Fact]
    public void Unknown_code_and_unplugged()
    {
        Assert.Equal("رمز المشكلة 99", DeviceProblem.Explain(99).Meaning);
        Assert.False(DeviceProblem.From("x", @"PCI\VEN_1", 45).IsReal);
        Assert.Null(DeviceProblem.From("x", @"PCI\VEN_1", 43).Phone);
    }

    private static HardwareInfo Pc(string vendor, string board, string cpu, params string[] gpus) =>
        new("PC", "Windows 11", vendor, board, "F12", cpu, 16, gpus.Select(g => new GpuInfo(g, "1")).ToList(), Array.Empty<DiskInfo>(), false);

    [Fact]
    public void Advice_for_a_gigabyte_amd_pc_with_an_old_radeon()
    {
        var a = Pc("Gigabyte Technology Co., Ltd.", "B450M DS3H-CF", "AMD Ryzen 5 3600", "Radeon RX 580 Series").Advice();
        Assert.Contains(a, l => l.Contains("gigabyte.com", StringComparison.Ordinal) && l.EndsWith("B450M DS3H", StringComparison.Ordinal));
        Assert.Contains(a, l => l.Contains("amd.com", StringComparison.Ordinal) && l.Contains("Chipset", StringComparison.Ordinal));
        Assert.Contains(a, l => l.Contains("Polaris", StringComparison.Ordinal));
        Assert.Contains(a, l => l.Contains("F12", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("AMD Radeon RX 5700 XT", "الحالي")]          // no Polaris, though its number begins like one
    [InlineData("AMD Radeon RX 9070 XT", "الحالي")]
    [InlineData("Radeon RX 550X Series", "Polaris")]
    [InlineData("Radeon RX Vega 56", "Polaris")]
    [InlineData("AMD Radeon (TM) R9 390 Series", "وقّفت")]
    [InlineData("AMD Radeon HD 7700 Series", "وقّفت")]
    public void A_radeon_is_sent_to_its_own_line_of_drivers(string card, string word) =>
        Assert.Contains(word, Assert.Single(Pc("ASUS", "B450", "Intel", card).Advice(), l => l.Contains(card, StringComparison.Ordinal)), StringComparison.Ordinal);

    [Fact]
    public void Advice_for_an_intel_pc_with_nvidia_and_unknown_board_vendor()
    {
        var a = Pc("Foxconn", "H61", "Intel(R) Core(TM) i5-3470", "NVIDIA GeForce GTX 1050 Ti", "Radeon RX 7600").Advice();
        Assert.Contains(a, l => l.Contains("Foxconn", StringComparison.Ordinal));
        Assert.Contains(a, l => l.Contains("intel.com", StringComparison.Ordinal));
        Assert.Contains(a, l => l.Contains("nvidia.com", StringComparison.Ordinal));
        Assert.Contains(a, l => l.Contains("RX 7600", StringComparison.Ordinal) && l.Contains("الحالي", StringComparison.Ordinal));
    }

    [Fact]
    public void Disk_size_and_health()
    {
        var d = new DiskInfo("Samsung SSD 870", "SSD", 500_107_862_016, "Healthy", 35, 2, 1200);
        Assert.Equal(500, d.SizeGb);
        Assert.True(d.Healthy);
        Assert.False(d with { Health = "Warning" } is { Healthy: true });
    }
}

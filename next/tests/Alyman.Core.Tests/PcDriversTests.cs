using Alyman.Core.Pc;

namespace Alyman.Core.Tests;

public sealed class PcDriversTests
{
    private static PcDriverUpdate U(string cls = "Net", string device = "Realtek PCIe GbE", string cur = "10.38.1118.2019", DateTime? curDate = null,
        string next = "10.68.815.2023", DateTime? nextDate = null) =>
        new("u1", "0b9a7c1e-2b4f-4c55-9f00-1a2b3c4d5e6f", "Realtek - " + cls + " - " + next, cls, "Realtek", @"PCI\VEN_10EC&DEV_8168",
            nextDate ?? new DateTime(2023, 8, 15), next, 2_000_000, device, cur, curDate ?? new DateTime(2019, 11, 18), "oem12.inf");

    [Fact]
    public void A_newer_driver_is_recommended()
    {
        var u = U();
        Assert.True(PcDrivers.IsNewer(u));
        Assert.Equal(UpdateAdvice.Recommended, u.Advice);
        Assert.Equal("الشبكة", u.ClassName);
    }

    [Fact]
    public void An_older_or_same_age_driver_is_only_optional()
    {
        Assert.Equal(UpdateAdvice.Optional, U(nextDate: new DateTime(2018, 1, 1)).Advice);
        // same date: the version decides
        Assert.Equal(UpdateAdvice.Optional, U(curDate: new DateTime(2023, 8, 15), cur: "10.68.815.2023").Advice);
        Assert.Equal(UpdateAdvice.Recommended, U(curDate: new DateTime(2023, 8, 15), cur: "10.68.800.2023").Advice);
    }

    [Fact]
    public void A_device_without_a_driver_gets_it()
    {
        var u = U(cur: "") with { CurrentDate = null };
        Assert.True(PcDrivers.IsNewer(u));
        Assert.Equal(UpdateAdvice.Recommended, u.Advice);
        Assert.Contains("ما عليه تعريف", u.Why, StringComparison.Ordinal);
    }

    [Fact]
    public void Firmware_is_never_picked_by_default_and_a_working_display_is_left_to_choose()
    {
        Assert.Equal(UpdateAdvice.Risky, U(cls: "Firmware").Advice);
        Assert.Equal(UpdateAdvice.Risky, U(cls: "firmware", nextDate: new DateTime(2010, 1, 1)).Advice);   // risky wins over everything
        var gpu = U(cls: "Display");
        Assert.Equal(UpdateAdvice.Optional, gpu.Advice);
        Assert.Contains("على راحتك", gpu.Why, StringComparison.Ordinal);
        Assert.Equal(UpdateAdvice.Optional, U(device: "").Advice);   // not plugged in now
    }

    [Fact]
    public void What_did_not_go_in_stays_on_the_list_and_is_not_ticked_again()
    {
        PcDriverUpdate[] list = [U() with { UpdateId = "good" }, U() with { UpdateId = "refused" }, U() with { UpdateId = "never-reached" }, U() with { UpdateId = "not-chosen" }];
        var left = PcDrivers.AfterInstall(list, new Dictionary<string, bool> { ["good"] = true, ["refused"] = false });
        Assert.Equal(["never-reached", "not-chosen", "refused"], left.Select(u => u.UpdateId).Order(StringComparer.Ordinal));
        Assert.Equal(left.Count, left.Select(u => u.Id).Distinct(StringComparer.Ordinal).Count());
        Assert.All(left, u => Assert.Equal(u.UpdateId == "refused" ? UpdateAdvice.Risky : UpdateAdvice.Recommended, u.Advice));
        Assert.Contains("السجل", left[^1].Why, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Advanced Micro Devices, Inc. - Display - 31.0.21921.1000", "31.0.21921.1000")]
    [InlineData("Realtek Semiconductor Corp. Extension driver update (10.0.22000.1)", "10.0.22000.1")]
    [InlineData("Intel - System - 10.1.1.44", "10.1.1.44")]
    [InlineData("Some driver without a version", "")]
    [InlineData(null, "")]
    public void The_version_is_read_from_the_title(string? title, string version) => Assert.Equal(version, PcDrivers.VersionFromTitle(title));

    [Fact]
    public void Wmi_dates_are_read_and_bad_ones_are_null()
    {
        Assert.Equal(new DateTime(2023, 1, 15), PcDrivers.WmiDate("20230115000000.******+***"));
        Assert.Null(PcDrivers.WmiDate("2023"));
        Assert.Null(PcDrivers.WmiDate("abcdefgh0000"));
        Assert.Null(PcDrivers.WmiDate(null));
    }

    [Fact]
    public void Vendor_links_follow_the_hardware_and_are_official_https()
    {
        var pc = new HardwareInfo("PC", "Windows 11", "Gigabyte Technology Co., Ltd.", "A320M-S2H-CF", "F52", "AMD Ryzen 3 3200G with Radeon Vega Graphics",
            16, [new GpuInfo("Radeon RX 580 Series", "31.0"), new GpuInfo("AMD Radeon(TM) Vega 8 Graphics", "31.0")], [], false);
        var links = PcDrivers.VendorLinks(pc);
        Assert.Equal(["تعريف كرت الشاشة AMD", "دعم Gigabyte (اللوحة الأم)"], links.Select(l => l.Label));   // AMD chipset shares the AMD page
        Assert.All(links, l => Assert.StartsWith("https://", l.Url, StringComparison.Ordinal));

        var laptop = pc with { BoardVendor = "HP", Cpu = "Intel(R) Core(TM) i5-8250U", Gpus = [new GpuInfo("NVIDIA GeForce MX150", "1"), new GpuInfo("Intel(R) UHD Graphics 620", "1")] };
        Assert.Equal(["تعريف كرت الشاشة NVIDIA", "تعاريف Intel (كشف تلقائي)", "دعم HP"], PcDrivers.VendorLinks(laptop).Select(l => l.Label));
        Assert.DoesNotContain(PcDrivers.VendorLinks(pc with { BoardVendor = "CHPX Systems" }), l => l.Label == "دعم HP");
    }

    [Fact]
    public void Unknown_classes_keep_their_name()
    {
        Assert.Equal("كرت الشاشة", PcDrivers.ClassName("display"));
        Assert.Equal("WeirdClass", PcDrivers.ClassName(" WeirdClass "));
        Assert.Equal("أخرى", PcDrivers.ClassName(""));
    }
}

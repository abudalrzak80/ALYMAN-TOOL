using Alyman.Core.Devices;
using Alyman.Core.Drivers;

namespace Alyman.Core.Tests;

public sealed class SignedPackageTests
{
    [Fact]
    public void Every_source_is_pinned_and_on_https()
    {
        foreach (var p in SignedPackages.All)
        {
            Assert.Matches("^[0-9A-F]{4}$", p.Vid);
            Assert.NotEmpty(p.Drivers);
            Assert.NotEmpty(p.Sources);
            foreach (var s in p.Sources)
            {
                Assert.Equal("https", s.Url.Scheme);
                Assert.Matches("^[0-9A-F]{64}$", s.Sha256);
                Assert.InRange(s.Size, 100_000, 100L * 1024 * 1024);
                Assert.DoesNotContain('\\', s.Dir);
                Assert.False(s.Dir.StartsWith('/') || s.Dir.EndsWith('/'));
            }
            Assert.Equal(p.Sources.Count, p.Sources.Select(p.FolderFor).Distinct().Count());
        }
    }

    [Theory]
    [InlineData(@"USB\VID_1782&PID_4D00", "unisoc")]
    [InlineData(@"USB\VID_2207&PID_350B", "rockchip")]
    [InlineData(@"usb\vid_2207&pid_0006&mi_01", "rockchip")]
    [InlineData(@"USB\VID_0E8D&PID_2000", null)]
    [InlineData(@"PCI\VEN_1782&DEV_0001", null)]
    [InlineData("", null)]
    public void The_package_is_chosen_by_the_chip(string id, string? key) => Assert.Equal(key, SignedPackages.For([id])?.Key);

    [Theory]
    [InlineData("SPD_Driver_R4.24.2705/Drivers/sprdvcom.inf", "sprdvcom.inf")]
    [InlineData("SPD_Driver_R4.24.2705/Drivers/sprdvcom.cat", "sprdvcom.cat")]
    [InlineData("SPD_Driver_R4.24.2705/Drivers/amd64/sprdvcom.sys", @"amd64\sprdvcom.sys")]
    [InlineData(@"SPD_Driver_R4.24.2705\Drivers\amd64\WdfCoInstaller01009.dll", @"amd64\WdfCoInstaller01009.dll")]
    [InlineData("SPD_Driver_R4.24.2705/Drivers/sprdadb.inf", null)]                    // claims Google's numbers: other brands' phones
    [InlineData("SPD_Driver_R4.24.2705/Drivers/", null)]
    [InlineData("SPD_Driver_R4.24.2705/DPInst64.exe", null)]                            // a program, and outside the folder
    [InlineData("SPD_Driver_R4.24.2705/Drivers/setup.exe", null)]
    [InlineData("SPD_Driver_R4.24.2705/Drivers/../../../Windows/System32/x.dll", null)] // a way out
    [InlineData("SPD_Driver_R4.24.2705/Drivers/../x.sys", null)]
    [InlineData("SPD_Driver_R4.24.2705/Drivers/C:/x.sys", null)]
    [InlineData("SPD_Driver_R4.24.2705/Drivers/a/b/x.sys", null)]
    [InlineData("SPD_Driver_R4.24.2705/Drivers/x.sys:stream.dll", null)]
    [InlineData("other/Drivers/x.sys", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void Only_driver_files_come_out_of_the_archive(string? entry, string? target) =>
        Assert.Equal(target, SignedPackages.Target(SignedPackages.Unisoc, SignedPackages.Unisoc.Sources[0], entry));

    [Fact]
    public void The_modes_page_prepares_apple_and_rockchip_too()
    {
        Assert.Equal(["mtk", "qc", "spd", "samsung", "huawei", "adb", "apple", "rk", "uart"], ModeDrivers.Packs.Select(p => p.Key));
        Assert.All(ModeDrivers.Find("rk")!.Modes, m => Assert.Equal("Rockchip Loader / MaskROM", PhoneModes.Identify(m.HardwareId)!.Label));
        Assert.All(ModeDrivers.Find("rk")!.Modes.Concat(ModeDrivers.Find("spd")!.Modes), m => Assert.NotNull(SignedPackages.For([m.HardwareId])));
    }
}

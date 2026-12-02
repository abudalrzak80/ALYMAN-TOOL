using Alyman.Core.Devices;
using Alyman.Core.Phone;

namespace Alyman.Core.Tests;

public class AdbDevicesTests
{
    [Fact]
    public void Reads_long_format_and_every_state()
    {
        var l = AdbParse.Devices(new[]
        {
            "* daemon not running; starting now at tcp:5037", "* daemon started successfully",
            "List of devices attached",
            "R58M12ABCDE            device usb:1-4 product:a51nsxx model:SM_A515F device:a51 transport_id:3",
            "emulator-5554\tunauthorized usb:1-1 transport_id:1",
            "0123456789ABCDEF       offline",
            "abc123  recovery", "abc124  sideload", "abc125 no permissions (user in plugdev group); see [http://developer.android.com/tools/device.html]",
            "",
        });
        Assert.Equal(6, l.Count);
        Assert.Equal(new AdbDevice("R58M12ABCDE", AdbState.Device, "SM A515F", "a51nsxx", "a51", "3"), l[0]);
        Assert.Equal(AdbState.Unauthorized, l[1].State);
        Assert.Equal(AdbState.Offline, l[2].State);
        Assert.Equal(AdbState.Recovery, l[3].State);
        Assert.True(l[3].Usable);
        Assert.False(l[1].Usable);
        Assert.Equal(AdbState.NoPermissions, l[5].State);
    }

    [Fact]
    public void No_devices_gives_an_empty_list()
    {
        Assert.Empty(AdbParse.Devices(new[] { "List of devices attached", "" }));
        Assert.Empty(AdbParse.Devices(new[] { "adb: unknown command x" }));
    }
}

public class GetpropAndCardTests
{
    private static readonly string[] Samsung =
    {
        "[ro.product.brand]: [samsung]", "[ro.product.model]: [SM-A515F]", "[ro.product.device]: [a51]",
        "[ro.build.version.release]: [13]", "[ro.build.version.sdk]: [33]", "[ro.build.display.id]: [TP1A.220624.014.A515FXXU8HWD1]",
        "[ro.build.version.security_patch]: [2023-04-01]", "[ro.board.platform]: [exynos9611]", "[ro.boot.verifiedbootstate]: [green]",
        "[ro.boot.flash.locked]: [1]", "[ro.csc.sales_code]: []", "[ro.boot.sales_code]: [TUR]",
        "[ro.build.fingerprint]: [samsung/a51nsxx/a51:13/TP1A.220624.014/A515FXXU8HWD1:user/release-keys]",
        "[persist.sys.imei1]: []", "garbage line", "[broken: [x]",
    };

    [Fact]
    public void Builds_a_samsung_card()
    {
        var p = AdbParse.Getprop(Samsung);
        var c = PhoneCard.FromProps("R58M12ABCDE", p, battery: 77);
        Assert.Equal("samsung SM-A515F", c.Name);
        Assert.Equal("13", c.Android);
        Assert.Equal("TP1A.220624.014.A515FXXU8HWD1", c.Build);
        Assert.Equal(ChipVendor.Exynos, c.Vendor);
        Assert.Equal("TUR", c.Region);                 // the empty ro.csc.sales_code is skipped
        Assert.Equal(BootloaderLock.Locked, c.Lock);
        Assert.Equal(77, c.BatteryPercent);
        Assert.Equal(string.Empty, c.Imei);
        Assert.False(c.ImeiValid);
    }

    [Theory]
    [InlineData("0", "", BootloaderLock.Unlocked)]
    [InlineData("", "orange", BootloaderLock.Unlocked)]
    [InlineData("", "red", BootloaderLock.Unlocked)]
    [InlineData("1", "", BootloaderLock.Locked)]
    [InlineData("", "GREEN", BootloaderLock.Locked)]
    [InlineData("", "", BootloaderLock.Unknown)]
    public void Bootloader_lock_state(string flashLocked, string vbs, BootloaderLock want)
    {
        var p = new Dictionary<string, string> { ["ro.boot.flash.locked"] = flashLocked, ["ro.boot.verifiedbootstate"] = vbs };
        Assert.Equal(want, PhoneCard.FromProps("x", p).Lock);
    }

    [Fact]
    public void Brand_falls_back_to_manufacturer_and_platform_to_hardware()
    {
        var p = new Dictionary<string, string> { ["ro.product.manufacturer"] = "Xiaomi", ["ro.hardware"] = "mt6768", ["ro.miui.region"] = "global" };
        var c = PhoneCard.FromProps("x", p);
        Assert.Equal("Xiaomi", c.Brand);
        Assert.Equal(ChipVendor.MediaTek, c.Vendor);
        Assert.Equal("global", c.Region);
    }

    [Fact]
    public void Imei_from_props_takes_the_first_of_a_list()
    {
        var p = new Dictionary<string, string> { ["ril.gsm.imei"] = "490154203237518,356938035643809" };
        var c = PhoneCard.FromProps("x", p);
        Assert.Equal("490154203237518", c.Imei);
        Assert.True(c.ImeiValid);
    }

    [Fact]
    public void Imei_from_a_service_call_parcel()
    {
        var lines = new[]
        {
            "Result: Parcel(",
            "  0x00000000: 00000000 0000000f 00390034 00310030 '........4.9.0.1.'",
            "  0x00000010: 00340035 00300032 00320033 00370033 '5.4.2.0.3.2.3.7.'",
            "  0x00000020: 00310035 00000038                   '5.1.8...        ')",
        };
        Assert.Equal("490154203237518", AdbParse.ImeiFromServiceCall(lines));
    }

    [Fact]
    public void Imei_service_call_refused_gives_empty()
    {
        var lines = new[] { "Result: Parcel(ffffffec ffffffff 00000000 '................')" };
        Assert.Equal(string.Empty, AdbParse.ImeiFromServiceCall(lines));
    }

    [Theory]
    [InlineData("490154203237518", true)]
    [InlineData("490154203237519", false)]
    [InlineData("49015420323751", false)]
    [InlineData("49015420323751A", false)]
    [InlineData(null, false)]
    public void Imei_luhn(string? imei, bool ok) => Assert.Equal(ok, Imei.IsValid(imei));

    [Theory]
    [InlineData("level: 85", 85)]
    [InlineData("  level:100", 100)]
    [InlineData("level: 250", null)]
    [InlineData("scale: 100", null)]
    public void Battery_level(string line, int? want) => Assert.Equal(want, PhoneCard.ParseBattery(new[] { "Current Battery Service state:", line }));
}

public class FastbootTests
{
    [Fact]
    public void Reads_getvar_all()
    {
        var v = AdbParse.FastbootVars(new[]
        {
            "(bootloader) version:0.5", "(bootloader) product: lavender", "(bootloader) unlocked: yes", "(bootloader) secure: yes",
            "(bootloader) current-slot: a", "(bootloader) anti: 4", "(bootloader) partition-size:boot_a: 0x4000000",
            "(bootloader) serialno: 7a1b2c3d", "all: Done!!", "Finished. Total time: 0.050s",
        });
        Assert.Equal("lavender", v["product"]);
        Assert.Equal("0x4000000", v["partition-size:boot_a"]);
        Assert.False(v.ContainsKey("Finished. Total time"));
        var c = FastbootCard.FromVars("", v);
        Assert.Equal("7a1b2c3d", c.Serial);
        Assert.Equal(BootloaderLock.Unlocked, c.Lock);
        Assert.Equal("a", c.Slot);
        Assert.Equal("4", c.AntiRollback);
    }

    [Fact]
    public void Locked_bootloader()
    {
        var c = FastbootCard.FromVars("s1", AdbParse.FastbootVars(new[] { "(bootloader) unlocked: no" }));
        Assert.Equal(BootloaderLock.Locked, c.Lock);
        Assert.Equal("s1", c.Serial);
    }
}

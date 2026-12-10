using Alyman.Core.Devices;
using Alyman.Core.Pc;

namespace Alyman.Core.Tests;

public sealed class ModeTests
{
    [Fact]
    public void Every_mode_id_is_unique_searchable_and_known_to_the_phone_table()
    {
        var all = ModeDrivers.All.ToList();
        Assert.True(all.Count >= 25);
        Assert.Equal(all.Count, all.Select(m => m.HardwareId).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        foreach (var m in all)
        {
            Assert.Matches(@"^USB\\VID_[0-9A-F]{4}(&PID_[0-9A-F]{4})?(&MI_[0-9A-F]{2})?$", m.HardwareId);
            Assert.NotEmpty(AutoHeal.Keys([m.HardwareId]));                     // the store and the Drivers folder can be searched for it
            Assert.NotEmpty(Core.Drivers.DriverCatalog.Queries([m.HardwareId])); // and the catalog too
            if (m.Pack != "uart") Assert.NotNull(PhoneModes.Identify(m.HardwareId + "\\1"));
        }
    }

    [Fact]
    public void Packs_are_found_by_key_only()
    {
        Assert.Equal("Qualcomm", ModeDrivers.Find("qc")?.Name);
        Assert.Null(ModeDrivers.Find("QC"));
        Assert.Null(ModeDrivers.Find("../x"));
        Assert.Null(ModeDrivers.Find(null));
        Assert.Contains(ModeDrivers.Find("qc")!.Modes, m => m.Label == "EDL 9008");
    }

    [Fact]
    public void A_whole_vendor_id_matches_any_product_of_that_vendor_in_an_inf()
    {
        var keys = AutoHeal.Keys([@"USB\VID_339B"]);
        Assert.True(AutoHeal.InfNames(@"%Dev% = Install, USB\VID_339B&PID_107E&MI_01", keys));
        Assert.False(AutoHeal.InfNames(@"%Dev% = Install, USB\VID_339BA&PID_107E", keys));
    }

    [Theory]
    [InlineData("RMX3941", "MTP USB Device", "RMX3941")]
    [InlineData("SM-A546E", "SAMSUNG Mobile USB Modem", "SM-A546E")]
    [InlineData("Redmi Note 13", "Android ADB Interface", "Redmi Note 13")]
    [InlineData("MTP", "MTP USB Device", "")]                          // says nothing new
    [InlineData("Android", "Android", "")]
    [InlineData("MT65xx Preloader", "MediaTek PreLoader USB VCOM (Android) (COM4)", "")]
    [InlineData("QHSUSB__BULK", "QHSUSB__BULK", "")]                   // same as Windows shows
    [InlineData("Gadget Serial", "USB Serial Device (COM3)", "")]
    [InlineData("", "MTP USB Device", "")]
    [InlineData(null, null, "")]
    [InlineData("A\u0001B", "x", "")]                                  // control characters: never shown
    public void Model_comes_from_the_usb_descriptor_when_it_is_real(string? bus, string? friendly, string expected) =>
        Assert.Equal(expected, PhoneNames.Model(bus, friendly));
}

public sealed class AnyBrandTests
{
    [Theory]
    [InlineData(@"USB\VID_22D9&PID_2769&MI_01", "Oppo / Realme")]
    [InlineData(@"USB\VID_2D95&PID_6002&MI_01", "Vivo")]
    [InlineData(@"USB\VID_2A70&PID_4EE7&MI_01", "OnePlus")]
    [InlineData(@"USB\VID_ABCD&PID_1234&MI_01", null)]   // a brand nobody knows: the class still says ADB
    public void An_adb_interface_is_recognised_by_its_usb_class_for_any_brand(string hw, string? brand)
    {
        var ids = new[] { hw, @"USB\Class_FF&SubClass_42&Prot_01", @"USB\Class_FF&SubClass_42", @"USB\Class_FF" };
        Assert.Equal(Alyman.Core.Drivers.BindKind.Adb, Alyman.Core.Drivers.Mtp.Guess(ids, "ADB Interface"));
        Assert.Equal(Alyman.Core.Drivers.BindKind.Fastboot, Alyman.Core.Drivers.Mtp.Guess([hw, @"USB\Class_FF&SubClass_42&Prot_03"], "Android"));
        Assert.Equal(brand, PhoneModes.Identify(hw + @"\1")?.Brand);
    }

    [Fact]
    public void The_google_adb_driver_is_prepared_with_the_modes_and_found_in_the_catalog()
    {
        const string google = @"USB\VID_18D1&PID_4EE7";
        Assert.Contains(ModeDrivers.All, m => m.HardwareId == google);
        Assert.Contains(Core.Drivers.DriverCatalog.Queries([google]), q => q.Contains("VID_18D1&PID_4EE7", StringComparison.OrdinalIgnoreCase));
    }
}

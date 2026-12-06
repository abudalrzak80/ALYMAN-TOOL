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

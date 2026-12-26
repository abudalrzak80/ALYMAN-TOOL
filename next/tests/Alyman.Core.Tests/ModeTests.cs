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

    private const string Adb = @"USB\Class_FF&SubClass_42&Prot_01", Fastboot = @"USB\Class_FF&SubClass_42&Prot_03";

    [Theory]
    [InlineData(@"USB\VID_0502&PID_3325&MI_01\6&1", Adb, "Acer ADB", false)]                 // "Acer, Inc." in the public list
    [InlineData(@"USB\VID_FEED&PID_1234&MI_01\6&1", Adb, "Android ADB", false)]              // a maker nobody knows
    [InlineData(@"USB\VID_FEED&PID_1234\SN1", Fastboot, "Android Fastboot", true)]
    [InlineData(@"USB\VID_2D95&PID_6012\SN1", Fastboot, "Vivo Fastboot", true)]              // the brand is known, its number for Fastboot is not
    [InlineData(@"USB\VID_04E8&PID_6860&MI_03\6&1", Adb, "Samsung MTP / ADB / Modem", false)] // the table's own words stay
    [InlineData(@"USB\VID_0E8D&PID_2000\5&1", Adb, "MediaTek Preloader", true)]
    [InlineData(@"USB\VID_FEED&PID_1234&MI_00\6&1", @"USB\MS_COMP_MTP", "Android MTP", false)]
    [InlineData(@"USB\VID_046D&PID_C52B\5&1", @"USB\Class_03&SubClass_01&Prot_01", null, false)]
    [InlineData(@"USB\VID_054C&PID_0CC0\5&1", @"USB\Class_06&SubClass_01&Prot_01", null, false)] // a camera
    [InlineData(@"USB\VID_1234&PID_5678&MI_02\6&1", @"USB\Class_FF&SubClass_42&Prot_02", null, false)]
    [InlineData(@"HID\VID_FEED&PID_1234\6&1", Adb, null, false)]                              // not a USB device itself
    public void A_phone_of_any_brand_is_recognised_by_what_it_says_it_can_do(string id, string says, string? label, bool service)
    {
        var m = PhoneModes.Identify(id, [says, @"USB\Class_FF"]);
        Assert.Equal(label, m?.Label);
        Assert.Equal(service, m?.Service ?? false);
        Assert.Equal(PhoneModes.Identify(id), PhoneModes.Identify(id, null));
        // while nobody clicked, a phone that has a driver is left alone, also when its brand is unknown
        Assert.Equal(label is null, AutoHeal.AutoMayTouch(id, 10, [says]));
        Assert.True(AutoHeal.AutoMayTouch(id, 28, [says]));
    }

    [Theory]
    [InlineData(@"USB\VID_0B05&PID_FFF1\5&1", @"USB\Class_FF&SubClass_FF&Prot_FF")]              // an Asus Wi-Fi stick that no list names
    [InlineData(@"USB\VID_17EF&PID_FFF1\5&1", @"USB\Class_FF&SubClass_FF&Prot_00")]              // a Lenovo network adapter
    [InlineData(@"USB\VID_17EF&PID_6099&MI_00\6&1", @"USB\Class_03&SubClass_01&Prot_01")]       // a Lenovo keyboard
    [InlineData(@"USB\VID_0B05&PID_FFF2&MI_00\6&1", @"USB\Class_E0&SubClass_01&Prot_01")]       // Bluetooth
    [InlineData(@"USB\VID_0E8D&PID_FFF2&MI_00\6&1", @"USB\Class_E0&SubClass_01&Prot_01")]
    [InlineData(@"USB\VID_04E8&PID_FFF2\6&1", @"USB\Class_09&SubClass_00&Prot_00")]             // the hub of a Samsung monitor
    [InlineData(@"USB\VID_1004&PID_FFF2&MI_00\6&1", @"USB\Class_0E&SubClass_03&Prot_00")]       // LG's webcam
    public void A_phone_makers_part_of_a_pc_is_no_phone(string id, string says)
    {
        string[] ids = [id[..id.LastIndexOf('\\')], says, says[..says.IndexOf('&', StringComparison.Ordinal)]];
        Assert.Null(PhoneModes.Identify(id, ids));
        Assert.Equal(PartNeed.Missing, PcParts.Need(new PcPart(id, "x", string.Empty, string.Empty, ids, 28, string.Empty, string.Empty, string.Empty, null, string.Empty)));
    }

    [Theory]
    [InlineData(@"USB\VID_0B05&PID_7770&MI_01\6&1", Adb, "Asus")]
    [InlineData(@"USB\VID_17EF&PID_7A6B\HA0", Adb, "Lenovo")]                                    // a phone with ADB alone
    [InlineData(@"USB\VID_17EF&PID_7A6B\HA0", @"USB\MS_COMP_MTP", "Lenovo")]
    [InlineData(@"USB\VID_17EF&PID_7A6B&MI_02\6&1", @"USB\Class_FF&SubClass_FF&Prot_30", "Lenovo")]   // its diagnostic port
    [InlineData(@"USB\VID_0B05&PID_7770\HA0", @"USB\DevClass_00&SubClass_00&Prot_00", "Asus")]   // the whole phone
    [InlineData(@"USB\VID_2717&PID_FF40\X", @"USB\Class_FF&SubClass_FF&Prot_00", "Xiaomi MTP / ADB")]
    [InlineData(@"USB\VID_04E8&PID_6863&MI_00\6&1", @"USB\Class_E0&SubClass_01&Prot_03", "Samsung MTP / ADB / Modem")]
    [InlineData(@"USB\VID_0E8D&PID_0003\5&1", @"USB\Class_02&SubClass_02&Prot_01", "MediaTek BROM")]
    public void And_the_same_makers_phones_still_are(string id, string says, string label) =>
        Assert.Equal(label, PhoneModes.Identify(id, [says, says.Split('&')[0]])?.Label);

    [Fact]
    public void Every_bench_maker_that_is_named_in_the_usb_list_gets_a_short_name()
    {
        foreach (var vid in new[] { "0502", "0489", "413C", "0930", "0955", "17EF", "0409", "2C7C" })
        {
            var brand = PhoneModes.Identify(@"USB\VID_" + vid + @"&PID_1&MI_01\1", [Adb])!.Brand;
            Assert.InRange(brand.Length, 2, 24);
            Assert.DoesNotMatch(@"[,(]|\bInc\b|\bCorp\b", brand);
        }
    }

    [Theory]
    [InlineData(Alyman.Core.Drivers.BindKind.Adb, "", true)]
    [InlineData(Alyman.Core.Drivers.BindKind.Fastboot, "", true)]
    [InlineData(Alyman.Core.Drivers.BindKind.Mtp, @"USB\MS_COMP_MTP", true)]
    [InlineData(Alyman.Core.Drivers.BindKind.Mtp, @"USB\Class_06&SubClass_01", false)]      // cameras too: Windows has its own way
    [InlineData(Alyman.Core.Drivers.BindKind.Serial, @"USB\Class_02", false)]
    public void What_may_be_bound_on_a_brand_nobody_listed(Alyman.Core.Drivers.BindKind kind, string id, bool may) =>
        Assert.Equal(may, Alyman.Core.Drivers.Mtp.AnyBrand(kind, [id]));

    [Fact]
    public void Modes_without_a_published_driver_say_which_tool_brings_it()
    {
        foreach (var id in new[] { @"USB\VID_1F3A&PID_EFE8", @"USB\VID_1B8E&PID_C003", @"USB\VID_04E8&PID_1234", @"USB\VID_18D1&PID_4F00", @"USB\VID_0FCE&PID_ADDE" })
            Assert.NotEmpty(PhoneModes.Identify(id)!.BroughtBy);
        Assert.Empty(PhoneModes.Identify(@"USB\VID_2207&PID_350B")!.BroughtBy);
        Assert.Empty(PhoneModes.Identify(@"USB\VID_1782&PID_4D00")!.BroughtBy);
    }

    [Fact]
    public void The_google_adb_driver_is_prepared_with_the_modes_and_found_in_the_catalog()
    {
        const string google = @"USB\VID_18D1&PID_4EE7";
        Assert.Contains(ModeDrivers.All, m => m.HardwareId == google);
        Assert.Contains(Core.Drivers.DriverCatalog.Queries([google]), q => q.Contains("VID_18D1&PID_4EE7", StringComparison.OrdinalIgnoreCase));
    }
}

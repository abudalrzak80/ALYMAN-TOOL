using Alyman.Core.Devices;

namespace Alyman.Core.Tests;

public class UsbIdTests
{
    [Fact]
    public void Parses_vid_pid_interface_and_serial()
    {
        var id = UsbId.TryParse(@"USB\VID_04E8&PID_6860&MI_01\6&2A3B&0&0001");
        Assert.NotNull(id);
        Assert.Equal(0x04E8, id!.Vid);
        Assert.Equal((ushort)0x6860, id.Pid);
        Assert.Equal(1, id.Interface);
        Assert.Equal("6&2A3B&0&0001", id.Serial);
        Assert.Equal("04E8", id.VidHex);
    }

    [Fact]
    public void Parses_lowercase_and_vendor_only()
    {
        var id = UsbId.TryParse(@"usb\vid_0e8d\abc");
        Assert.NotNull(id);
        Assert.Equal(0x0E8D, id!.Vid);
        Assert.Null(id.Pid);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(@"PCI\VEN_8086&DEV_A12F\3&11583659&0&A0")]
    [InlineData(@"ROOT\SYSTEM\0000")]
    public void Returns_null_without_a_vid(string? text) => Assert.Null(UsbId.TryParse(text));
}

public class PhoneModeTests
{
    [Theory]
    [InlineData(@"USB\VID_0E8D&PID_0003\5&1A2B", "MediaTek BROM", true)]
    [InlineData(@"USB\VID_0E8D&PID_2000\5&1A2B", "MediaTek Preloader", true)]
    [InlineData(@"USB\VID_0E8D&PID_2001\5&1A2B", "MediaTek DA", true)]
    [InlineData(@"USB\VID_0E8D&PID_2006&MI_02\5", "MediaTek META", true)]
    [InlineData(@"USB\VID_0E8D&PID_2007\5&1A2B", "MediaTek META", true)]
    [InlineData(@"USB\VID_0E8D&PID_201C\5&1A2B", "MediaTek VCOM / ADB", false)]
    [InlineData(@"USB\VID_05C6&PID_9008\5&1A2B", "Qualcomm EDL 9008", true)]
    [InlineData(@"USB\VID_05C6&PID_900E\5&1A2B", "Qualcomm Dump 900E", true)]
    [InlineData(@"USB\VID_05C6&PID_9091\5&1A2B", "Qualcomm Diag", true)]
    [InlineData(@"USB\VID_04E8&PID_685D\R58M12345", "Samsung Download (Odin)", true)]
    [InlineData(@"USB\VID_04E8&PID_6860&MI_00\6&2", "Samsung MTP / ADB / Modem", false)]
    [InlineData(@"USB\VID_1782&PID_4D00\5&1", "Unisoc/SPD Download", true)]
    [InlineData(@"USB\VID_18D1&PID_D00D\abc123", "Android Fastboot", true)]
    [InlineData(@"USB\VID_18D1&PID_4EE0\abc123", "Android Fastboot", true)]
    [InlineData(@"USB\VID_18D1&PID_D001\abc123", "Android ADB Sideload / Recovery", true)]
    [InlineData(@"USB\VID_18D1&PID_4EE7\abc123", "Google ADB", false)]
    [InlineData(@"USB\VID_05AC&PID_1227\000", "Apple DFU", true)]
    [InlineData(@"USB\VID_05AC&PID_1281\000", "Apple Recovery", true)]
    [InlineData(@"USB\VID_05AC&PID_12A8\000", "Apple iPhone / iPad", false)]
    [InlineData(@"USB\VID_2717&PID_FF48\abc", "Xiaomi MTP / ADB", false)]
    [InlineData(@"USB\VID_339B&PID_107E\abc", "Honor HDB / MTP", false)]
    [InlineData(@"USB\VID_22B8&PID_2E81\abc", "Motorola", false)]
    [InlineData(@"USB\VID_2207&PID_350A\abc", "Rockchip Loader / MaskROM", true)]
    [InlineData(@"USB\VID_2207&PID_0006\abc", "Rockchip MTP / ADB", false)]        // a tablet that is simply on, not in a flash mode
    [InlineData(@"USB\VID_1F3A&PID_1010\abc", "Allwinner Fastboot", true)]
    [InlineData(@"USB\VID_1F3A&PID_1000\abc", "Allwinner MTP / ADB", false)]
    [InlineData(@"USB\VID_04E8&PID_1234\abc", "Samsung Exynos USB Boot", true)]
    [InlineData(@"USB\VID_18D1&PID_4F00\abc", "Google Pixel ROM Recovery", true)]
    [InlineData(@"USB\VID_0E8D&PID_6000\abc", "MediaTek Preloader", true)]
    [InlineData(@"USB\VID_0E8D&PID_201D\abc", "MediaTek VCOM / ADB", false)]       // also used by phones that are simply on
    [InlineData(@"USB\VID_22D9&PID_0006\abc", "Oppo / Realme Preloader (MediaTek)", true)]
    [InlineData(@"USB\VID_0FCE&PID_ADED\abc", "Sony EDL (Qualcomm)", true)]
    [InlineData(@"USB\VID_0FCE&PID_0DDE\abc", "Sony Fastboot", true)]
    [InlineData(@"USB\VID_22B8&PID_2E80\abc", "Motorola Fastboot", true)]
    [InlineData(@"USB\VID_19D2&PID_0076\abc", "ZTE Download (Qualcomm)", true)]
    [InlineData(@"USB\VID_05AC&PID_12A8\abc", "Apple iPhone / iPad", false)]
    [InlineData(@"USB\VID_05AC&PID_1222\abc", "Apple DFU", true)]
    [InlineData(@"USB\VID_1F3A&PID_EFE8\abc", "Allwinner FEL", true)]
    [InlineData(@"USB\VID_1B8E&PID_C003\abc", "Amlogic USB Burning", true)]
    [InlineData(@"USB\VID_12D1&PID_3609\abc", "Huawei Testpoint (USB COM 1.0)", true)]
    [InlineData(@"USB\VID_12D1&PID_107E\abc", "Huawei HDB / MTP", false)]
    [InlineData(@"USB\VID_2A45&PID_0C02\abc", "Meizu", false)]
    [InlineData(@"USB\VID_1BBB&PID_0169\abc", "Alcatel / TCL", false)]
    [InlineData(@"usb\vid_0e8d&pid_2000\lowercase", "MediaTek Preloader", true)]
    [InlineData(@"USB\VID_2B23&PID_CAFE\x", "UsbDk (Chimera)", false)]
    [InlineData(@"USBDK\SOMETHING\1", "UsbDk (Chimera)", false)]
    public void Names_brand_and_mode(string id, string label, bool service)
    {
        var m = PhoneModes.Identify(id);
        Assert.NotNull(m);
        Assert.Equal(label, m!.Label);
        Assert.Equal(service, m.Service);
    }

    [Theory]
    [InlineData(@"USB\VID_046D&PID_C52B\5&1")]   // Logitech receiver
    [InlineData(@"USB\VID_05AC&PID_024F\5&1")]   // an Apple keyboard is not an iPhone
    [InlineData(@"USB\VID_0E8D&PID_0608&MI_00\6&1")]   // the Bluetooth of a laptop with a MediaTek card
    [InlineData(@"USB\VID_0E8D&PID_7612\5&1")]   // a MediaTek Wi-Fi stick
    [InlineData(@"USB\VID_0B05&PID_17D2\5&1")]   // Asus USB-AC56
    [InlineData(@"USB\VID_17EF&PID_7205\5&1")]   // Lenovo's USB network adapter
    [InlineData(@"USB\VID_04E8&PID_A101\5&1")]   // Samsung's
    [InlineData(@"USB\VID_2717&PID_0011\5&1")]
    [InlineData("")]
    [InlineData(null)]
    public void Ignores_non_phones(string? id) => Assert.Null(PhoneModes.Identify(id));

    [Theory]
    [InlineData(@"USB\VID_0E8D&PID_2000\1", DriverFamily.MediaTek)]
    [InlineData(@"USB\VID_05C6&PID_9008\1", DriverFamily.Qualcomm)]
    [InlineData(@"USB\VID_04E8&PID_685D\1", DriverFamily.Samsung)]
    [InlineData(@"USB\VID_1782&PID_4D00\1", DriverFamily.Unisoc)]
    [InlineData(@"USB\VID_18D1&PID_D00D\1", DriverFamily.Adb)]
    [InlineData(@"USB\VID_339B&PID_1\1", DriverFamily.Huawei)]
    [InlineData(@"USB\VID_05AC&PID_1227\1", DriverFamily.Apple)]
    [InlineData(@"USB\VID_22B8&PID_1\1", DriverFamily.Adb)]
    public void Knows_the_driver_family(string id, DriverFamily family)
    {
        var m = PhoneModes.Identify(id)!;
        Assert.Equal(family, m.Family);
        Assert.NotEqual(string.Empty, PhoneModes.DriverHint(m.Family));
    }

    [Fact]
    public void Every_service_mode_has_an_arabic_hint()
    {
        foreach (var vid in PhoneModes.KnownVids)
        {
            int adapters = 0;
            for (int pid = 0; pid <= 0xFFFF; pid += 1)
            {
                // only probe PIDs that the table names explicitly is enough, but a full sweep
                // per vendor is cheap and also proves Identify never throws
                var m = PhoneModes.Identify(new UsbId(vid, (ushort)pid, null, ""));
                if (vid == 0x05AC && m is null) continue;      // an Apple keyboard, mouse or webcam
                if (m is null) { adapters++; continue; }       // a network adapter under a phone maker's number
                if (m.Service) Assert.False(string.IsNullOrWhiteSpace(m.HintAr), m.Label);
            }
            Assert.InRange(adapters, 0, 60);
        }
    }
}

public class ChipPlatformTests
{
    [Theory]
    [InlineData("mt6789", "", ChipVendor.MediaTek)]
    [InlineData("kalama", "SM8550", ChipVendor.Qualcomm)]
    [InlineData("ums9230", "", ChipVendor.Unisoc)]
    [InlineData("exynos9820", "", ChipVendor.Exynos)]
    [InlineData("zuma", "", ChipVendor.Tensor)]
    [InlineData("gs201", "", ChipVendor.Tensor)]
    [InlineData("kirin990", "", ChipVendor.Kirin)]
    [InlineData("", "MT6833", ChipVendor.MediaTek)]
    [InlineData("", "", ChipVendor.Other)]
    [InlineData(null, null, ChipVendor.Other)]
    public void Detects_the_chip_vendor(string? plat, string? chip, ChipVendor want) => Assert.Equal(want, ChipPlatform.Detect(plat, chip));
}

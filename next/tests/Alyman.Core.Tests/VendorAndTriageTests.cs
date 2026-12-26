using Alyman.Core.Drivers;
using Alyman.Core.Pc;

namespace Alyman.Core.Tests;

public sealed class VendorSuiteTests
{
    [Fact]
    public void Every_7zip_file_is_pinned_by_a_full_sha256()
    {
        foreach (var h in new[] { SevenZip.ReaderSha256, SevenZip.SetupSha256, SevenZip.ExeSha256, SevenZip.DllSha256 })
            Assert.Equal(32, Convert.FromHexString(h).Length);
    }

    [Fact]
    public void Huawei_and_Honor_devices_find_their_maker()
    {
        Assert.Same(VendorSuites.Huawei, VendorSuites.For([@"USB\VID_12D1&PID_107E&MI_01"]));
        Assert.Same(VendorSuites.Honor, VendorSuites.For([@"USB\VID_339B&PID_107E"]));
        Assert.Same(VendorSuites.Honor, VendorSuites.For([@"USB\VID_339B"]));
        Assert.Null(VendorSuites.For([@"USB\VID_22D9&PID_2769"]));
        Assert.Null(VendorSuites.For([]));
    }

    [Theory]
    [InlineData("https://consumer-tkbdownload.huawei.com/ctkbfm/servlet/download/x.exe", true)]
    [InlineData("https://consumer-tkb.huawei.com/weknow/servlet/download/public?contextNo=W00018218", true)]
    [InlineData("http://consumer-tkbdownload.huawei.com/x.exe", false)]
    [InlineData("https://consumer-tkbdownload.huawei.com:8443/x.exe", false)]
    [InlineData("https://evil@consumer-tkbdownload.huawei.com/x.exe", false)]
    [InlineData("https://consumer-tkbdownload.huawei.com.evil.com/x.exe", false)]
    [InlineData("https://iknow-dl.service.hihonor.com/x.zip", false)]
    public void Huawei_download_only_from_huawei(string url, bool ok) =>
        Assert.Equal(ok, VendorSuites.IsTrustedDownload(VendorSuites.Huawei, new Uri(url)));

    [Fact]
    public void Honor_download_only_from_honor()
    {
        Assert.True(VendorSuites.IsTrustedDownload(VendorSuites.Honor, new Uri("https://iknow-dl.service.hihonor.com/ctkbfm/x.zip")));
        Assert.False(VendorSuites.IsTrustedDownload(VendorSuites.Honor, new Uri("https://consumer-tkbdownload.huawei.com/x.exe")));
        Assert.False(VendorSuites.IsTrustedDownload(VendorSuites.Honor, null));
    }

    [Theory]
    [InlineData("CN=\"Huawei Technologies Co., Ltd.\", O=\"Huawei Technologies Co., Ltd.\", L=Shenzhen, C=CN", true)]
    [InlineData("CN=\"Huawei Technologies Co., Ltd. Fake\", O=Fake Ltd, C=CN", false)]
    [InlineData("O=\"Not Huawei Technologies Co., Ltd.\"", false)]
    [InlineData("", false)]
    public void Huawei_installer_signer(string subject, bool ok) => Assert.Equal(ok, VendorSuites.IsSigner(VendorSuites.Huawei, subject));

    [Fact]
    public void Honor_installer_signer() =>
        Assert.True(VendorSuites.IsSigner(VendorSuites.Honor, "CN=\"Honor Device Co., Ltd.\", O=\"Honor Device Co., Ltd.\", L=Shenzhen, S=Guangdong, C=CN"));

    [Theory]
    [InlineData("Software/HonorSuite_11.0.0.738_OVE.exe", true)]
    [InlineData("HonorSuite_11.0.0.738_OVE.exe", true)]
    [InlineData("Software/HonorSuite_.exe", false)]           // no version: not the installer
    [InlineData("Software/HonorSuite.exe", false)]
    [InlineData("a/b/HonorSuite_1.exe", false)]
    [InlineData("../HonorSuite_1.exe", false)]
    [InlineData("Software/HonorSuite_1.exe.txt", false)]
    public void Honor_installer_inside_the_zip(string entry, bool ok) => Assert.Equal(ok, VendorSuites.IsInner(VendorSuites.Honor, entry));

    [Fact]
    public void Seven_zip_is_pinned()
    {
        Assert.Equal(64, SevenZip.ReaderSha256.Length);
        Assert.Equal(64, SevenZip.SetupSha256.Length);
        Assert.Equal("https", SevenZip.Setup.Scheme);
    }
}

public sealed class TriageTests
{
    private static readonly string[] Working =
    [
        @"PCI\VEN_1002&DEV_67DF&SUBSYS_34171462&REV_E7\4&280B1369&0&0009",
        @"HID\VID_046D&PID_C52B&MI_00\8&2A2D4B1&0&0000",
        @"USB\VID_046D&PID_C52B\5&1A2B3C&0&2",
    ];

    [Fact]
    public void The_graphics_card_hdmi_sound_from_the_log_is_minor()
    {
        string id = @"PCI\VEN_1002&DEV_AAF0&SUBSYS_AAF01462&REV_00\4&280B1369&0&0109";
        Assert.Equal(DeviceProblem.GpuAudio, DeviceProblem.Triage(id, "High Definition Audio Controller", [@"PCI\VEN_1002&DEV_AAF0&CC_040300", @"PCI\CC_0403"], Working));
        Assert.Equal(DeviceProblem.GpuAudio, DeviceProblem.Triage(id, "وحدة تحكم صوت", [@"PCI\CC_0403"], []));      // any Windows language
        Assert.Equal(DeviceProblem.GpuAudio, DeviceProblem.Triage(@"HDAUDIO\FUNC_01&VEN_10DE&DEV_0083&SUBSYS_10DE0000\5&1", "NVIDIA High Definition Audio", [], []));
    }

    [Fact]
    public void A_phone_network_interface_is_minor_but_its_flash_ports_are_not()
    {
        // Driver-Needed.json: code 48 on the Qualcomm phone's tethering interface
        Assert.Equal(DeviceProblem.PhoneNetwork, DeviceProblem.Triage(@"USB\VID_05C6&PID_90DB&MI_02\7&2D2F8C1&0&0002",
            "Qualcomm Wireless HS-USB Ethernet Adapter 90DB #2", [@"USB\Class_FF&SubClass_FF&Prot_50"], []));
        Assert.Equal(DeviceProblem.PhoneNetwork, DeviceProblem.Triage(@"USB\VID_04E8&PID_6863&MI_00\6&1",
            "SAMSUNG Mobile USB Remote NDIS Network Device", [], []));
        Assert.Equal(DeviceProblem.PhoneNetwork, DeviceProblem.Triage(@"USB\VID_04E8&PID_6863&MI_00\6&1", "جهاز", [@"USB\Class_E0&SubClass_01&Prot_03"], []));
        Assert.Null(DeviceProblem.Triage(@"USB\VID_05C6&PID_9008\5&1", "QUSB_BULK_CID:0402", [], []));
        Assert.Null(DeviceProblem.Triage(@"USB\VID_04E8&PID_685D&MI_00\6&1", "SAMSUNG Mobile USB Modem", [@"USB\Class_02&SubClass_02"], []));
    }

    [Fact]
    public void The_graphics_card_itself_and_the_onboard_sound_are_real()
    {
        Assert.Null(DeviceProblem.Triage(@"PCI\VEN_1002&DEV_67DF&SUBSYS_34171462\4&1", "AMD Radeon RX 580", [@"PCI\CC_030000"], []));
        Assert.Null(DeviceProblem.Triage(@"PCI\VEN_1022&DEV_1487&SUBSYS_7C371462\4&2", "High Definition Audio Controller", [@"PCI\CC_0403"], []));
        Assert.Null(DeviceProblem.Triage(@"HDAUDIO\FUNC_01&VEN_10EC&DEV_0897\4&3", "Realtek High Definition Audio", [], []));
    }

    [Fact]
    public void A_spare_interface_of_a_working_mouse_is_minor()
    {
        Assert.Equal(DeviceProblem.ExtraInterface, DeviceProblem.Triage(@"HID\VID_046D&PID_C52B&MI_02&COL01\8&3", "HID-compliant vendor-defined device", [@"HID_DEVICE_UP:FF00_U:0001"], Working));
        Assert.Equal(DeviceProblem.ExtraInterface, DeviceProblem.Triage(@"USB\VID_046D&PID_C52B&MI_02\7&1", "USB Input Device", [@"USB\Class_03"], Working));
    }

    [Theory]
    [InlineData(@"ACPI\PNP0303\0", 24, true, false, false, true)]     // the shop's PC: empty ports, USB keyboard and mouse
    [InlineData(@"ACPI\PNP0F03\0", 24, false, true, false, true)]
    [InlineData(@"acpi\pnp0f13\4&1", 24, false, true, false, true)]
    [InlineData(@"ACPI\PNP0303\0", 24, false, true, false, false)]    // no other keyboard works
    [InlineData(@"ACPI\PNP0F03\0", 24, true, false, false, false)]    // no other mouse works
    [InlineData(@"ACPI\PNP0303\0", 24, true, true, true, false)]      // a laptop's own keyboard
    [InlineData(@"ACPI\PNP0303\0", 10, true, true, false, false)]     // another fault
    [InlineData(@"ACPI\PNP0501\0", 24, true, true, false, false)]     // a serial port
    [InlineData(@"USB\VID_0E8D&PID_2000\5&9", 24, true, true, false, false)]
    public void An_empty_ps2_port_is_minor_only_beside_a_working_one(string id, int code, bool keyboard, bool mouse, bool laptop, bool minor) =>
        Assert.Equal(minor ? DeviceProblem.EmptyPs2Port : null, DeviceProblem.EmptyPs2(id, code, keyboard, mouse, laptop));

    [Fact]
    public void Real_problems_stay_real()
    {
        // the main mouse function itself
        Assert.Null(DeviceProblem.Triage(@"HID\VID_046D&PID_C52B&MI_01&COL01\8&4", "HID-compliant mouse", ["HID_DEVICE_SYSTEM_MOUSE"], Working));
        // nothing else of that device works
        Assert.Null(DeviceProblem.Triage(@"HID\VID_1532&PID_0084&MI_02\8&5", "HID device", [], Working));
        // the parent working is not enough: the sibling must be a function
        Assert.Null(DeviceProblem.Triage(@"USB\VID_046D&PID_C52B&MI_02\7&1", "x", [], [@"USB\VID_046D&PID_C52B\5&1A2B3C&0&2"]));
        // a phone interface is always real, whatever works next to it
        Assert.Null(DeviceProblem.Triage(@"USB\VID_04E8&PID_6860&MI_01\7&2", "SAMSUNG Android ADB", [], [@"USB\VID_04E8&PID_6860&MI_00\7&1"]));
        // Android's own class on an unknown brand
        Assert.Null(DeviceProblem.Triage(@"USB\VID_1234&PID_5678&MI_01\7&3", "ADB Interface", [@"USB\Class_FF&SubClass_42&Prot_01"], [@"USB\VID_1234&PID_5678&MI_00\7&2"]));
        Assert.Null(DeviceProblem.Triage(@"USB\VID_0E8D&PID_2000\5&9", "MT65xx Preloader", [], []));
        // the Wi-Fi half of an adapter whose Bluetooth half works, and a laptop's Bluetooth from a phone chip maker
        Assert.Null(DeviceProblem.Triage(@"USB\VID_0BDA&PID_C820&MI_02\7&3", "802.11ac NIC", [@"USB\Class_FF&SubClass_FF&Prot_FF"], [@"USB\VID_0BDA&PID_C820&MI_00\7&2"]));
        Assert.Null(DeviceProblem.Triage(@"USB\VID_0E8D&PID_7961&MI_03\7&3", "Wireless_Device", [@"USB\Class_FF"], [@"USB\VID_0E8D&PID_7961&MI_00\7&2"]));
        Assert.Null(DeviceProblem.Triage(@"USB\VID_0E8D&PID_0608&MI_00\7&1", "Bluetooth Adapter", [@"USB\Class_E0&SubClass_01&Prot_01"], []));
        Assert.Null(DeviceProblem.Triage("", "", [], []));
    }
}

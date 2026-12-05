using Alyman.Core.Drivers;

namespace Alyman.Core.Tests;

public sealed class MtpTests
{
    private static readonly HashSet<string> Installed = new(StringComparer.OrdinalIgnoreCase) { "WinUSB", "ssudbus" };

    [Fact]
    public void Every_filter_on_the_WPD_class_goes()
    {
        var p = Mtp.PlanFilters(["WinUSB", " ", "badfilter"], wpdClass: true, Installed.Contains);
        Assert.Empty(p.Keep);
        Assert.Equal(["WinUSB", "badfilter"], p.Drop);
        Assert.True(p.Changes);
    }

    [Fact]
    public void Elsewhere_only_filters_without_a_service_go()
    {
        var p = Mtp.PlanFilters(["ssudbus", "ghostflt", "winusb"], wpdClass: false, Installed.Contains);
        Assert.Equal(["ssudbus", "winusb"], p.Keep);
        Assert.Equal(["ghostflt"], p.Drop);
        Assert.False(Mtp.PlanFilters(["ssudbus"], false, Installed.Contains).Changes);
        Assert.False(Mtp.PlanFilters([], true, Installed.Contains).Changes);
    }

    [Theory]
    [InlineData("VID_04E8&PID_6860", true)]
    [InlineData("vid_2717&pid_ff48", true)]
    [InlineData("VID_046D&PID_C52B", false)]   // a mouse receiver
    [InlineData("ROOT_HUB30", false)]
    public void Phone_usb_keys(string key, bool phone) => Assert.Equal(phone, Mtp.IsPhoneUsbKey(key));

    [Fact]
    public void Foreign_WPD_packages_and_which_are_safe_to_remove()
    {
        DriverPackage[] all =
        [
            new("oem12.inf", "ssudmtp.inf", "SAMSUNG Electronics Co., Ltd.", "WPD", "2.19.1.0"),
            new("oem13.inf", "ssudmdm.inf", "SAMSUNG Electronics Co., Ltd.", "Modem", "2.19.1.0"),
            new("oem20.inf", "xmtp.inf", "Some Vendor", "WPD", "1.0.0.0"),
        ];
        var f = Mtp.ForeignWpdPackages(all);
        Assert.Equal(["oem12.inf", "oem20.inf"], f.Select(p => p.Published));
        Assert.True(Mtp.SafeToRemove(f[0]));
        Assert.False(Mtp.SafeToRemove(f[1]));     // only reported
    }

    [Theory]
    [InlineData("MTP_Helper", "C:\\x\\helper.exe", true)]
    [InlineData("Agent", "\"C:\\Tools\\wpd-fix.exe\" /silent", true)]
    [InlineData("MiniTool", "C:\\MiniTool\\mtp.exe", false)]
    [InlineData("SecurityHealth", "C:\\Windows\\system32\\SecurityHealthSystray.exe", false)]
    [InlineData("Smartmtpx", "C:\\a.exe", false)]           // the word must stand alone
    public void Startup_suspects(string name, string cmd, bool suspect) => Assert.Equal(suspect, Mtp.IsSuspectStartup(name, cmd));

    [Fact]
    public void Broken_MTP_is_any_failing_portable_device_but_not_ADB()
    {
        Assert.True(Mtp.IsBrokenMtp("WPD", "Galaxy A51", @"USB\VID_04E8&PID_6860&MI_00\6&1", 28));
        Assert.True(Mtp.IsBrokenMtp("", "MTP USB Device", @"USB\VID_2717&PID_FF40\1", 10));
        Assert.True(Mtp.IsBrokenMtp("Other", "x", @"USB\VID_1&PID_2&MS_COMP_MTP\1", 1));
        Assert.False(Mtp.IsBrokenMtp("WPD", "Galaxy A51", @"USB\VID_04E8\1", 0));
        Assert.False(Mtp.IsBrokenMtp("WPD", "Galaxy A51", @"USB\VID_04E8\1", 45));   // just unplugged
        Assert.False(Mtp.IsBrokenMtp("AndroidUsbDeviceClass", "MTP ADB", @"USB\VID_04E8\1", 28));
    }

    [Theory]
    [InlineData("USB\\Class_06&SubClass_01&Prot_01", "", BindKind.Mtp)]
    [InlineData("USB\\MS_COMP_MTP", "", BindKind.Mtp)]
    [InlineData("USB\\Class_ff&SubClass_42&Prot_03", "Android", BindKind.Fastboot)]
    [InlineData("USB\\Class_ff&SubClass_42&Prot_01", "Android", BindKind.Adb)]
    [InlineData("USB\\Class_02&SubClass_02", "", BindKind.Serial)]
    [InlineData("USB\\VID_0E8D&PID_2000", "MT65xx Preloader", BindKind.Serial)]
    [InlineData("USB\\VID_1234&PID_0001", "Unknown device", BindKind.None)]
    public void Guess_what_an_interface_is(string id, string name, BindKind want) => Assert.Equal(want, Mtp.Guess([id], name));

    [Fact]
    public void Each_kind_picks_the_right_driver_line_inside_the_INF()
    {
        Assert.Matches(Mtp.DescriptionFor(BindKind.Mtp), "MTP USB Device");
        Assert.Matches(Mtp.DescriptionFor(BindKind.Serial), "USB Serial Device");
        Assert.Matches(Mtp.DescriptionFor(BindKind.Adb), "Android Composite ADB Interface");
        Assert.Matches(Mtp.DescriptionFor(BindKind.Fastboot), "Android Bootloader Interface");
        Assert.DoesNotMatch(Mtp.DescriptionFor(BindKind.Fastboot), "Android Composite ADB Interface");
        Assert.Throws<ArgumentOutOfRangeException>(() => Mtp.DescriptionFor(BindKind.None));
    }

    [Fact]
    public void ADB_INF_detection()
    {
        Assert.True(Mtp.IsAdbInf("Class=AndroidUsbDeviceClass\n%CompositeAdbInterface% = \"Android Composite ADB Interface\"\n\"Android Bootloader Interface\""));
        Assert.False(Mtp.IsAdbInf("Class=Ports\n\"USB Serial Device\""));
    }

    [Fact]
    public void SetupApi_keeps_only_Samsung_or_MTP_attempts_and_their_telling_lines()
    {
        string[] log =
        [
            ">>>  [Device Install (Hardware initiated) - USB\\VID_046D&PID_C52B\\1]",
            "     dvi: Selected Driver: mouse",
            "<<<  [Exit status: SUCCESS]",
            ">>>  [Device Install (Hardware initiated) - USB\\VID_04E8&PID_6860&MI_00\\6&1]",
            "     dvi: Searching for hardware ID(s):",
            "     dvi:      Selected Driver:",
            "     dvi:           Inf Name - oem12.inf",
            "!!!  dvi: Device install failed.",
            "<<<  [Exit status: FAILURE(0xe0000219)]",
        ];
        var r = Mtp.SetupApiFailures(log);
        Assert.Equal(">>>  [Device Install (Hardware initiated) - USB\\VID_04E8&PID_6860&MI_00\\6&1]", r[0]);
        Assert.Contains(r, l => l.Contains("oem12.inf", StringComparison.Ordinal));
        Assert.Contains(r, l => l.Contains("failed", StringComparison.Ordinal));
        Assert.DoesNotContain(r, l => l.Contains("Searching", StringComparison.Ordinal));
        Assert.DoesNotContain(r, l => l.Contains("mouse", StringComparison.Ordinal));
        Assert.Empty(Mtp.SetupApiFailures(log.Take(3)));
    }

    [Theory]
    [InlineData(@"USB\VID_0E8D&PID_2000\5&1A2B&0&1", true)]
    [InlineData(@"SWD\WPDBUSENUM\_??_USBSTOR#DISK&VEN_SAMSUNG#7&2&0#{53F56307}", true)]
    [InlineData("abc", false)]
    [InlineData("has space\\x", false)]
    [InlineData("a|b|c|d", false)]
    [InlineData("quote\"x", false)]
    [InlineData(null, false)]
    public void Instance_ids_from_the_page(string? id, bool ok) => Assert.Equal(ok, Mtp.IsValidInstanceId(id));
}

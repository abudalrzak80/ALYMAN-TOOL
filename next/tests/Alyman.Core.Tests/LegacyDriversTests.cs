using Alyman.Core.Drivers;
using Xunit;

namespace Alyman.Core.Tests;

public class LegacyDriversTests
{
    private const string Whcp = "CN=Microsoft Windows Hardware Compatibility Publisher, O=Microsoft Corporation, L=Redmond, S=Washington, C=US";
    private const string Mtk = "CN=MediaTek Inc., O=MediaTek Inc., L=Hsinchu, C=TW";

    [Fact]
    public void A_makers_own_signature_on_its_own_kernel_file_is_the_old_kind()
    {
        Assert.Equal(DriverTrust.CrossSigned, LegacyDrivers.Judge(Mtk, [@"%12%\usb2ser.sys"]));
        Assert.Equal(DriverTrust.Microsoft, LegacyDrivers.Judge(Whcp, [@"%12%\qcusbser.sys"]));
        Assert.Equal(DriverTrust.NotSigned, LegacyDrivers.Judge(null, [@"%12%\libusb0.sys"]));
    }

    [Fact]
    public void A_package_that_only_uses_windows_own_drivers_brings_nothing_of_its_own_into_the_kernel()
    {
        Assert.Equal(DriverTrust.WindowsDriver, LegacyDrivers.Judge("CN=Xiaomi Inc.", [@"%12%\WinUSB.sys", "%12%\\WUDFRd.sys"]));
        Assert.Equal(DriverTrust.WindowsDriver, LegacyDrivers.Judge(null, []));
        Assert.Equal(DriverTrust.CrossSigned, LegacyDrivers.Judge("CN=Xiaomi Inc.", [@"%12%\WinUSB.sys", @"%12%\xmusb.sys"]));   // one own file is enough
    }

    [Fact]
    public void Names_and_policy_read_as_the_technician_needs_them()
    {
        Assert.Equal("MediaTek Inc.", LegacyDrivers.CommonName(Mtk));
        Assert.Equal("usb2ser.sys", LegacyDrivers.Leaf(@"%12%\usb2ser.sys"));
        Assert.False(LegacyDrivers.Policy(19044).Applies);          // Windows 10 21H2: not reached
        Assert.True(LegacyDrivers.Policy(26100).Applies);           // Windows 11 24H2 and later
        Assert.Contains("ما في شي يتأثر", LegacyDrivers.Plan(false, 0)[0], StringComparison.Ordinal);
        Assert.Contains("BROM", LegacyDrivers.Plan(true, 3)[1], StringComparison.Ordinal);
        Assert.Contains("250", LegacyDrivers.Policy(26300).Words, StringComparison.Ordinal);
    }

    [Fact]
    public void An_old_driver_points_to_a_modern_package_for_the_same_device()
    {
        var old = new LegacyDriver("oem31.inf", "Spreadtrum", "4.20", "Ports (COM)", ["sprdvcom.sys"], DriverTrust.CrossSigned, "Spreadtrum", @"usb\vid_1782&pid_4d00", "");
        (string, string, string, IReadOnlyList<string>)[] modern = [("oem44.inf", "UNISOC", "4.20.48.1", [@"usb\vid_1782&pid_4d00"])];
        Assert.Equal("oem44.inf (UNISOC 4.20.48.1)", LegacyDrivers.AlternativeFor(old, modern));
        Assert.Empty(LegacyDrivers.AlternativeFor(old with { FirstHardwareId = @"usb\vid_0e8d&pid_0003" }, modern));
    }
}

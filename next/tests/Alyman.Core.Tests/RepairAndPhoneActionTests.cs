using Alyman.Core.Pc;
using Alyman.Core.Phone;

namespace Alyman.Core.Tests;

public class RepairTests
{
    [Theory]
    [InlineData(0, true)]
    [InlineData(3010, true)]
    [InlineData(87, false)]
    [InlineData(-1, false)]
    public void Dism(int code, bool ok) => Assert.Equal(ok, RepairResult.DismOk(code));

    [Theory]
    [InlineData(0, true)]
    [InlineData(2, true)]
    [InlineData(1, false)]
    [InlineData(3, false)]
    public void Chkdsk(int code, bool clean) => Assert.Equal(clean, RepairResult.ChkdskClean(code));

    [Theory]
    [InlineData("Windows Resource Protection did not find any integrity violations.", SfcOutcome.Clean)]
    [InlineData("Windows Resource Protection found corrupt files and successfully repaired them.", SfcOutcome.Repaired)]
    [InlineData("Windows Resource Protection found corrupt files but was unable to fix some of them.", SfcOutcome.Unfixable)]
    [InlineData("Windows Kaynak Koruması bütünlük ihlali bulamadı.", SfcOutcome.Unknown)]
    public void Sfc(string line, SfcOutcome want) => Assert.Equal(want, RepairResult.Sfc(new[] { "Beginning system scan.", line }));

    [Fact]
    public void Ghost_phones_in_any_language()
    {
        var lines = new[]
        {
            "Microsoft PnP Yardımcı Programı",
            "Örnek Kimliği:            USB\\VID_04E8&PID_6860\\R58M12ABCDE",
            "Cihaz Açıklaması:         SAMSUNG Mobile USB Composite Device",
            "Instance ID:                USB\\VID_0E8D&PID_2000\\5&1A2B3C&0&2",
            "معرّف المثيل:   USB\\VID_046D&PID_C52B\\6&2",               // a mouse receiver: not a phone
            "Instance ID:                USB\\VID_04E8&PID_6860\\R58M12ABCDE", // repeated: listed once
            "Instance ID:                HID\\VID_04E8&PID_7021\\7&1",       // not USB\\
        };
        Assert.Equal(new[] { "USB\\VID_04E8&PID_6860\\R58M12ABCDE", "USB\\VID_0E8D&PID_2000\\5&1A2B3C&0&2" }, RepairResult.GhostPhones(lines));
    }

    [Fact]
    public void Repair_tools_have_unique_keys_and_lookup_works()
    {
        Assert.Equal(RepairTool.All.Count, RepairTool.All.Select(t => t.Key).Distinct().Count());
        Assert.Equal("wureset", RepairTool.For("wureset")!.Key);
        Assert.Null(RepairTool.For("format-c"));
    }
}

public class PhoneActionTests
{
    [Fact]
    public void Reboot_targets()
    {
        Assert.Equal(new[] { "reboot", "download" }, RebootTarget.For("download")!.Args);
        Assert.True(RebootTarget.For("fb-bootloader")!.Fastboot);
        Assert.Equal(new[] { "reboot-bootloader" }, RebootTarget.For("fb-bootloader")!.Args);
        Assert.Null(RebootTarget.For("wipe"));
        Assert.Equal(RebootTarget.All.Count, RebootTarget.All.Select(t => t.Key).Distinct().Count());
    }

    [Theory]
    [InlineData("getprop ro.product.model", true)]
    [InlineData("pm list packages | grep samsung", true)]
    [InlineData("", false)]
    [InlineData("   ", false)]
    [InlineData(null, false)]
    [InlineData("ls\nreboot", false)]
    public void Shell_command(string? cmd, bool ok) => Assert.Equal(ok, ShellCommand.IsValid(cmd));

    [Fact]
    public void Shell_command_length_limit()
    {
        Assert.True(ShellCommand.IsValid(new string('a', ShellCommand.MaxLength)));
        Assert.False(ShellCommand.IsValid(new string('a', ShellCommand.MaxLength + 1)));
    }
}

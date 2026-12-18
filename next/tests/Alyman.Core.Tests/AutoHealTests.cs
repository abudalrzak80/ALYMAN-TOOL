using Alyman.Core.Pc;
using Xunit;

namespace Alyman.Core.Tests;

public class AutoHealTests
{
    [Theory]
    [InlineData(28, HealAction.Driver)]
    [InlineData(48, HealAction.Driver)]
    [InlineData(52, HealAction.Sign)]
    [InlineData(22, HealAction.Enable)]
    [InlineData(44, HealAction.Restart)]
    [InlineData(19, HealAction.Filters)]
    [InlineData(39, HealAction.Filters)]
    [InlineData(10, HealAction.Reinstall)]
    [InlineData(43, HealAction.Reinstall)]
    [InlineData(14, HealAction.Reboot)]
    [InlineData(29, HealAction.Bios)]
    [InlineData(47, HealAction.Replug)]
    [InlineData(999, HealAction.Reinstall)]
    public void Code_picks_the_first_step(int code, HealAction expected) => Assert.Equal(expected, AutoHeal.ActionFor(code));

    [Fact]
    public void Reboot_bios_and_replug_are_not_driver_work()
    {
        Assert.False(AutoHeal.NeedsDriverWork(HealAction.Reboot));
        Assert.False(AutoHeal.NeedsDriverWork(HealAction.Bios));
        Assert.False(AutoHeal.NeedsDriverWork(HealAction.Replug));
        Assert.True(AutoHeal.NeedsDriverWork(HealAction.Driver));
        Assert.True(AutoHeal.NeedsDriverWork(HealAction.Reinstall));
    }

    [Fact]
    public void Ids_dedupe_and_fall_back_to_the_instance_id()
    {
        Assert.Equal(["USB\\VID_0E8D&PID_2000&REV_0100", "USB\\VID_0E8D&PID_2000"],
            AutoHeal.Ids(["USB\\VID_0E8D&PID_2000&REV_0100", "usb\\vid_0e8d&pid_2000&rev_0100", "USB\\VID_0E8D&PID_2000", " "], "x"));
        Assert.Equal(["USB\\VID_0E8D&PID_0003"], AutoHeal.Ids([], @"USB\VID_0e8d&PID_0003\5&1A2B&0&1"));
        Assert.Empty(AutoHeal.Ids([], @"ROOT\LEGACY\0000"));
    }

    [Fact]
    public void Keys_keep_specific_forms_and_drop_class_ids()
    {
        var keys = AutoHeal.Keys([
            "USB\\VID_05C6&PID_9008&REV_0000", "USB\\VID_22B8&PID_2E82&MI_01", "USB\\Class_FF&SubClass_FF&Prot_FF", "USB\\COMPOSITE",
            "PCI\\VEN_8086&DEV_A0E8&SUBSYS_0", "PCI\\CC_0C0330", "ACPI\\INT33A1", "*PNP0A08", "HID\\VID_046D&PID_C52B",
        ]);
        Assert.Equal(["USB\\VID_05C6&PID_9008", "USB\\VID_22B8&PID_2E82&MI_01", "PCI\\VEN_8086&DEV_A0E8", "ACPI\\INT33A1", "HID\\VID_046D&PID_C52B"], keys);
    }

    [Fact]
    public void Inf_must_name_the_whole_id()
    {
        string inf = "[Models]\n%Port% = Install, USB\\VID_0E8D&PID_2000&MI_02\n%Pci% = P, PCI\\VEN_8086&DEV_12345\n";
        Assert.True(AutoHeal.InfNames(inf, ["USB\\VID_0E8D&PID_2000"]));                 // the interface form still counts
        Assert.True(AutoHeal.InfNames(inf.ToLowerInvariant(), ["USB\\VID_0E8D&PID_2000&MI_02"]));
        Assert.False(AutoHeal.InfNames(inf, ["USB\\VID_0E8D&PID_200"]));                 // a prefix of another PID
        Assert.False(AutoHeal.InfNames(inf, ["PCI\\VEN_8086&DEV_1234"]));                // DEV_1234 is not DEV_12345
        Assert.False(AutoHeal.InfNames("x = y, HID\\USB\\VID_0E8D&PID_2000", ["USB\\VID_0E8D&PID_2000"]));   // inside a longer ID
        Assert.False(AutoHeal.InfNames(inf, []));
    }

    [Fact]
    public void Windows_update_match_is_exact()
    {
        string[] ids = ["USB\\VID_05C6&PID_9008&REV_0000", "USB\\VID_05C6&PID_9008"];
        Assert.True(AutoHeal.WuMatches("usb\\vid_05c6&pid_9008", ids));
        Assert.False(AutoHeal.WuMatches("USB\\VID_05C6", ids));
        Assert.False(AutoHeal.WuMatches(null, ids));
        Assert.False(AutoHeal.WuMatches("", ids));
    }

    [Fact]
    public void Catalog_url_drops_the_revision_and_escapes()
    {
        Assert.Equal("https://www.catalog.update.microsoft.com/Search.aspx?q=USB%5CVID_05C6%26PID_9008",
            AutoHeal.CatalogUrl("USB\\VID_05C6&PID_9008&REV_0000"));
    }

    [Fact]
    public void Needed_list_replaces_and_forgets_by_id()
    {
        var a = new NeededDriver("USB\\A\\1", "A", "", ["x"], "code 28", DateTime.MinValue, "u");
        var b = new NeededDriver("USB\\B\\1", "B", "", ["y"], "code 28", DateTime.MinValue, "u");
        var list = AutoHeal.Remember(AutoHeal.Remember([a], b), a with { State = "code 10" });
        Assert.Equal(2, list.Count);
        Assert.Equal("code 10", list.Single(x => x.Id == "USB\\A\\1").State);
        Assert.Equal([b], AutoHeal.Forget(list, "usb\\a\\1"));
    }

    [Fact]
    public void State_words()
    {
        Assert.Equal("gone", AutoHeal.State(null));
        Assert.Equal("ok", AutoHeal.State(0));
        Assert.Equal("code 28", AutoHeal.State(28));
    }

    [Theory]
    [InlineData(@"USB\VID_05C6&PID_9008\5&1", 28, true)]     // EDL with no driver: nobody can use it, give it one
    [InlineData(@"USB\VID_0E8D&PID_0003\5&1", 1, true)]
    [InlineData(@"USB\VID_05C6&PID_9008\5&1", 10, false)]    // has a driver: maybe another tool's, hands off
    [InlineData(@"USB\VID_04E8&PID_685D\5&1", 52, false)]
    [InlineData(@"USB\VID_04E8&PID_6860&MI_01\6&1", 10, false)]
    [InlineData(@"USBDK\SOMETHING\1", 10, false)]
    [InlineData(@"USB\VID_046D&PID_C52B\5&1", 10, true)]     // not a phone (a mouse receiver): repaired as before
    [InlineData(@"PCI\VEN_10EC&DEV_8168\4&1", 31, true)]
    public void On_its_own_a_phone_that_has_a_driver_is_left_alone(string id, int code, bool may)
        => Assert.Equal(may, AutoHeal.AutoMayTouch(id, code));

    [Fact]
    public void The_guard_puts_back_by_itself_only_when_no_tool_can_be_using_the_phone()
    {
        Assert.False(AutoHeal.AutoMayRestore(service: true, working: true));    // EDL on WinUSB that works: maybe a tool's choice
        Assert.True(AutoHeal.AutoMayRestore(service: true, working: false));
        Assert.True(AutoHeal.AutoMayRestore(service: false, working: true));    // MTP/ADB swapped by Windows Update
    }

    [Fact]
    public void The_logon_task_never_stops_and_needs_no_prompt()
    {
        string xml = StartupTask.Xml(@"DESKTOP-1\Abu & Zain", @"C:\ALYMAN\ALYMAN.exe");
        var doc = System.Xml.Linq.XDocument.Parse(xml);
        System.Xml.Linq.XNamespace t = "http://schemas.microsoft.com/windows/2004/02/mit/task";
        Assert.Equal("PT0S", doc.Descendants(t + "ExecutionTimeLimit").Single().Value);           // not the 3-day default
        Assert.Equal("HighestAvailable", doc.Descendants(t + "RunLevel").Single().Value);          // admin without a UAC prompt
        Assert.Equal("false", doc.Descendants(t + "DisallowStartIfOnBatteries").Single().Value);
        Assert.Equal(@"DESKTOP-1\Abu & Zain", doc.Descendants(t + "UserId").First().Value);
        Assert.Equal(@"C:\ALYMAN\ALYMAN.exe", doc.Descendants(t + "Command").Single().Value);
        Assert.Equal(StartupTask.TrayArg, doc.Descendants(t + "Arguments").Single().Value);
    }
}

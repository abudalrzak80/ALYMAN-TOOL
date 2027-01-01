using Alyman.Core.Devices;
using Xunit;

namespace Alyman.Core.Tests;

public class NextStepTests
{
    private static readonly PhoneMode Edl = PhoneModes.Identify(@"USB\VID_05C6&PID_9008\5&1")!;
    private static readonly PhoneMode SamsungMtp = PhoneModes.Identify(@"USB\VID_04E8&PID_6860\R5CX")!;

    private static PhoneSituation S(PhoneMode mode, params PhonePart[] parts) => new("k", "SM-A546E", mode, parts);
    private static PhonePart Ok(string id = @"USB\VID_04E8&PID_6860&MI_00\6&1", string name = "MTP") => new(id, name, 0);

    [Fact]
    public void A_missing_driver_offers_the_repair_of_that_exact_part()
    {
        var s = NextSteps.Decide(S(Edl, new PhonePart(@"USB\VID_05C6&PID_9008\5&1", "QHSUSB_BULK", 28)));
        Assert.Equal((StepLevel.Problem, "driver", "heal", @"USB\VID_05C6&PID_9008\5&1"), (s.Level, s.Rule, s.Action, s.Arg));
        Assert.Equal("ناقصه تعريف", s.Sentence);
        Assert.Contains("رمز 10", NextSteps.Decide(S(SamsungMtp, Ok(), new PhonePart(@"USB\VID_04E8&PID_6860&MI_02\6&2", "ADB", 10))).Sentence, StringComparison.Ordinal);
    }

    [Fact]
    public void A_minor_mark_like_the_tethering_interface_does_not_turn_the_card_red()
    {
        var s = NextSteps.Decide(S(SamsungMtp, Ok(), new PhonePart(@"USB\VID_04E8&PID_6863&MI_00\6&3", "SAMSUNG Mobile USB Remote NDIS Network Device", 48, Minor: true)));
        Assert.Equal(StepLevel.Ready, s.Level);
    }

    [Theory]
    [InlineData(19, "heal", "صلّحه")]
    [InlineData(22, "heal", "شغّله")]
    [InlineData(24, "heal", "صلّحه")]
    [InlineData(14, "", "")]
    [InlineData(47, "", "")]
    public void A_part_with_any_other_mark_is_never_called_working(int code, string action, string label)
    {
        var bad = new PhonePart(@"USB\VID_04E8&PID_6860&MI_02\6&2", "ADB", code);
        var s = NextSteps.Decide(S(SamsungMtp, Ok(), bad) with { LinkLevel = "warn" });
        Assert.Equal((StepLevel.Problem, "mark", action, label, bad.InstanceId), (s.Level, s.Rule, s.Action, s.Label, s.Arg));
        Assert.Contains("رمز " + code.ToString(System.Globalization.CultureInfo.InvariantCulture), s.Sentence, StringComparison.Ordinal);
        Assert.Equal("driver", NextSteps.Decide(S(SamsungMtp, bad, new PhonePart(@"USB\VID_04E8&PID_6860&MI_00\6&1", "MTP", 28))).Rule);     // a missing driver comes first
    }

    [Fact]
    public void A_part_that_is_not_plugged_in_or_only_minor_is_no_fault()
    {
        Assert.Null(NextSteps.Fault([Ok(), new PhonePart("x", "y", 45), new PhonePart("x", "RmNet", 48, Minor: true)]));
        Assert.Equal("samsung-usb", NextSteps.Decide(S(SamsungMtp, Ok(), new PhonePart("x", "y", 45))).Rule);
    }

    [Fact]
    public void Hardware_failure_says_cable_and_offers_no_driver()
    {
        var s = NextSteps.Decide(S(SamsungMtp, new PhonePart(@"USB\VID_04E8&PID_6860\R5CX", "x", 43), new PhonePart(@"USB\VID_04E8&PID_6860&MI_01\6&2", "y", 28)));
        Assert.Equal((StepLevel.Problem, "hardware", ""), (s.Level, s.Rule, s.Action));     // the order: code 43 wins over a missing driver
    }

    [Fact]
    public void The_rules_go_in_order_driver_then_guard_then_cable()
    {
        var swapped = S(SamsungMtp, Ok()) with { GuardKey = @"USB\VID_04E8&PID_6860", LinkLevel = "warn", LinkChip = "USB 1.1 · بطيئة" };
        var g = NextSteps.Decide(swapped);
        Assert.Equal((StepLevel.Attention, "guard", "guard", @"USB\VID_04E8&PID_6860"), (g.Level, g.Rule, g.Action, g.Arg));
        var c = NextSteps.Decide(swapped with { GuardKey = "" });
        Assert.Equal((StepLevel.Attention, "cable"), (c.Level, c.Rule));
        Assert.StartsWith("USB 1.1 · بطيئة", c.Sentence, StringComparison.Ordinal);
        Assert.Equal("samsung-usb", NextSteps.Decide(swapped with { GuardKey = "", LinkLevel = "info" }).Rule);   // USB 2 cable on a USB 3 port: just a note
    }

    [Fact]
    public void A_flash_mode_with_its_driver_is_ready_for_the_tool_and_normal_mode_points_to_the_phone_card()
    {
        var f = NextSteps.Decide(S(Edl, new PhonePart(@"USB\VID_05C6&PID_9008\5&1", "Qualcomm HS-USB QDLoader 9008", 0)));
        Assert.Equal((StepLevel.Ready, "flash", ""), (f.Level, f.Rule, f.Action));
        Assert.Contains("افتح أداة التفليش", f.Sentence, StringComparison.Ordinal);
        var a = NextSteps.Decide(S(SamsungMtp, Ok()) with { HasAdb = true });
        Assert.Equal(("adb", "page", "phone"), (a.Rule, a.Action, a.Arg));
        Assert.Empty(a.Help);                                                    // ADB works: nothing to check
        Assert.Equal("samsung-usb", NextSteps.Decide(S(SamsungMtp, Ok())).Rule);
        var xiaomi = PhoneModes.Identify(@"USB\VID_2717&PID_FF48\abc")!;
        Assert.Equal("connected", NextSteps.Decide(S(xiaomi, Ok())).Rule);
    }

    [Fact]
    public void Auto_blocker_is_something_to_check_on_a_samsung_and_is_turned_back_on()
    {
        var s = NextSteps.Decide(S(SamsungMtp, Ok()));
        Assert.Equal((StepLevel.Ready, ""), (s.Level, s.Action));               // the PC cannot see the setting: no alarm, no button
        Assert.DoesNotContain("Auto Blocker", s.Sentence, StringComparison.Ordinal);
        Assert.Contains(s.Help, x => x.Contains("Auto Blocker", StringComparison.Ordinal) && x.Contains("إطفاء", StringComparison.Ordinal));
        Assert.Contains("صاحبه", s.Help[0], StringComparison.Ordinal);          // the owner unlocks it
        Assert.Contains("رجّع", s.Help[^1], StringComparison.Ordinal);

        var odin = PhoneModes.Identify(@"USB\VID_04E8&PID_685D\x")!;
        Assert.Same(NextSteps.SamsungFlashHelp, NextSteps.Decide(S(odin, Ok())).Help);
        Assert.Empty(NextSteps.Decide(S(Edl, Ok())).Help);
        Assert.Equal("driver", NextSteps.Decide(S(SamsungMtp, new PhonePart(@"USB\VID_04E8&PID_6860\R5CX", "x", 28))).Rule);   // a real fault comes first
    }
}

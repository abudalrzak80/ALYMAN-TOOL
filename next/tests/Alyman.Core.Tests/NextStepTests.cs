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
        Assert.Equal("connected", NextSteps.Decide(swapped with { GuardKey = "", LinkLevel = "info" }).Rule);   // USB 2 cable on a USB 3 port: just a note
    }

    [Fact]
    public void A_flash_mode_with_its_driver_is_ready_for_the_tool_and_normal_mode_points_to_the_phone_card()
    {
        var f = NextSteps.Decide(S(Edl, new PhonePart(@"USB\VID_05C6&PID_9008\5&1", "Qualcomm HS-USB QDLoader 9008", 0)));
        Assert.Equal((StepLevel.Ready, "flash", ""), (f.Level, f.Rule, f.Action));
        Assert.Contains("افتح أداة التفليش", f.Sentence, StringComparison.Ordinal);
        var a = NextSteps.Decide(S(SamsungMtp, Ok()) with { HasAdb = true });
        Assert.Equal(("adb", "page", "phone"), (a.Rule, a.Action, a.Arg));
        Assert.Equal("connected", NextSteps.Decide(S(SamsungMtp, Ok())).Rule);
    }
}

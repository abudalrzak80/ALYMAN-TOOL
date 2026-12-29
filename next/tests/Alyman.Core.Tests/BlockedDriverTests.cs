using Alyman.Core.Devices;
using Alyman.Core.Pc;
using Xunit;

namespace Alyman.Core.Tests;

public class BlockedDriverTests
{
    private static BlockedFacts F(int code, bool? hvci = null, bool? list = null, bool? sb = null, string provider = "Qualcomm Incorporated") =>
        new(code, "Qualcomm HS-USB QDLoader 9008", provider, "2.1.1.2", "oem23.inf", "qcusbser.sys", hvci, list, sb);

    [Fact]
    public void Code_48_names_the_driver_and_blames_memory_integrity_when_it_is_on()
    {
        var a = BlockedDriver.Explain(F(48, hvci: true))!;
        Assert.Contains("Qualcomm HS-USB QDLoader 9008", a.Title, StringComparison.Ordinal);
        Assert.Contains("qcusbser.sys", a.Title, StringComparison.Ordinal);
        Assert.Contains("oem23.inf", a.Title, StringComparison.Ordinal);
        Assert.Contains("سلامة الذاكرة", a.Why, StringComparison.Ordinal);
        Assert.StartsWith("اكبس «دوّر على بديل موقّع»", a.Steps[0], StringComparison.Ordinal);     // the safe step first
        Assert.Contains("Qualcomm Incorporated", a.Steps[1], StringComparison.Ordinal);
        Assert.Contains("رجّعها", a.LastResort, StringComparison.Ordinal);
        Assert.NotEmpty(a.LastResortCost);
    }

    [Fact]
    public void Code_48_with_the_blocklist_warns_harder_and_without_a_known_cause_offers_no_switch()
    {
        var list = BlockedDriver.Explain(F(48, hvci: false, list: true))!;
        Assert.Contains("ثغرة", list.Why, StringComparison.Ordinal);
        Assert.Contains("قائمة حظر", list.LastResort, StringComparison.Ordinal);
        var unknown = BlockedDriver.Explain(F(48))!;
        Assert.Empty(unknown.LastResort);                                    // nothing to turn off when the cause is not known
        Assert.Contains("ممكن", BlockedDriver.Explain(F(48, hvci: true, list: true))!.Why, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(39)]
    [InlineData(52)]
    public void A_driver_the_policy_stopped_is_said_so_and_no_protection_is_offered_to_be_switched_off(int code)
    {
        var a = BlockedDriver.Explain(F(code, hvci: true, sb: true) with { ByPolicy = true })!;
        Assert.Contains("سياسة ويندوز", a.Title, StringComparison.Ordinal);
        Assert.Contains("qcusbser.sys", a.Title, StringComparison.Ordinal);
        Assert.Equal((string.Empty, string.Empty), (a.LastResort, a.LastResortCost));
        Assert.Null(BlockedDriver.Explain(F(39)));
    }

    [Fact]
    public void Code_52_explains_signing_and_test_mode_needs_secure_boot_off()
    {
        var a = BlockedDriver.Explain(F(52, sb: true, provider: "Microsoft"))!;
        Assert.Contains("مش موثوق", a.Title, StringComparison.Ordinal);
        Assert.DoesNotContain(a.Steps, s => s.Contains("موقع Microsoft", StringComparison.Ordinal));   // no "get it from Microsoft's site" for Windows' own
        Assert.Contains("testsigning on", a.LastResort, StringComparison.Ordinal);
        Assert.Contains("Secure Boot", a.LastResort, StringComparison.Ordinal);
        Assert.Contains("testsigning off", a.LastResortCost, StringComparison.Ordinal);
        Assert.Null(BlockedDriver.Explain(F(28)));
    }

    [Fact]
    public void A_phone_card_with_a_refused_driver_says_so_and_offers_a_signed_one()
    {
        var mode = PhoneModes.Identify(@"USB\VID_05C6&PID_9008\5&1")!;
        var s = NextSteps.Decide(new PhoneSituation("k", "EDL", mode, [new(@"USB\VID_05C6&PID_9008\5&1", "QDLoader", 48)]));
        Assert.Equal(("blocked", "heal", "دوّر على بديل موقّع"), (s.Rule, s.Action, s.Label));
        Assert.Contains("رمز 48", s.Sentence, StringComparison.Ordinal);
        Assert.Contains("رمز 52", NextSteps.Decide(new PhoneSituation("k", "EDL", mode, [new(@"USB\VID_05C6&PID_9008\5&1", "QDLoader", 52)])).Sentence, StringComparison.Ordinal);
    }
}

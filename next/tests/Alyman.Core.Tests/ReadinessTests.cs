using Alyman.Core.Pc;

namespace Alyman.Core.Tests;

public sealed class ReadinessTests
{
    private static WindowsFacts Stable(int build = 26100) => new(build, 4349, null, false, 0, true, true, false);

    private static ReadinessRow Row(WindowsFacts f, string key) => FlashReadiness.Evaluate(f).Single(r => r.Key == key);

    [Fact]
    public void A_normal_Windows_11_bench_is_all_fine()
    {
        var rows = FlashReadiness.Evaluate(Stable());
        Assert.DoesNotContain(rows, r => r.Level == Readiness.Warn);
        Assert.Equal("ويندوز 11 24H2 (build 26100.4349)", FlashReadiness.Name(Stable()));
        Assert.DoesNotContain(rows, r => r.Key == "testsign");
    }

    [Fact]
    public void Insider_and_Windows_10_are_flagged()
    {
        var insider = Row(Stable(26340) with { InsiderBranch = "Dev" }, "insider");
        Assert.Equal(Readiness.Warn, insider.Level);
        Assert.Contains("Dev", insider.Detail, StringComparison.Ordinal);
        var w10 = Row(Stable(19045), "insider");
        Assert.Equal(Readiness.Warn, w10.Level);
        Assert.StartsWith("ويندوز 10", w10.Detail, StringComparison.Ordinal);
        Assert.Equal(Readiness.Info, Row(Stable(26340) with { InsiderBranch = " " }, "insider").Level);
    }

    [Fact]
    public void A_preview_build_after_leaving_insider_is_still_flagged()
    {
        var left = Row(Stable(26340) with { InsiderLeft = true }, "insider");
        Assert.Equal(Readiness.Warn, left.Level);
        Assert.Contains("طلعت من Insider", left.Detail, StringComparison.Ordinal);
        var unknown = Row(Stable(26340), "insider");
        Assert.Equal(Readiness.Info, unknown.Level);
        Assert.Contains("تجريبية", unknown.Detail, StringComparison.Ordinal);
        Assert.Contains("أحدث", Row(Stable(29100), "insider").Detail, StringComparison.Ordinal);
        Assert.Equal(Readiness.Ok, Row(Stable(26100) with { InsiderLeft = true }, "insider").Level);   // back on a released build
    }

    [Theory]
    [InlineData(22000, "21H2"), InlineData(22631, "23H2"), InlineData(26200, "25H2"), InlineData(26300, "26H2"), InlineData(28000, "26H1")]
    public void Every_released_windows_11_is_a_normal_one(int build, string version)
    {
        var row = Row(Stable(build), "insider");
        Assert.Equal(Readiness.Ok, row.Level);
        Assert.Contains(version, row.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void Driver_blocking_settings()
    {
        Assert.Equal(Readiness.Warn, Row(Stable() with { MemoryIntegrity = true }, "hvci").Level);
        Assert.Equal(Readiness.Info, Row(Stable() with { MemoryIntegrity = null }, "hvci").Level);
        var sac = Row(Stable() with { SmartAppControl = 1 }, "sac");
        Assert.Equal(Readiness.Warn, sac.Level);
        Assert.Contains("ترجع تشغّله", sac.Fix, StringComparison.Ordinal);    // since 2026 it can be turned on again without a new Windows
        Assert.Equal(Readiness.Info, Row(Stable() with { SmartAppControl = 2 }, "sac").Level);
        Assert.Equal(Readiness.Info, Row(Stable() with { SmartAppControl = null }, "sac").Level);
        Assert.Equal(Readiness.Info, Row(Stable() with { TestSigning = true }, "testsign").Level);
        Assert.Equal(Readiness.Info, Row(Stable() with { SecureBoot = false }, "secureboot").Level);
        Assert.DoesNotContain(FlashReadiness.Evaluate(Stable() with { VulnerableDriverBlocklist = null, SecureBoot = null }),
            r => r.Key is "blocklist" or "secureboot");
    }

    [Fact]
    public void A_long_term_windows_10_is_supported_until_its_own_date()
    {
        var today = new DateTime(2026, 12, 22);
        ReadinessRow Of(string edition, DateTime day, int build = 19044) =>
            FlashReadiness.Evaluate(Stable(build) with { Edition = edition }, today: day).Single(r => r.Key == "insider");

        var iot = Of("IoTEnterpriseS", today);
        Assert.Equal(Readiness.Ok, iot.Level);
        Assert.Contains("2032-01-13", iot.Detail, StringComparison.Ordinal);
        var ltsc = Of("EnterpriseS", today);                                    // three weeks left
        Assert.Equal(Readiness.Warn, ltsc.Level);
        Assert.Contains("2027-01-12", ltsc.Detail, StringComparison.Ordinal);
        Assert.Contains("انتهى دعمها", Of("EnterpriseS", new DateTime(2027, 1, 13)).Detail, StringComparison.Ordinal);
        Assert.Contains("انتهى دعمها", Of("Professional", today).Detail, StringComparison.Ordinal);   // the same build, not long-term
    }
}

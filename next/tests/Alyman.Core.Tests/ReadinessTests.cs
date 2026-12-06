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
        Assert.Equal("ويندوز 11 (build 26100.4349)", FlashReadiness.Name(Stable()));
        Assert.DoesNotContain(rows, r => r.Key == "testsign");
    }

    [Fact]
    public void Insider_and_Windows_10_are_flagged()
    {
        var insider = Row(Stable(26300) with { InsiderBranch = "Dev" }, "insider");
        Assert.Equal(Readiness.Warn, insider.Level);
        Assert.Contains("Dev", insider.Detail, StringComparison.Ordinal);
        var w10 = Row(Stable(19045), "insider");
        Assert.Equal(Readiness.Warn, w10.Level);
        Assert.StartsWith("ويندوز 10", w10.Detail, StringComparison.Ordinal);
        Assert.Equal(Readiness.Info, Row(Stable(26300) with { InsiderBranch = " " }, "insider").Level);
    }

    [Fact]
    public void A_preview_build_after_leaving_insider_is_still_flagged()
    {
        var left = Row(Stable(26300) with { InsiderLeft = true }, "insider");
        Assert.Equal(Readiness.Warn, left.Level);
        Assert.Contains("طلعت من Insider", left.Detail, StringComparison.Ordinal);
        var unknown = Row(Stable(26300), "insider");
        Assert.Equal(Readiness.Info, unknown.Level);
        Assert.Contains("26200", unknown.Detail, StringComparison.Ordinal);
        Assert.Equal(Readiness.Ok, Row(Stable(26200), "insider").Level);
        Assert.Equal(Readiness.Ok, Row(Stable(26100) with { InsiderLeft = true }, "insider").Level);   // back on a released build
    }

    [Fact]
    public void Driver_blocking_settings()
    {
        Assert.Equal(Readiness.Warn, Row(Stable() with { MemoryIntegrity = true }, "hvci").Level);
        Assert.Equal(Readiness.Info, Row(Stable() with { MemoryIntegrity = null }, "hvci").Level);
        var sac = Row(Stable() with { SmartAppControl = 1 }, "sac");
        Assert.Equal(Readiness.Warn, sac.Level);
        Assert.Contains("ما بيرجع", sac.Fix, StringComparison.Ordinal);    // turning it off cannot be undone: say so
        Assert.Equal(Readiness.Info, Row(Stable() with { SmartAppControl = 2 }, "sac").Level);
        Assert.Equal(Readiness.Info, Row(Stable() with { SmartAppControl = null }, "sac").Level);
        Assert.Equal(Readiness.Info, Row(Stable() with { TestSigning = true }, "testsign").Level);
        Assert.Equal(Readiness.Info, Row(Stable() with { SecureBoot = false }, "secureboot").Level);
        Assert.DoesNotContain(FlashReadiness.Evaluate(Stable() with { VulnerableDriverBlocklist = null, SecureBoot = null }),
            r => r.Key is "blocklist" or "secureboot");
    }
}

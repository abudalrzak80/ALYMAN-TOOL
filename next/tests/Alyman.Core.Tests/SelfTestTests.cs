using Alyman.Core.Pc;
using Alyman.Core.Reports;
using Xunit;

namespace Alyman.Core.Tests;

public class SelfTestTests
{
    private static Task<(CheckState, string)> Done(CheckState s, string d) => Task.FromResult((s, d));

    [Fact]
    public async Task A_part_that_throws_is_a_fail_with_its_reason_and_the_rest_still_run()
    {
        var bad = await SelfTest.RunAsync("usb", "USB", _ => throw new InvalidOperationException("WMI broke"));
        Assert.Equal(CheckState.Fail, bad.State);
        Assert.Contains("WMI broke", bad.Detail, StringComparison.Ordinal);
        var good = await SelfTest.RunAsync("app", "App", _ => Done(CheckState.Ok, "v1"));
        Assert.Equal(CheckState.Ok, good.State);
    }

    [Fact]
    public async Task A_part_that_hangs_is_a_fail_not_a_hung_self_test()
    {
        var c = await SelfTest.RunAsync("defender", "Defender", async t => { await Task.Delay(Timeout.Infinite, t); return (CheckState.Ok, ""); },
            TimeSpan.FromMilliseconds(100));
        Assert.Equal(CheckState.Fail, c.State);
        Assert.Contains("ما خلص", c.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void Only_a_fail_fails_the_run_a_warning_is_about_the_pc()
    {
        var at = new DateTime(2026, 12, 19, 10, 0, 0, DateTimeKind.Local);
        var warn = new SelfTestReport("11.26.0", at, [new("a", "A", CheckState.Ok, "", 1), new("b", "B", CheckState.Warn, "no WebView2", 1)]);
        Assert.Equal(0, SelfTest.ExitCode(warn));
        Assert.Equal(1, SelfTest.ExitCode(warn with { Checks = [.. warn.Checks, new("c", "C", CheckState.Fail, "boom", 1)] }));
        Assert.Equal(1, SelfTest.ExitCode(warn with { Checks = [] }));          // nothing ran is no pass
        Assert.Equal("نجح 1 · تنبيه 1 · فشل 0", SelfTest.Summary(warn));
        Assert.Contains("⚠ B: no WebView2", SelfTest.Text(warn), StringComparison.Ordinal);
    }

    [Fact]
    public void The_report_loses_what_is_personal_and_keeps_what_finds_bugs()
    {
        string log = @"2026-12-18 10:00 تشغيل v11.25.0 على DESKTOP-TEST01 (Microsoft Windows NT 10.0.19044.0)
C:\Users\Test User\AppData\Local\PMT\adb.exe  ·  someone@example.com
USB\VID_04E8&PID_6860\R5CX30ABCDE  USB\VID_04E8&PID_6860&MI_01\6&1A2B3C&0&0001  IMEI 350000000000000
ALYMAN C:\ALYMAN\logs  build 26100.4349  ticks 638712345678901234";
        string s = ReportScrub.Clean(log, "DESKTOP-TEST01");
        Assert.DoesNotContain("DESKTOP-TEST01", s, StringComparison.Ordinal);
        Assert.DoesNotContain("Test User", s, StringComparison.Ordinal);
        Assert.DoesNotContain("example.com", s, StringComparison.Ordinal);
        Assert.DoesNotContain("R5CX30ABCDE", s, StringComparison.Ordinal);
        Assert.DoesNotContain("350000000000000", s, StringComparison.Ordinal);
        Assert.Contains(@"C:\Users\[USER]\AppData", s, StringComparison.Ordinal);
        Assert.Contains(@"USB\VID_04E8&PID_6860\[SERIAL]", s, StringComparison.Ordinal);
        Assert.Contains(@"USB\VID_04E8&PID_6860&MI_01\6&1A2B3C&0&0001", s, StringComparison.Ordinal);   // Windows' own ID: kept
        Assert.Contains("v11.25.0", s, StringComparison.Ordinal);
        Assert.Contains(@"ALYMAN C:\ALYMAN\logs", s, StringComparison.Ordinal);
        Assert.Contains("26100.4349", s, StringComparison.Ordinal);
        Assert.Contains("638712345678901234", s, StringComparison.Ordinal);    // 18 digits: no IMEI
        Assert.Equal("ALYMAN on ALYMAN", ReportScrub.Clean("ALYMAN on ALYMAN", "ALYMAN"));   // a PC named like the tool keeps the text readable
    }

    [Fact]
    public void An_unsigned_alyman_with_smart_app_control_on_is_a_warning()
    {
        var f = new WindowsFacts(26100, 1, null, false, 2, true, true, false);
        Assert.Equal(Readiness.Warn, FlashReadiness.Evaluate(f, appSigned: false).Single(r => r.Key == "appsign").Level);
        Assert.Equal(Readiness.Info, FlashReadiness.Evaluate(f with { SmartAppControl = 0 }, appSigned: false).Single(r => r.Key == "appsign").Level);
        Assert.DoesNotContain(FlashReadiness.Evaluate(f, appSigned: true), r => r.Key == "appsign");
        Assert.DoesNotContain(FlashReadiness.Evaluate(f), r => r.Key == "appsign");
    }
}

using Alyman.Core.Pc;
using Xunit;

namespace Alyman.Core.Tests;

public class AutoPilotTests
{
    private static readonly DateTime T = new(2026, 12, 25, 10, 0, 0, DateTimeKind.Utc);
    private const string Spd = @"USB\VID_1782&PID_4D00\5&1";
    private static PilotDevice D(int code, string id = Spd) => new(id, code, "SPD");
    private static DateTime At(int seconds) => T.AddSeconds(seconds);

    private static AutoPilot Started(params PilotDevice[] there)
    {
        var p = new AutoPilot();
        p.See(T, there, quiet: false);
        return p;
    }

    [Fact]
    public void A_phone_that_arrives_without_a_driver_is_repaired_once_windows_had_its_chance()
    {
        var p = Started();
        p.See(At(1), [D(28)], false);
        Assert.Null(p.Next(At(5), busy: false, quiet: false));                      // Windows may be installing one right now
        Assert.Equal(At(11), p.Wake());
        Assert.Equal(new PilotJob("pc.autoheal", Spd, "إصلاح تلقائي: SPD"), p.Next(At(11), false, false));
        Assert.Null(p.Next(At(12), false, false));
        Assert.Null(p.Wake());                                                       // and then nothing wakes it any more
    }

    [Fact]
    public void Nothing_is_done_when_windows_fixed_it_when_it_left_or_when_it_was_there_from_the_start()
    {
        var p = Started();
        p.See(At(1), [D(28)], false);
        p.See(At(6), [D(0)], false);
        Assert.Null(p.Next(At(20), false, false));

        p = Started();
        p.See(At(1), [D(28)], false);
        p.See(At(4), [], false);
        Assert.Null(p.Next(At(20), false, false));

        p = Started(D(28));                                                          // it stood there when ALYMAN started
        p.See(At(1), [D(28)], false);
        Assert.Null(p.Next(At(60), false, false));
        p.See(At(61), [D(28), D(43, @"USB\VID_04E8&PID_6860\6&1")], false);           // 43 is the cable or the phone, no driver helps
        Assert.Null(p.Next(At(120), false, false));
    }

    private static PilotDevice Ph(int code, string id = Spd) => new(id, code, "SPD", Phone: true);

    [Fact]
    public void A_phone_without_a_driver_that_was_plugged_before_the_program_started_is_repaired_too()
    {
        var p = Started(Ph(28), Ph(10, @"USB\VID_0E8D&PID_2000\5&2"), D(28, @"PCI\VEN_8086&DEV_A0E8\3&1"));
        Assert.Equal(Spd, p.Next(At(10), false, false)!.Arg);
        Assert.Null(p.Next(At(60), false, false));          // a failing driver may be another tool's; the PC's own parts are the technician's call

        p = new AutoPilot();
        p.See(T, [Ph(28)], quiet: true);
        Assert.Null(p.Next(At(20), false, false));
    }

    [Fact]
    public void A_mark_that_comes_a_moment_after_the_phone_is_still_its_arrival()
    {
        var p = Started();
        p.See(At(1), [D(0)], false);
        p.See(At(3), [D(28)], false);
        Assert.NotNull(p.Next(At(13), false, false));

        p = Started();
        p.See(At(1), [D(0)], false);
        p.See(At(300), [D(28)], false);                      // it worked for minutes: somebody is changing its driver by hand
        Assert.Null(p.Next(At(400), false, false));
    }

    [Fact]
    public void A_flash_mode_that_left_too_soon_gets_its_driver_for_the_next_time_once()
    {
        var p = Started();
        p.See(At(1), [Ph(28)], false);
        p.See(At(4), [], false);
        var job = p.Next(At(11), false, false)!;
        Assert.Equal(new PilotJob("modes.stage", @"USB\VID_1782&PID_4D00", "تجهيز تعريف SPD للتوصيلة الجاية"), job);
        p.PutBack(job, At(11));                              // another job won the race
        Assert.Equal(job.Arg, p.Next(At(16), false, false)!.Arg);
        p.See(At(700), [Ph(28)], false);
        p.See(At(702), [], false);
        Assert.Null(p.Next(At(720), false, false));          // already tried in this run

        p.See(At(721), [Ph(28, @"USB\VID_2207&PID_350B&MI_01\7&1")], false);
        p.See(At(722), [], false);
        Assert.Equal(@"USB\VID_2207&PID_350B&MI_01", p.Next(At(740), false, false)!.Arg);
        p.See(At(741), [Ph(10, @"USB\VID_18D1&PID_4EE7\1")], false);
        p.See(At(742), [], false);
        Assert.Null(p.Next(At(760), false, false));          // it has a driver
    }

    [Fact]
    public void The_same_phone_is_not_repaired_again_and_again()
    {
        var p = Started();
        p.See(At(1), [D(28)], false);
        Assert.NotNull(p.Next(At(11), false, false));
        p.See(At(30), [], false);
        p.See(At(40), [D(28)], false);                                               // back within ten minutes, still broken
        Assert.Null(p.Next(At(60), false, false));
        p.See(At(1200), [], false);
        p.See(At(1210), [D(28)], false);
        Assert.NotNull(p.Next(At(1220), false, false));
    }

    [Fact]
    public void One_job_at_a_time_and_none_while_a_flashing_tool_runs()
    {
        var p = Started();
        p.See(At(1), [D(28)], false);
        Assert.Null(p.Next(At(20), busy: true, quiet: false));
        Assert.NotNull(p.Next(At(21), false, false));

        p = Started();
        p.See(At(1), [D(28)], false);
        Assert.Null(p.Next(At(20), false, quiet: true));                             // a tool was opened meanwhile: it is the tool's phone now
        Assert.Null(p.Next(At(30), false, false));
        p.See(At(40), [D(28), D(28, @"USB\VID_05C6&PID_9008\7&1")], quiet: true);
        Assert.Null(p.Next(At(60), false, false));
    }

    [Fact]
    public void A_swapped_driver_goes_back_first_and_replaces_the_general_repair()
    {
        var p = Started();
        p.See(At(1), [D(28)], false);
        p.Swapped(At(2), [new("KEY", Spd, "Unisoc", true, true)], false);
        Assert.Equal("guard.restore", p.Next(At(3), false, false)!.Task);
        Assert.Null(p.Next(At(30), false, false));
        p.Swapped(At(31), [new("KEY", Spd, "Unisoc", true, true)], false);           // seen again at every change of the list
        Assert.Null(p.Next(At(32), false, false));
        p.Swapped(At(40), [new("K2", @"USB\X\1", "EDL", true, MayRestore: false), new("K3", @"USB\X\2", "MTK", Replaced: false, true)], false);
        Assert.Null(p.Next(At(41), false, false));                                   // a flashing tool may have chosen it: only told
    }

    [Fact]
    public void Switched_off_it_does_nothing_and_a_refused_job_comes_back()
    {
        var p = Started();
        p.See(At(1), [D(28)], false);
        p.PrepareAt(At(5));
        p.SetEnabled(false);
        Assert.Null(p.Next(At(60), false, false));
        Assert.Null(p.Wake());
        p.SetEnabled(true);
        p.PrepareAt(At(70));
        Assert.Null(p.Next(At(69), false, false));
        var job = p.Next(At(70), false, false)!;
        Assert.Equal("modes.prepare", job.Task);
        p.PutBack(job, At(70));
        Assert.Equal("modes.prepare", p.Next(At(131), false, false)!.Task);

        p = Started();
        p.PrepareAt(At(0));
        p.See(At(1), [D(28)], false);
        Assert.Null(p.Next(At(2), false, false));                                    // the weekly job waits for the phone…
        Assert.Equal(At(11), p.Wake());                                              // …and does not keep asking meanwhile
        p.PutBack(p.Next(At(11), false, false)!, At(11));
        Assert.Equal("pc.autoheal", p.Next(At(16), false, false)!.Task);
        Assert.Equal("modes.prepare", p.Next(At(17), false, false)!.Task);
    }
}

public class StallMeterTests
{
    [Fact]
    public void Only_a_wake_up_that_came_much_too_late_is_a_stall()
    {
        var m = new StallMeter(250, 700);
        Assert.Null(m.Take(new(1000, 0, 0, 0)));
        Assert.Null(m.Take(new(1265, 100, 1060, 1)));
        Assert.Null(m.Take(new(2100, 200, 4000, 1)));                                // late, but nobody notices that
        var s = m.Take(new(4350, 7400, 13000, 91))!;
        Assert.Equal((2000L, 80, 1), (s.Ms, s.CpuPercent, s.OwnPercent));
        string line = StallMeter.Words(s, 312, "");
        Assert.Contains("2000 ms", line, StringComparison.Ordinal);
        Assert.Contains("اليمان ما كان عم يعمل شي", line, StringComparison.Ordinal);
        Assert.Contains("اليمان كان: قراءة", StallMeter.Words(s, 312, "قراءة"), StringComparison.Ordinal);
    }

    [Fact]
    public void The_stalls_in_a_log_are_counted_with_the_longest_and_our_part()
    {
        string[] log =
        [
            "10:00:00 [INF] تشغيل", "10:01:00 [WRN] " + StallMeter.Words(new(450, 99, 0), 100, ""),
            "10:02:00 [WRN] " + StallMeter.Words(new(1900, 20, 3), 100, "قراءة أجهزة USB (0.2 ث)"), "10:03:00 [WRN] الكمبيوتر علّق كتير",
        ];
        Assert.Equal((2, 1900L, 1), StallMeter.Count(log));
        Assert.Equal((0, 0L, 0), StallMeter.Count([]));
    }

    [Fact]
    public void What_runs_now_is_named_until_it_ends()
    {
        using (Doing.Begin("فحص تجريبي")) Assert.Contains("فحص تجريبي", Doing.Current(), StringComparison.Ordinal);
        Assert.DoesNotContain("فحص تجريبي", Doing.Current(), StringComparison.Ordinal);
    }
}

using Alyman.Core.Pc;

namespace Alyman.Core.Tests;

/// <summary>«عرّف كل شي»: what it takes on, what it leaves alone, and how it tells.</summary>
public sealed class OneButtonTests
{
    private static PcPart P(string id, int code, string cls = "", string provider = "", string inf = "") =>
        new(id + @"\3&11583659&0&E0", "part", cls, string.Empty, [id], code, inf, provider, string.Empty, null, string.Empty);

    private static readonly PcPart Bare = P(@"PCI\VEN_8086&DEV_A0C9&SUBSYS_00001043", 28);
    private static readonly PcPart Broken = P(@"PCI\VEN_10EC&DEV_8168&SUBSYS_E0001458", 39, "Net", "Realtek", "oem4.inf");
    private static readonly PcPart PlainScreen = P(@"PCI\VEN_10DE&DEV_2204&SUBSYS_38811462", 0, "Display", "Microsoft", "display.inf");
    private static readonly PcPart PlainSound = P(@"HDAUDIO\FUNC_01&VEN_10EC&DEV_0897", 0, "MEDIA", "Microsoft", "hdaudio.inf");
    private static readonly PcPart Good = P(@"PCI\VEN_1002&DEV_73BF&SUBSYS_00001043", 0, "Display", "Advanced Micro Devices, Inc.", "oem7.inf");
    private static readonly PcPart SwitchedOff = P(@"PCI\VEN_8086&DEV_2723&SUBSYS_00848086", 22, "Net", "Intel", "oem9.inf");
    private static readonly PcPart Phone = P(@"USB\VID_0E8D&PID_2000", 28);

    private static PcDriverUpdate U(PcPart p, string cls, DriverSource source = DriverSource.Catalog, string now = "") =>
        new("u", "id-" + p.InstanceId + cls, "t", cls, "Maker", p.Ids[0], new DateTime(2025, 1, 1), "2.0.0.0", 1000, p.Name, now, now.Length > 0 ? new DateTime(2019, 1, 1) : null, p.Inf, source, p.Code,
            PcParts.Need(p) == PartNeed.Generic, [p.InstanceId]);

    [Fact]
    public void Takes_on_what_has_no_working_driver_and_a_screen_on_windows_plain_one()
    {
        Assert.Equal([Bare, Broken, PlainScreen], OneButton.Lacking([Bare, Broken, PlainScreen, PlainSound, Good, SwitchedOff, Phone]));
    }

    [Fact]
    public void Installs_by_itself_only_what_a_lacking_part_needs_and_nothing_with_a_risk()
    {
        var lacking = OneButton.Lacking([Bare, Broken, PlainScreen, PlainSound, Good]);
        PcDriverUpdate[] found = [U(Bare, "System"), U(Broken, "Net"), U(PlainScreen, "Display", now: "10.0.1.1"), U(PlainSound, "MEDIA", now: "10.0.1.1"), U(Good, "Display", now: "1.0"),
            U(Bare, "Firmware"), U(Broken, "Net") with { Failed = true, UpdateId = "again" }, U(Bare, "System") with { Parts = null, UpdateId = "whose" }];
        Assert.Equal(found[..3].Select(u => u.UpdateId), OneButton.Pick(found, lacking).Select(u => u.UpdateId));
    }

    [Fact]
    public void Knows_a_phone_from_a_part_and_leaves_what_no_driver_can_mend()
    {
        Assert.True(OneButton.IsPhone(@"USB\VID_0E8D&PID_2000\5&1&0&1", []));
        Assert.True(OneButton.IsPhone(@"USB\VID_04E8&PID_1234\R58M", []));                  // a Samsung in a mode nobody listed
        Assert.False(OneButton.IsPhone(@"USB\VID_046D&PID_C52B\1", [@"USB\VID_046D&PID_C52B"]));
        Assert.False(OneButton.IsPhone(Bare.InstanceId, Bare.Ids));
        Assert.All(new[] { 28, 10, 31, 39, 43, 52 }, c => Assert.True(OneButton.MayHeal(c)));
        Assert.All(new[] { 0, 14, 22, 29, 45, 47 }, c => Assert.False(OneButton.MayHeal(c)));
    }

    [Fact]
    public void Says_the_result_in_one_line()
    {
        static AllResult R(int fixedNow, params string[] left) => new(DateTime.Now, fixedNow, 52, 3, 57, left, false, true);
        Assert.Equal("كل قطع الكمبيوتر والجوالات الموصولة معرّفة · أوضاع الجوالات الجاهزة 52 من 57", OneButton.Say(R(0)));
        Assert.Equal("جهازين أخدوا تعريفهم · وما ضل شي بلا تعريف · أوضاع الجوالات الجاهزة 52 من 57", OneButton.Say(R(2)));
        Assert.StartsWith("3 أجهزة أخدت تعريفها · ضل بلا تعريف: a، b، c، d و1 غيرهم", OneButton.Say(R(3, "a", "b", "c", "d", "e")), StringComparison.Ordinal);
    }

    private sealed class Watch : IStepLog
    {
        public List<string> Lines { get; } = [];
        public List<IReadOnlyList<JobStep>> Told { get; } = [];
        public void Write(LogKind kind, string text) => Lines.Add(kind + ":" + text);
        public void Steps(IReadOnlyList<JobStep> steps) => Told.Add(steps);
    }

    [Fact]
    public void The_stages_are_told_each_time_and_none_stays_running_after_a_stop()
    {
        var w = new Watch();
        var s = new JobSteps(w, OneButton.Steps);
        Assert.All(Assert.Single(w.Told), x => Assert.Equal(StepState.Waiting, x.State));
        s.Begin(OneButton.Look);
        s.End(OneButton.Look, StepState.Done, "2");
        s.Begin(OneButton.Phones, "1 / 3");
        s.Begin("nothing like it");
        s.Stop("stopped");
        Assert.Equal([StepState.Done, StepState.Warn, StepState.Skipped, StepState.Skipped, StepState.Skipped], w.Told[^1].Select(x => x.State));
        Assert.Equal(["2", "stopped", "", "", ""], w.Told[^1].Select(x => x.Detail));
        Assert.Equal(5, w.Told.Count);
        s.Stop("again");                                     // over already: nothing more to tell
        Assert.Equal(5, w.Told.Count);
        _ = new JobSteps(new HeldLog(w), OneButton.Steps);   // a log that knows no stages: fine
        Assert.Equal(5, w.Told.Count);
    }

    [Fact]
    public void What_runs_beside_waits_for_its_turn_in_the_log()
    {
        var w = new Watch();
        var held = new HeldLog(w);
        held.Write(LogKind.Info, "beside 1");
        w.Write(LogKind.Info, "main");
        held.Release();
        held.Write(LogKind.Ok, "beside 2");
        held.Release();
        Assert.Equal(["Info:main", "Info:beside 1", "Ok:beside 2"], w.Lines);
    }
}

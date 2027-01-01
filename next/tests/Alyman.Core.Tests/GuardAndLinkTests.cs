using Alyman.Core.Devices;
using Alyman.Core.Drivers;

namespace Alyman.Core.Tests;

public sealed class DriverGuardTests
{
    private static readonly DriverBinding Qualcomm = new("oem12.inf", "Qualcomm HS-USB QDLoader 9008", "Qualcomm Incorporated", "2.1.4.0", 0);
    private static readonly DateTime At = new(2026, 12, 16, 10, 0, 0);

    private static GuardFile Kept() => DriverGuard.Learn(GuardFile.Empty, @"USB\VID_05C6&PID_9008", "Qualcomm EDL 9008", Qualcomm, At);

    [Theory]
    [InlineData(@"USB\VID_05C6&PID_9008\6&2a1b&0&3", @"USB\VID_05C6&PID_9008")]
    [InlineData(@"usb\vid_04e8&pid_6860&mi_01\7&1", @"USB\VID_04E8&PID_6860&MI_01")]
    [InlineData(@"PCI\VEN_1002&DEV_AAF0\4&28", null)]
    [InlineData(@"USB\ROOT_HUB30\4&1", null)]
    [InlineData(null, null)]
    public void A_phone_is_kept_by_its_usb_id_without_the_port_part(string? instanceId, string? key) =>
        Assert.Equal(key, DriverGuard.Key(instanceId));

    [Fact]
    public void Only_a_working_vendor_driver_is_learned()
    {
        Assert.True(DriverGuard.ShouldLearn(Qualcomm));
        Assert.False(DriverGuard.ShouldLearn(Qualcomm with { Code = 28 }));                          // not working
        Assert.False(DriverGuard.ShouldLearn(Qualcomm with { Inf = "usb.inf" }));                    // Windows' own package
        Assert.False(DriverGuard.ShouldLearn(Qualcomm with { Provider = "Microsoft" }));             // Windows' own driver
        Assert.False(DriverGuard.ShouldLearn(new DriverBinding("wpdmtp.inf", "MTP USB Device", "Microsoft", "10.0", 0)));
    }

    [Fact]
    public void Windows_swapping_in_its_own_driver_is_caught()
    {
        var kept = DriverGuard.Find(Kept(), @"USB\VID_05C6&PID_9008")!;
        Assert.Equal(GuardState.Protected, DriverGuard.Judge(kept, Qualcomm));
        Assert.Equal(GuardState.Replaced, DriverGuard.Judge(kept, new DriverBinding("winusb.inf", "QUSB_BULK", "Microsoft", "10.0", 0)));
        Assert.Equal(GuardState.Replaced, DriverGuard.Judge(kept, new DriverBinding("", "", "", "", 28)));          // no driver at all
        Assert.Equal(GuardState.Replaced, DriverGuard.Judge(kept, Qualcomm with { Inf = "oem40.inf", Code = 10 }));   // a package that fails
    }

    [Fact]
    public void A_flashing_tools_own_driver_is_told_not_undone()
    {
        var kept = DriverGuard.Find(Kept(), @"USB\VID_05C6&PID_9008")!;
        Assert.Equal(GuardState.Other, DriverGuard.Judge(kept, new DriverBinding("oem55.inf", "Qualcomm 9008 (UnlockTool)", "UnlockTool", "1.0", 0)));
        // the same maker's newer package is simply kept
        Assert.Equal(GuardState.Updated, DriverGuard.Judge(kept, Qualcomm with { Inf = "oem61.inf", Version = "2.1.5.0" }));
    }

    [Fact]
    public void Mtp_drivers_and_peripherals_are_never_learned()
    {
        Assert.False(DriverGuard.ShouldLearn(Qualcomm with { ClassGuid = DriverGuard.WpdClass }));
        Assert.False(DriverGuard.ShouldLearn(Qualcomm with { ClassGuid = "{4D36E96B-E325-11CE-BFC1-08002BE10318}" }));   // a keyboard
        Assert.True(DriverGuard.ShouldLearn(Qualcomm with { ClassGuid = "{4d36e978-e325-11ce-bfc1-08002be10318}" }));    // a COM port
    }

    [Fact]
    public void Keys_are_read_in_any_case_and_entries_without_a_key_are_dropped()
    {
        string json = DriverGuard.Serialize(new GuardFile(1,
        [
            new GuardEntry(@"usb\vid_05c6&pid_9008", "x", "oem1.inf", "d", "p", "1", At),
            new GuardEntry(null!, "x", "oem2.inf", "d", "p", "1", At),
        ]));
        var e = Assert.Single(DriverGuard.Parse(json).Entries);
        Assert.Equal(@"USB\VID_05C6&PID_9008", e.Key);
    }

    [Fact]
    public void Learning_replaces_the_old_entry_and_saving_the_same_driver_changes_nothing()
    {
        var f = Kept();
        Assert.Same(f, DriverGuard.Learn(f, @"USB\VID_05C6&PID_9008", "x", Qualcomm, At.AddDays(1)));
        var g = DriverGuard.Learn(f, @"USB\VID_05C6&PID_9008", "", Qualcomm with { Inf = "oem61.inf", Version = "2.1.5.0" }, At.AddDays(1));
        var e = Assert.Single(g.Entries);
        Assert.Equal("oem61.inf", e.Inf);
        Assert.Equal("Qualcomm EDL 9008", e.Label);                         // an empty label keeps the old one
        Assert.Empty(DriverGuard.Forget(g, @"usb\vid_05c6&pid_9008").Entries);
    }

    [Fact]
    public void The_file_survives_a_round_trip_and_junk_is_dropped()
    {
        var f = DriverGuard.Parse(DriverGuard.Serialize(Kept()));
        Assert.Equal(Kept().Entries, f.Entries);
        Assert.Empty(DriverGuard.Parse("{not json").Entries);
        Assert.Empty(DriverGuard.Parse(null).Entries);
        string bad = DriverGuard.Serialize(new GuardFile(1,
        [
            new GuardEntry(@"PCI\VEN_1002", "x", "oem1.inf", "d", "p", "1", At),                 // not a phone
            new GuardEntry(@"USB\VID_05C6&PID_9008", "x", "usb.inf", "d", "p", "1", At),         // Windows' own package
        ]));
        Assert.Empty(DriverGuard.Parse(bad).Entries);                    // not a phone key, and not a vendor package
    }

    [Fact]
    public void The_list_is_capped()
    {
        var f = GuardFile.Empty;
        for (int i = 0; i < DriverGuard.MaxEntries + 20; i++)
            f = DriverGuard.Learn(f, @"USB\VID_1234&PID_" + i.ToString("X4", System.Globalization.CultureInfo.InvariantCulture), "x", Qualcomm, At);
        Assert.Equal(DriverGuard.MaxEntries, f.Entries.Count);
    }
}

public sealed class UsbLinkTests
{
    private static UsbLinkFacts F(UsbSpeed s, bool? hub = false, bool? port3 = null, bool? dev3 = null) => new(s, hub, port3, dev3);

    [Fact]
    public void A_good_link_just_shows_its_speed()
    {
        var v = UsbLinkAdvice.Judge(F(UsbSpeed.High), expectsHighSpeed: true, drops: 0);
        Assert.Equal(("ok", "USB 2.0", ""), (v.Level, v.Chip, v.Advice));
        Assert.Equal("USB 3.1+", UsbLinkAdvice.Judge(F(UsbSpeed.SuperPlus), true, 0).Chip);
    }

    [Fact]
    public void A_slow_link_in_normal_mode_blames_the_cable()
    {
        var v = UsbLinkAdvice.Judge(F(UsbSpeed.Full), expectsHighSpeed: true, drops: 0);
        Assert.Equal("warn", v.Level);
        Assert.Contains("الكابل", v.Advice, StringComparison.Ordinal);
        // flash modes, feature phones and VCOM ports can be full speed by design: not blamed
        Assert.Equal("ok", UsbLinkAdvice.Judge(F(UsbSpeed.Full), expectsHighSpeed: false, drops: 0).Level);
    }

    [Fact]
    public void Drops_win_over_everything_else()
    {
        Assert.Equal("warn", UsbLinkAdvice.Judge(F(UsbSpeed.High), false, UsbLinkAdvice.WarnDrops).Level);
        var bad = UsbLinkAdvice.Judge(F(UsbSpeed.High, hub: true), true, UsbLinkAdvice.BadDrops);
        Assert.Equal("bad", bad.Level);
        Assert.Contains("Hub", bad.Advice, StringComparison.Ordinal);
        Assert.Equal("ok", UsbLinkAdvice.Judge(F(UsbSpeed.High), false, UsbLinkAdvice.WarnDrops - 1).Level);
    }

    [Fact]
    public void Only_phones_that_are_fast_by_design_are_expected_fast()
    {
        Assert.True(UsbLinkAdvice.ExpectsHighSpeed(PhoneModes.Identify(@"USB\VID_04E8&PID_6860\1")));     // Samsung MTP/ADB
        Assert.False(UsbLinkAdvice.ExpectsHighSpeed(PhoneModes.Identify(@"USB\VID_04E8&PID_685D\1")));    // Odin download mode
        Assert.False(UsbLinkAdvice.ExpectsHighSpeed(PhoneModes.Identify(@"USB\VID_1782&PID_4D01\1")));    // Unisoc feature phone
        Assert.False(UsbLinkAdvice.ExpectsHighSpeed(PhoneModes.Identify(@"USB\VID_0E8D&PID_20FF\1")));    // MediaTek VCOM
        Assert.False(UsbLinkAdvice.ExpectsHighSpeed(PhoneModes.Identify(@"USB\VID_17EF&PID_6099\1")));    // Lenovo: maybe a keyboard
        Assert.False(UsbLinkAdvice.ExpectsHighSpeed(null));
        Assert.True(UsbLinkAdvice.IsPeripheralClass("{745A17A0-74D3-11D0-B6FE-00A0C9133F8B}"));
        Assert.False(UsbLinkAdvice.IsPeripheralClass("{36fc9e60-c465-11cf-8056-444553540000}"));             // a phone's own USB node
    }

    [Theory]
    // the first answer says "high" for a phone that runs at USB 3: only the second one tells
    [InlineData(2, 4u, 0x3u, null, UsbSpeed.Super, true, true)]
    [InlineData(2, 4u, 0xFu, null, UsbSpeed.SuperPlus, true, true)]
    [InlineData(3, 4u, 0x3u, null, UsbSpeed.Super, true, true)]
    // a USB 2 cable: the phone sits on the USB 2 half of the socket
    [InlineData(2, 3u, 0x2u, true, UsbSpeed.High, true, true)]
    [InlineData(2, 3u, 0x2u, false, UsbSpeed.High, false, true)]
    [InlineData(2, 3u, 0x2u, null, UsbSpeed.High, false, true)]
    // a USB 2 phone
    [InlineData(2, 3u, 0x0u, null, UsbSpeed.High, false, false)]
    [InlineData(1, 3u, 0x0u, null, UsbSpeed.Full, false, false)]
    [InlineData(0, 3u, 0x0u, null, UsbSpeed.Low, false, false)]
    public void A_hubs_answers_give_the_speed_and_who_can_do_usb3(int speed, uint protocols, uint flags, bool? otherHalf, UsbSpeed expected, bool port3, bool device3) =>
        Assert.Equal(new UsbLinkFacts(expected, false, port3, device3), UsbLinkFacts.From((byte)speed, (protocols, flags), otherHalf, false));

    [Fact]
    public void A_hub_that_answers_only_half_leaves_the_rest_unknown()
    {
        Assert.Equal(new UsbLinkFacts(UsbSpeed.High, true, null, null), UsbLinkFacts.From(2, null, null, true));       // Windows 7
        Assert.Equal(new UsbLinkFacts(UsbSpeed.Unknown, null, null, null), UsbLinkFacts.From(null, null, null, null));
        Assert.Equal(new UsbLinkFacts(UsbSpeed.Unknown, null, null, null), UsbLinkFacts.From(9, null, null, null));
        Assert.Equal(new UsbLinkFacts(UsbSpeed.Super, false, true, true), UsbLinkFacts.From(null, (4, 1), null, false));
    }

    [Fact]
    public void A_phone_at_usb3_speed_is_not_told_to_change_its_cable()
    {
        var v = UsbLinkAdvice.Judge(UsbLinkFacts.From(2, (4, 0x3), null, false), expectsHighSpeed: true, drops: 0);
        Assert.Equal(("ok", "USB 3", ""), (v.Level, v.Chip, v.Advice));
        // the same phone and socket with a USB 2 cable: now the hint is right
        v = UsbLinkAdvice.Judge(UsbLinkFacts.From(2, (3, 0x2), true, false), expectsHighSpeed: true, drops: 0);
        Assert.Equal(("info", "USB 2.0"), (v.Level, v.Chip));
        Assert.Contains("الكابل", v.Advice, StringComparison.Ordinal);
    }

    [Fact]
    public void A_usb2_cable_between_usb3_phone_and_port_is_pointed_out()
    {
        Assert.Equal("info", UsbLinkAdvice.Judge(F(UsbSpeed.High, false, port3: true, dev3: true), false, 0).Level);
        Assert.Equal("ok", UsbLinkAdvice.Judge(F(UsbSpeed.High, false, port3: false, dev3: true), false, 0).Level);   // the port is USB 2 anyway
    }

    [Fact]
    public void Unknown_speed_says_nothing_and_a_hub_is_mentioned()
    {
        var v = UsbLinkAdvice.Judge(null, false, 0);
        Assert.Equal(("plain", "", ""), (v.Level, v.Chip, v.Advice));
        Assert.Equal("USB 2.0 · عبر Hub", UsbLinkAdvice.Judge(F(UsbSpeed.High, hub: true), false, 0).Chip);
    }

    [Theory]
    [InlineData(@"USB\VID_0000&PID_0002\5&1a&0&4", true)]
    [InlineData(@"USB\VID_0000&PID_0001\5&1", true)]
    [InlineData(@"USB\VID_05C6&PID_9008\6&2", false)]
    [InlineData(null, false)]
    public void A_device_windows_could_not_read_is_a_link_failure(string? id, bool failed) =>
        Assert.Equal(failed, UsbLinkAdvice.IsFailedLink(id));

    [Fact]
    public void The_phone_key_drops_the_interface() =>
        Assert.Equal(@"USB\VID_04E8&PID_6860", UsbLinkAdvice.PhoneKey(@"USB\VID_04E8&PID_6860&MI_01\7&1"));
}

public sealed class LinkWatchTests
{
    private const string Phone = @"USB\VID_04E8&PID_6860";
    private const string Whole = @"USB\VID_04E8&PID_6860\R58M12ABCDE";
    private const string Modem = @"USB\VID_04E8&PID_6860&MI_01\7&1";
    private const string Mtp = @"USB\VID_04E8&PID_6860&MI_00\7&1";
    private static readonly DateTime T0 = new(2026, 12, 16, 10, 0, 0);

    [Fact]
    public void A_phone_that_falls_off_and_comes_straight_back_is_a_drop()
    {
        var w = new LinkWatch();
        w.Observe(T0, [Whole, Modem]);
        w.Observe(T0.AddSeconds(1), []);
        w.Observe(T0.AddSeconds(3), [Whole, Modem]);
        Assert.Equal(1, w.Drops(Phone, T0.AddSeconds(3)));
    }

    [Fact]
    public void Unplugging_by_hand_or_a_reboot_is_not_a_drop()
    {
        var w = new LinkWatch();
        w.Observe(T0, [Whole, Modem]);
        w.Observe(T0.AddSeconds(1), []);
        w.Observe(T0.AddSeconds(40), [Whole, Modem]);              // back after a reboot or a new cable
        Assert.Equal(0, w.Drops(Phone, T0.AddSeconds(40)));
    }

    [Fact]
    public void A_mode_change_is_not_a_drop()
    {
        var w = new LinkWatch();
        w.Observe(T0, [Whole, Modem]);
        w.Observe(T0.AddSeconds(2), [@"USB\VID_04E8&PID_685D\X"]);   // Download mode: another ID
        Assert.Equal(0, w.Drops(Phone, T0.AddSeconds(2)));
    }

    [Fact]
    public void Old_drops_expire()
    {
        var w = new LinkWatch();
        var t = T0;
        for (int i = 0; i < 3; i++)
        {
            w.Observe(t, [Whole, Modem]);
            w.Observe(t.AddSeconds(1), []);
            t = t.AddSeconds(2);
        }
        w.Observe(t, [Whole, Modem]);
        Assert.Equal(3, w.Drops(Phone, t));                 // back three times within seconds
        Assert.Equal(0, w.Drops(Phone, t + LinkWatch.Window + TimeSpan.FromSeconds(1)));
    }

    [Fact]
    public void Switching_the_phones_usb_mode_is_not_a_drop()
    {
        var w = new LinkWatch();
        w.Observe(T0, [Whole, Modem]);                         // charging only
        w.Observe(T0.AddSeconds(1), []);
        w.Observe(T0.AddSeconds(2), [Whole, Mtp, Modem]);      // file transfer: the same ID, one more interface
        w.Observe(T0.AddSeconds(3), []);
        w.Observe(T0.AddSeconds(4), [Whole, Modem]);           // back to charging
        Assert.Equal(0, w.Drops(Phone, T0.AddSeconds(4)));
    }
}

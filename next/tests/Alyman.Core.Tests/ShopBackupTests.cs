using Alyman.Core.Drivers;
using Alyman.Core.Pc;
using Alyman.Core.Reports;

namespace Alyman.Core.Tests;

public sealed class ShopBackupTests
{
    private static readonly DateTime Now = new(2026, 12, 29, 12, 0, 0, DateTimeKind.Utc);
    private static readonly string Sha = new('A', 64);
    private static BackupChoice Chosen(double? daysAgo = null, string problem = "", bool on = true, double chosenDaysAgo = 30, double? tried = null, double? told = null) =>
        new("id1", "TOSHIBA (E:)", "PC|X", Now.AddDays(-chosenDaysAgo), on, daysAgo is { } d ? Now.AddDays(-d) : null, 120, 5L << 20, problem,
            tried is { } t ? Now.AddDays(-t) : null, told is { } w ? Now.AddDays(-w) : null);

    // ---------- when ----------

    [Fact]
    public void Nothing_is_due_before_a_disk_was_chosen_or_when_it_is_switched_off()
    {
        Assert.False(ShopBackup.IsDue(null, Now));
        Assert.False(ShopBackup.IsDue(Chosen(on: false), Now));
    }

    [Theory]
    [InlineData(null, true)]       // never yet
    [InlineData(0.5, false)]
    [InlineData(6.9, false)]
    [InlineData(7.0, true)]
    [InlineData(40.0, true)]
    [InlineData(-3.0, true)]       // the clock was wrong when it was written, or is wrong now
    public void It_is_due_once_a_week(double? daysAgo, bool due) => Assert.Equal(due, ShopBackup.IsDue(Chosen(daysAgo), Now));

    [Fact]
    public void What_went_wrong_is_tried_again_after_a_day_even_within_the_week()
    {
        Assert.False(ShopBackup.IsDue(Chosen(1, "القرص مليان", tried: 0.5), Now));
        Assert.True(ShopBackup.IsDue(Chosen(1, "القرص مليان", tried: 1), Now));
        Assert.True(ShopBackup.IsDue(Chosen(1, "القرص مليان"), Now));
        Assert.True(ShopBackup.IsDue(Chosen(1, "القرص مليان", tried: -2), Now));
    }

    [Fact]
    public void A_missing_disk_is_told_after_two_weeks_and_not_more_than_every_three_days()
    {
        Assert.Null(ShopBackup.Reminder(null, Now, false));
        Assert.Null(ShopBackup.Reminder(Chosen(13), Now, false));
        Assert.Contains("TOSHIBA (E:)", ShopBackup.Reminder(Chosen(15), Now, false), StringComparison.Ordinal);
        Assert.Null(ShopBackup.Reminder(Chosen(15, told: 1), Now, false));
        Assert.NotNull(ShopBackup.Reminder(Chosen(15, told: 3), Now, false));
        Assert.NotNull(ShopBackup.Reminder(Chosen(15, told: -5), Now, false));        // a date still to come never silences it for good
        Assert.Null(ShopBackup.Reminder(Chosen(15, on: false), Now, false));
        Assert.Contains("القرص مليان", ShopBackup.Reminder(Chosen(1, "القرص مليان"), Now, true), StringComparison.Ordinal);
    }

    [Fact]
    public void The_state_says_what_is_and_what_to_do()
    {
        Assert.Equal(BackupLevel.None, ShopBackup.Judge(null, Now, false).Level);
        Assert.Equal(BackupLevel.Off, ShopBackup.Judge(Chosen(3, on: false), Now, true).Level);
        var good = ShopBackup.Judge(Chosen(3), Now, false);
        Assert.Equal((BackupLevel.Good, true, true), (good.Level, good.Words.Contains("من 3 أيام", StringComparison.Ordinal), good.Words.Contains("120 ملف (5 MB)", StringComparison.Ordinal)));
        Assert.Equal(BackupLevel.Good, ShopBackup.Judge(Chosen(9), Now, false).Level);         // the disk may be away for some days
        var late = ShopBackup.Judge(Chosen(20), Now, false);
        Assert.Equal((BackupLevel.Warn, true), (late.Level, late.Words.Contains("وصّل القرص", StringComparison.Ordinal)));
        Assert.DoesNotContain("وصّل القرص", ShopBackup.Judge(Chosen(20), Now, true).Words, StringComparison.Ordinal);
        Assert.Equal(BackupLevel.Warn, ShopBackup.Judge(Chosen(chosenDaysAgo: 0), Now, true).Level);
        Assert.Equal(BackupLevel.Bad, ShopBackup.Judge(Chosen(2, "القرص مليان"), Now, true).Level);
    }

    // ---------- what ----------

    private static Dictionary<string, long> Lying(params (string, long)[] files) => files.ToDictionary(f => f.Item1, f => f.Item2);

    [Fact]
    public void Only_what_is_new_or_changed_is_written_and_what_left_the_station_goes()
    {
        StationFile[] now = [new("same.txt", 3, 100), new("size.txt", 5, 100), new("date.txt", 3, 101), new("new.txt", 3, 100), new("lost.txt", 3, 100), new("cut.txt", 3, 100)];
        BackupFile[] had = [new(Sha, 3, 100, "SAME.txt"), new(Sha, 3, 100, "size.txt"), new(Sha, 3, 100, "date.txt"), new(Sha, 3, 100, "lost.txt"), new(Sha, 3, 100, "cut.txt"), new(Sha, 3, 100, "gone.txt")];
        var plan = ShopBackup.Compare(now, had, Lying(("same.txt", 3), ("size.txt", 3), ("date.txt", 3), ("cut.txt", 2), ("gone.txt", 3), ("stray.txt", 9)));
        Assert.Equal(["size.txt", "date.txt", "new.txt", "lost.txt", "cut.txt"], plan.Write.Select(f => f.Path));
        Assert.Equal(["SAME.txt"], plan.Keep.Select(f => f.Path));
        Assert.Equal(["gone.txt", "stray.txt"], plan.Gone);
    }

    [Fact]
    public void A_folder_that_could_not_be_read_does_not_empty_its_copy()
    {
        BackupFile[] had = [new(Sha, 3, 100, @"Drivers\a.inf"), new(Sha, 3, 100, @"DriversX\b.inf")];
        var plan = ShopBackup.Compare([], had, Lying((@"Drivers\a.inf", 3), (@"DriversX\b.inf", 3)), ["Drivers"]);
        Assert.Equal([@"Drivers\a.inf"], plan.Keep.Select(f => f.Path));
        Assert.Equal([@"DriversX\b.inf"], plan.Gone);
    }

    [Theory]
    [InlineData(@"Jobs\visits.json", true)]
    [InlineData(@"Jobs\visits.json.tmp", false)]
    [InlineData(@"Drivers\x\y.sys.alyman-part", false)]
    [InlineData(@"Tools\alyman-update-private-key.pem", false)]
    [InlineData(@"..\x", false)]
    [InlineData(@"C:\x", false)]
    public void What_goes_along(string rel, bool takes) => Assert.Equal(takes, ShopBackup.Takes(rel));

    [Fact]
    public void Daily_copies_and_settings_have_no_earlier_versions()
    {
        Assert.True(ShopBackup.KeepsOld(@"Jobs\visits.json"));
        Assert.True(ShopBackup.KeepsOld(@"Drivers\Vault\vault.json"));
        Assert.False(ShopBackup.KeepsOld(@"Backups\Data\visits-20261220.json"));
        Assert.False(ShopBackup.KeepsOld("settings.json"));
        Assert.False(ShopBackup.KeepsOld(@"logs\Driver-Needed.json"));
    }

    // ---------- names ----------

    [Fact]
    public void Only_folders_with_our_own_names_are_dropped_and_the_newest_stay()
    {
        string[] names = [.. Enumerable.Range(1, 10).Select(d => ShopBackup.OldName(new DateTime(2026, 11, d, 9, 30, 5))), "صور مهمة", "2026-01-01", "2026-01-01_093005 - Copy"];
        Assert.Equal(["2026-11-01_093005", "2026-11-02_093005"], ShopBackup.OldToDrop(names, 8, DateTime.MaxValue));
        Assert.Equal(["2026-11-01_093005"], ShopBackup.OldToDrop(names, 8, new DateTime(2026, 11, 2)));       // young ones stay, however many
        Assert.Equal(10, ShopBackup.OldToDrop(names, 0, DateTime.MaxValue).Count);
        Assert.Empty(ShopBackup.OldToDrop(["x", "y"], 0, DateTime.MaxValue));
    }

    [Fact]
    public void A_new_copy_never_takes_the_folder_of_another_one()
    {
        Assert.Equal("ALYMAN-Backup_SHOP-1", ShopBackup.NewFolder("SHOP-1", _ => false));
        Assert.Equal("ALYMAN-Backup_SHOP-1_3", ShopBackup.NewFolder("SHOP-1", n => n is "ALYMAN-Backup_SHOP-1" or "ALYMAN-Backup_SHOP-1_2"));
        Assert.True(KitRules.IsPlainName(ShopBackup.NewFolder("محل/اليمان", _ => false)));
    }

    // ---------- the list ----------

    [Fact]
    public void The_list_comes_back_as_it_was_and_nothing_else_does()
    {
        BackupFile[] files = [new(Sha, 12, 638000000000000001, @"Jobs\visits.json"), new(new string('B', 64), 0, 5, @"تعاريف\ملف فاضي.inf")];
        string text = ShopBackup.WriteList(files);
        Assert.Equal(files, ShopBackup.ReadList(text));
        Assert.Empty(ShopBackup.ReadList(Sha + "\t12\t5\t..\\x\r\n" + Sha + "\t12\t5\tC:\\x\r\n" + Sha + "\t-1\t5\tx\r\n" + "zz\t1\t1\tx\r\n" + Sha + "\t1\tx"));
        Assert.Empty(ShopBackup.ReadList(null));
    }

    // ---------- the way back ----------

    [Theory]
    [InlineData("settings.json", false, ShopBackup.Way.Leave)]
    [InlineData(@"jobs\VISITS.json", false, ShopBackup.Way.Join)]
    [InlineData(@"Tools\shop-tools.json", false, ShopBackup.Way.Join)]
    [InlineData(@"Drivers\driver-guard.json", true, ShopBackup.Way.Join)]
    [InlineData(@"Drivers\driver-guard.json", false, ShopBackup.Way.Leave)]
    [InlineData(@"Drivers\Vault\vault.json", false, ShopBackup.Way.Join)]
    [InlineData(@"Drivers\Vault\MTK\a.inf", false, ShopBackup.Way.Put)]
    [InlineData(@"Backups\Data\visits-last.json", true, ShopBackup.Way.IfMissing)]
    [InlineData(@"logs\Driver-Needed.json", true, ShopBackup.Way.IfMissing)]
    public void Each_file_has_its_way_back(string rel, bool same, ShopBackup.Way way) => Assert.Equal(way, ShopBackup.WayBack(rel, same));

    [Fact]
    public void The_names_of_the_lists_are_those_the_station_uses()
    {
        Assert.EndsWith("\\" + JobBook.FileName, ShopBackup.VisitsPath, StringComparison.Ordinal);
        Assert.EndsWith("\\" + ShopTools.FileName, ShopBackup.ToolsPath, StringComparison.Ordinal);
        Assert.EndsWith("\\" + DriverGuard.FileName, ShopBackup.GuardPath, StringComparison.Ordinal);
        Assert.EndsWith("\\" + Vault.ManifestName, ShopBackup.VaultPath, StringComparison.Ordinal);
    }

    private static Visit V(string id, int day, bool open = false, string customer = "") =>
        new(id, new DateTime(2026, 12, day), new DateTime(2026, 12, day, 1, 0, 0), "SM-A546E", "Samsung", ["MTP"], [], ["VID_04E8&PID_6860"], open, customer);

    [Fact]
    public void Visits_come_back_without_losing_a_line_that_is_here()
    {
        var here = new VisitFile(1, [V("n", 28, open: true), V("b", 10, customer: "الجديد")]);
        var copy = new VisitFile(1, [V("c", 20, open: true), V("b", 10, customer: "القديم"), V("a", 5)]);
        var all = JobBook.Join(here, copy);
        Assert.Equal(["n", "c", "b", "a"], all.Visits.Select(v => v.Id));
        Assert.Equal("الجديد", all.Visits[2].Customer);
        Assert.Equal([true, false, false, false], all.Visits.Select(v => v.Open));
        Assert.Same(all, JobBook.Join(all, copy));
    }

    [Fact]
    public void Tools_and_guard_entries_that_are_missing_come_back()
    {
        var a = ShopTools.Add(ShopToolFile.Empty, "Chimera", @"C:\T\Chimera.exe", ["Samsung"], "one");
        var b = ShopTools.Add(ShopTools.Add(ShopToolFile.Empty, "Chimera 2", @"c:\t\chimera.EXE", ["All"], "x"), "Pandora", @"D:\P\Pandora.exe", ["MediaTek"], "one");
        var tools = ShopTools.Join(a, b);
        Assert.Equal(["Chimera", "Pandora"], tools.Tools.Select(t => t.Name));
        Assert.Equal(2, tools.Tools.Select(t => t.Id).Distinct().Count());

        GuardEntry G(string key, string version) => new(key, "x", "oem1.inf", "d", "p", version, Now);
        var guard = DriverGuard.Join(new GuardFile(1, [G("USB\\VID_1&PID_1", "here")]), new GuardFile(1, [G("usb\\vid_1&pid_1", "copy"), G("USB\\VID_2&PID_2", "copy")]));
        Assert.Equal(["here", "copy"], guard.Entries.Select(e => e.Version));
    }

    [Fact]
    public void A_vault_package_that_is_sound_here_stays_and_the_others_come_back()
    {
        VaultPackage P(string name, string sample) => new(name, name, Now, VaultSignature.Whql, [sample], []);
        var here = new VaultManifest(1, [P("Sound", "here"), P("Broken", "here"), P("Only here", "here")]);
        var copy = new VaultManifest(1, [P("Sound", "copy"), P("broken", "copy"), P("New", "copy"), P("..", "copy")]);
        var all = Vault.Join(here, copy, ["sound", "Only here"]).Packages.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).Select(p => p.Name + "=" + p.HardwareIds[0]);
        Assert.Equal(["broken=copy", "New=copy", "Only here=here", "Sound=here"], all);
    }

    [Fact]
    public void The_note_in_the_folder_says_how_to_come_back()
    {
        string text = ShopBackup.Readme("SHOP");
        Assert.Contains("ALYMAN.exe", text, StringComparison.Ordinal);
        Assert.Contains("«رجّع»", text, StringComparison.Ordinal);
    }
}

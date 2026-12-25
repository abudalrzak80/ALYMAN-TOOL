using Alyman.Core;
using Alyman.Core.Reports;

namespace Alyman.Core.Tests;

/// <summary>The customers' log must survive a power cut, a half-written file and a file another program holds.</summary>
public sealed class SafeFileTests : IDisposable
{
    private static readonly DateTime Now = new(2026, 12, 25, 10, 0, 0);
    private readonly string _root = Path.Combine(Path.GetTempPath(), "alyman-safe-" + Guid.NewGuid().ToString("N"));
    private string File_ => Path.Combine(_root, "Jobs", "visits.json");
    private string Copies => Path.Combine(_root, "Backups", "Data");

    public void Dispose() { if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true); }

    private static string Book(int visits) => JobBook.Serialize(new VisitFile(1, Enumerable.Range(0, visits)
        .Select(i => new Visit("v" + i, Now, Now, "RMX3941", "Realme", ["MTP"], [], ["VID_22D9&PID_2769"], Customer: "زبون " + i)).ToList()));

    private void Write(int visits, DateTime now) => SafeFile.Write(File_, Copies, Book(visits), JobBook.IsGood, now);
    private SafeText Read(DateTime now) => SafeFile.Read(File_, Copies, JobBook.IsGood, now);
    private static int Count(SafeText t) => JobBook.Parse(t.Text).Visits.Count;

    [Fact]
    public void A_file_that_was_never_written_is_missing_and_not_lost()
    {
        var r = Read(Now);
        Assert.Equal(SafeState.Missing, r.State);
        Assert.Null(r.Text);
        Assert.False(Directory.Exists(Copies));
    }

    public static TheoryData<string> Damages => new() { "zeros", "cut", "empty", "other" };

    [Theory, MemberData(nameof(Damages))]
    public void A_damaged_log_comes_back_from_its_last_copy_and_is_kept_aside(string damage)
    {
        Write(199, Now);
        Write(200, Now.AddMinutes(20));         // keeps the 199 as the day's copy, and itself as "last"
        Write(201, Now.AddMinutes(40));         // itself as "last"
        byte[] whole = File.ReadAllBytes(File_);
        byte[] bad = damage switch { "zeros" => new byte[whole.Length], "cut" => whole[..(whole.Length / 2)], "empty" => [], _ => "{\"x\":1}"u8.ToArray() };
        File.WriteAllBytes(File_, bad);

        var r = Read(Now.AddMinutes(41));

        Assert.Equal(SafeState.Restored, r.State);
        Assert.Equal(201, Count(r));                                    // not one visit is missing
        Assert.Equal(bad, File.ReadAllBytes(r.Aside!));                 // nothing thrown away
        Assert.Equal(201, Count(Read(Now.AddMinutes(42))));             // and it is the file again
        Assert.Equal(SafeState.Good, Read(Now.AddMinutes(42)).State);
    }

    [Fact]
    public void The_very_first_write_already_has_a_copy()
    {
        Write(1, Now);
        File.WriteAllBytes(File_, new byte[300]);
        var r = Read(Now.AddMinutes(1));
        Assert.Equal(SafeState.Restored, r.State);
        Assert.Equal(1, Count(r));
    }

    [Fact]
    public void A_damaged_last_copy_falls_back_to_the_day_before()
    {
        Write(50, Now.AddDays(-1));
        Write(60, Now.AddDays(-1).AddHours(1));
        Write(70, Now);
        File.WriteAllText(Path.Combine(Copies, "visits-last.json"), "\0\0\0");
        File.WriteAllText(Path.Combine(Copies, "visits-20261225.json"), "{");
        File.WriteAllText(File_, "\0");
        var r = Read(Now.AddHours(1));
        Assert.Equal(SafeState.Restored, r.State);
        Assert.Equal(50, Count(r));
    }

    [Fact]
    public void With_no_good_copy_the_damaged_file_is_still_kept()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(File_)!);
        File.WriteAllText(File_, "half of a l");
        var r = Read(Now);
        Assert.Equal(SafeState.Lost, r.State);
        Assert.Equal("half of a l", File.ReadAllText(r.Aside!));
        Assert.Equal(SafeState.Missing, Read(Now).State);
    }

    [Fact]
    public void Copies_do_not_pile_up()
    {
        for (int d = 0; d < 40; d++) { Write(d + 1, Now.AddDays(d)); Write(d + 2, Now.AddDays(d).AddMinutes(1)); }
        Assert.Equal(SafeFile.KeepDays + 1, Directory.EnumerateFiles(Copies).Count());      // the days, and "last"
        for (int i = 0; i < 12; i++) { File.WriteAllText(File_, "bad"); Read(Now.AddDays(50).AddMinutes(i)); }
        Assert.Equal(SafeFile.KeepAside, Directory.EnumerateFiles(Copies, "*damaged*").Count());
        Assert.False(File.Exists(File_ + ".tmp"));
    }

    [Fact]
    public void A_damaged_file_never_becomes_a_copy()
    {
        Write(5, Now);
        File.WriteAllText(File_, "\0\0");
        SafeFile.Write(File_, Copies, Book(6), JobBook.IsGood, Now.AddDays(1));     // written without a look first
        Assert.DoesNotContain(Directory.Exists(Copies) ? Directory.EnumerateFiles(Copies) : [], f => File.ReadAllText(f).Contains('\0', StringComparison.Ordinal));
    }

    [Fact]
    public void A_big_log_is_still_a_good_log()
    {
        // 5000 visits with long notes pass 16 MB as JSON: once such a file was read as empty
        var visit = new Visit("a", Now, Now, "SM-S948B", "Samsung", ["MTP"], Enumerable.Repeat("إصلاح تعريف ✔ إصلاح تعريف ✔ إصلاح تعريف", 29).ToList(), ["VID_04E8&PID_6860"]);
        string json = JobBook.Serialize(new VisitFile(1, Enumerable.Range(0, JobBook.MaxVisits).Select(i => visit with { Id = "v" + i }).ToList()));
        Assert.True(json.Length > 16 * 1024 * 1024);
        Assert.True(JobBook.IsGood(json));
        Assert.Equal(JobBook.MaxVisits, JobBook.Parse(json).Visits.Count);
    }
}

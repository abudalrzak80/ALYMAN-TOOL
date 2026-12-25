using Alyman.Core.Reports;
using Xunit;

namespace Alyman.Core.Tests;

public class JobBookTests
{
    private static readonly DateTime T = new(2026, 12, 19, 15, 0, 0, DateTimeKind.Local);
    private const string Mtp = @"USB\VID_04E8&PID_6860", Odin = @"USB\VID_04E8&PID_685D", Edl = @"USB\VID_05C6&PID_9008";

    [Fact]
    public void A_phone_switching_modes_on_the_bench_is_one_visit()
    {
        var f = JobBook.Observe(VisitFile.Empty, T, [new(Mtp, "Samsung", "MTP / ADB / Modem", "SM-A546E")]);
        f = JobBook.Observe(f, T.AddMinutes(10), []);                                      // rebooting to Download
        f = JobBook.Observe(f, T.AddMinutes(11), [new(Odin, "Samsung", "Download (Odin)", "")]);
        f = JobBook.Observe(f, T.AddMinutes(30), []);
        var v = Assert.Single(f.Visits);
        Assert.Equal(("SM-A546E", false), (v.Model, v.Open));
        Assert.Equal(["MTP / ADB / Modem", "Download (Odin)"], v.Modes);
        Assert.Equal((T, T.AddMinutes(30)), (v.Start, v.Last));
    }

    [Fact]
    public void A_phone_after_the_gap_or_with_another_model_is_a_new_visit()
    {
        var f = JobBook.Observe(VisitFile.Empty, T, [new(Mtp, "Samsung", "MTP", "SM-A546E")]);
        f = JobBook.Observe(f, T.AddMinutes(5), []);
        f = JobBook.Observe(f, T.AddMinutes(6), [new(Mtp, "Samsung", "MTP", "SM-S948B")]);   // the next customer, right away
        f = JobBook.Observe(f, T.AddMinutes(7), []);
        f = JobBook.Observe(f, T.AddMinutes(20), [new(Mtp, "Samsung", "MTP", "")]);          // long after: a new one
        Assert.Equal(3, f.Visits.Count);
        Assert.Equal("SM-S948B", f.Visits[1].Model);
        Assert.True(f.Visits[0].Open);
    }

    [Fact]
    public void A_chip_vendor_mode_takes_the_real_brand_and_notes_go_to_the_right_visit()
    {
        var f = JobBook.Observe(VisitFile.Empty, T, [new(Edl, "Qualcomm", "EDL 9008", "")]);
        f = JobBook.Observe(f, T.AddMinutes(1), []);
        f = JobBook.Observe(f, T.AddMinutes(2), [new(@"USB\VID_2717&PID_FF48", "Xiaomi", "MTP / ADB", "")]);
        Assert.Equal("Xiaomi", Assert.Single(f.Visits).Brand);
        f = JobBook.Note(f, Edl, "إصلاح تعريف ✔", T.AddMinutes(3));
        f = JobBook.Note(f, null, "فتح UnlockTool", T.AddMinutes(4));
        f = JobBook.Note(f, null, "فتح UnlockTool", T.AddMinutes(5));                       // the same twice is once
        Assert.Equal(["إصلاح تعريف ✔", "فتح UnlockTool"], f.Visits[0].Done);
        Assert.Same(VisitFile.Empty, JobBook.Note(VisitFile.Empty, null, "x", T));           // nothing on the bench: nothing written
    }

    [Fact]
    public void Another_brand_right_after_is_another_customer_even_without_a_model()
    {
        var f = JobBook.Observe(VisitFile.Empty, T, [new(Mtp, "Samsung", "MTP", "SM-A546E")]);
        f = JobBook.Observe(f, T.AddMinutes(1), []);
        f = JobBook.Observe(f, T.AddMinutes(2), [new(@"USB\VID_2717&PID_FF48", "Xiaomi", "MTP / ADB", "")]);
        Assert.Equal(["Xiaomi", "Samsung"], f.Visits.Select(v => v.Brand));
        // the same Xiaomi in Fastboot shows as "Android": still one visit
        f = JobBook.Observe(f, T.AddMinutes(3), []);
        f = JobBook.Observe(f, T.AddMinutes(4), [new(@"USB\VID_18D1&PID_D00D", "Android", "Fastboot", "")]);
        Assert.Equal(2, f.Visits.Count);
        Assert.Equal("Xiaomi", f.Visits[0].Brand);
    }

    [Fact]
    public void Work_on_a_cable_is_not_written_on_the_customers_phone()
    {
        var f = JobBook.Observe(VisitFile.Empty, T, [new(Mtp, "Samsung", "MTP", "SM-A546E")]);
        Assert.Same(f, JobBook.Note(f, @"USB\VID_1A86&PID_7523", "إصلاح تعريف ✔", T.AddMinutes(1)));
        Assert.Single(JobBook.Note(f, null, "فتح Chimera", T.AddMinutes(1)).Visits[0].Done);
    }

    [Fact]
    public void Edits_stay_short_and_the_csv_is_safe_for_excel()
    {
        var f = JobBook.Observe(VisitFile.Empty, T, [new(Mtp, "Samsung", "MTP", "SM-A546E")]);
        f = JobBook.Edit(f, f.Visits[0].Id, "أبو محمد", "=HYPERLINK(\"x\"), شاشة", "400 TL");
        string csv = JobBook.Csv(f.Visits);
        Assert.StartsWith("التاريخ,الوقت,الجهاز", csv, StringComparison.Ordinal);
        Assert.Contains("2026-12-19,15:00,Samsung SM-A546E,MTP,\"'=HYPERLINK(\"\"x\"\"), شاشة\",أبو محمد,400 TL", csv, StringComparison.Ordinal);
        Assert.Equal(80, JobBook.Edit(f, f.Visits[0].Id, new string('x', 500), "", "").Visits[0].Customer.Length);
        Assert.Empty(JobBook.Remove(f, f.Visits[0].Id).Visits);
        var back = JobBook.Parse(JobBook.Serialize(f));
        Assert.Equal(f.Visits[0].Customer, back.Visits[0].Customer);
        Assert.Single(JobBook.Between(f, T.Date, T.Date.AddDays(1)));
        Assert.Empty(JobBook.Between(f, T.Date.AddDays(1), T.Date.AddDays(2)));
    }
}

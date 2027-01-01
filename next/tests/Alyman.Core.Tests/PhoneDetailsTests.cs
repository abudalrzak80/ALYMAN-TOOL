using Alyman.Core.Phone;

namespace Alyman.Core.Tests;

public sealed class SamsungFirmwareTests
{
    [Theory]
    [InlineData("S928BXXU3AXH1", "SM-S928B", "XX", 'U', 3, 'A', 2024, 8)]
    [InlineData("G991BXXU5CVL1", "G991B", "XX", 'U', 5, 'C', 2022, 12)]
    [InlineData("S948BXXU1AZA1/S948BOXM1AZA1/S948BXXU1AZA1", "SM-S948B", "XX", 'U', 1, 'A', 2026, 1)]
    [InlineData("A546EXXSBCYC2", "SM-A546E", "XX", 'S', 11, 'C', 2025, 3)]   // binary B = 11, a security-only build
    public void A_samsung_build_id_tells_binary_upgrade_and_month(string build, string model, string region, char type, int binary, char upgrade, int year, int month)
    {
        var f = SamsungFirmware.Parse(build, model)!;
        Assert.Equal((region, type, binary, upgrade, year, month), (f.Region, f.UpdateType, f.Binary, f.Upgrade, f.Year, f.Month));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("14")]
    [InlineData("S928BXXU3AXM1")]     // month M does not exist
    [InlineData("S948BXXU9BAA3")]     // a year no one knows yet, and no model to check the rest by
    [InlineData("S928B-XXU3AXH1")]    // not a build ID
    public void Anything_else_is_not_read_as_a_build(string? build) => Assert.Null(SamsungFirmware.Parse(build));

    /// <summary>The bit decides what may be flashed: it must not go missing because the year has a new letter (after Z, 2026) or an old one.</summary>
    [Theory]
    [InlineData("S948BXXS9BAA3", "SM-S948B", 9, 0, "")]
    [InlineData("S948BXXSAB0A3", "SM-S948B", 10, 0, "")]
    [InlineData("G930FXXU1DQEF", "SM-G930F", 1, 2017, "أيار 2017")]
    public void The_bit_is_read_whatever_letter_the_year_has(string build, string model, int binary, int year, string builtOn)
    {
        var f = SamsungFirmware.Parse(build, model)!;
        Assert.Equal(("XX", binary, year, builtOn), (f.Region, f.Binary, f.Year, f.BuiltOn));
        var rows = PhoneDetails.Build(null, new Dictionary<string, string> { ["MN"] = model, ["VER"] = build });
        Assert.Contains(rows, r => r.Group == "security" && r.Value == binary.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(year != 0, rows.Any(r => r.Label == "تاريخ بناء النظام"));
    }

    [Fact]
    public void A_build_from_before_the_bit_existed_has_none_read_into_it() => Assert.Null(SamsungFirmware.Parse("I9505XXUGNH8", "GT-I9505"));

    [Fact]
    public void The_month_is_written_in_arabic() =>
        Assert.Equal("آب 2024", SamsungFirmware.Parse("S928BXXU3AXH1")!.BuiltOn);
}

public sealed class PhoneDetailsTests
{
    private static readonly MtpInfo Mtp = new("samsung", "SM-S948B", "17", "R5CX30ABCDE", "Galaxy S26 Ultra", 76,
        [new MtpStorage("Internal storage", 512_000_000_000, 401_000_000_000), new MtpStorage("", 0, 0)]);

    private static readonly Dictionary<string, string> Devcon = new()
    {
        ["MN"] = "SM-S948B", ["VER"] = "S948BXXU1AZA1/S948BOXM1AZA1/S948BXXU1AZA1/S948BXXU1AZA1", ["PRD"] = "TUR",
        ["SN"] = "R5CX30ABCDE", ["IMEI"] = "350000000000000", ["USER"] = "OWNER", ["CON"] = "AT,MTP",
    };

    private static string V(IReadOnlyList<DetailRow> rows, string label) => rows.Single(r => r.Label == label).Value;

    [Fact]
    public void Mtp_and_the_modem_together_give_the_full_card()
    {
        var rows = PhoneDetails.Build(Mtp, Devcon);
        Assert.Equal("SM-S948B", V(rows, "الموديل"));
        Assert.Equal("Galaxy S26 Ultra", V(rows, "اسم الجوال"));
        Assert.Equal("17", V(rows, "أندرويد"));
        Assert.Equal("76%", V(rows, "البطارية"));
        Assert.Equal("S948BXXU1AZA1", V(rows, "نسخة النظام"));
        Assert.Equal("كانون الثاني 2026", V(rows, "تاريخ بناء النظام"));
        Assert.Equal("1", V(rows, "Binary (البت): أقل نسخة بتقدر تفلّشها"));
        Assert.Equal("TUR", V(rows, "المنطقة (CSC)"));
        Assert.Equal("350000000000000", V(rows, "IMEI"));
        Assert.Equal("الكل \u2066512 GB\u2069 · الفاضي \u2066401 GB\u2069", V(rows, "التخزين: Internal storage"));
        Assert.Single(rows, r => r.Group == "storage");                  // an empty storage is left out
        Assert.Equal(rows.Count, rows.Select(r => r.Label).Distinct().Count());
    }

    [Fact]
    public void Mtp_alone_still_gives_the_basics_and_says_what_is_missing()
    {
        var rows = PhoneDetails.Build(Mtp, null);
        Assert.Equal("SM-S948B", V(rows, "الموديل"));
        Assert.DoesNotContain(rows, r => r.Label == "IMEI");
        var notes = PhoneDetails.Missing(rows, mtpAnswered: true, modemAnswered: false);
        Assert.Contains(notes, n => n.Contains("المودم", StringComparison.Ordinal));
        Assert.Contains(notes, n => n.Contains("رقعة الأمان", StringComparison.Ordinal));
    }

    [Fact]
    public void Nothing_at_all_says_so()
    {
        var rows = PhoneDetails.Build(null, null);
        Assert.Empty(rows);
        var notes = PhoneDetails.Missing(rows, false, false);
        Assert.StartsWith("ما ردّ الجوال", notes[0], StringComparison.Ordinal);
        Assert.Contains(notes, n => n.Contains("نقل الملفات", StringComparison.Ordinal));
    }

    [Fact]
    public void A_bad_imei_and_control_characters_are_never_shown()
    {
        var rows = PhoneDetails.Build(Mtp with { FriendlyName = "Abu\u0007Zain" }, new Dictionary<string, string> { ["MN"] = "SM-S948B", ["IMEI"] = "12AB" });
        Assert.DoesNotContain(rows, r => r.Label == "IMEI");
        Assert.Equal("AbuZain", V(rows, "اسم الجوال"));
    }

    [Theory]
    [InlineData(512_000_000_000UL, "512 GB")]
    [InlineData(64_400_000_000UL, "64.4 GB")]
    [InlineData(800_000_000UL, "800 MB")]
    public void Sizes_read_like_the_phones_own(ulong bytes, string text) => Assert.Equal(text, PhoneDetails.Size(bytes));
}

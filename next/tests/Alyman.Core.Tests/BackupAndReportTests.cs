using Alyman.Core.Drivers;
using Alyman.Core.Phone;
using Alyman.Core.Reports;

namespace Alyman.Core.Tests;

public class DriverBackupTests
{
    private static readonly DateTime When = new(2026, 12, 3, 9, 5, 0);

    [Theory]
    [InlineData("ALYMAN-PC", "ALYMAN-PC_2026-12-03_09-05")]
    [InlineData("محل اليمان", "----------_2026-12-03_09-05")]
    [InlineData("", "PC_2026-12-03_09-05")]
    [InlineData("..\\..\\Windows", "------Windows_2026-12-03_09-05")]
    public void New_names_are_safe(string machine, string want)
    {
        string n = DriverBackup.NewName(machine, When);
        Assert.Equal(want, n);
        Assert.True(DriverBackup.IsValidName(n));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("..")]
    [InlineData("PC_2026-12-03_09-05\\..\\x")]
    [InlineData("C:\\PC_2026-12-03_09-05")]
    [InlineData("PC_2026-12-03")]
    public void Other_names_are_refused(string? name) => Assert.False(DriverBackup.IsValidName(name));
}

public class PhoneReportTests
{
    private static PhoneCard Card(string model = "SM-A515F", string serial = "R58M12ABCDE") => PhoneCard.FromProps(serial,
        new Dictionary<string, string> { ["ro.product.brand"] = "samsung", ["ro.product.model"] = model, ["ro.build.version.release"] = "13", ["ro.boot.flash.locked"] = "1" },
        "490154203237518", false, 77);

    [Fact]
    public void Report_has_the_shop_the_phone_and_no_script()
    {
        string html = PhoneReport.Html(Card(), ShopInfo.Default, new DateTime(2026, 12, 3, 9, 5, 0));
        Assert.Contains("اليمان للاتصالات", html, StringComparison.Ordinal);
        Assert.Contains("0534 118 22 67", html, StringComparison.Ordinal);
        Assert.Contains("490154203237518 (صحيح)", html, StringComparison.Ordinal);
        Assert.Contains("مقفول", html, StringComparison.Ordinal);
        Assert.Contains("77%", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<script", html, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Values_from_the_phone_are_escaped()
    {
        string html = PhoneReport.Html(Card(model: "<img src=x onerror=alert(1)>"), ShopInfo.Default, DateTime.Now);
        Assert.DoesNotContain("<img", html, StringComparison.Ordinal);
        Assert.Contains("&lt;img", html, StringComparison.Ordinal);
    }

    [Fact]
    public void File_name_is_safe()
    {
        string n = PhoneReport.FileName(Card(model: "SM/A515F <x>", serial: "ab:12"), new DateTime(2026, 12, 3, 9, 5, 0));
        Assert.Equal("Report_2026-12-03_09-05_SM-A515F--x-_ab-12.html", n);
    }
}

using System.Globalization;
using Alyman.Core.Reports;
using Xunit;

namespace Alyman.Core.Tests;

public class WeeklyReportTests
{
    private static readonly DateTime From = new(2026, 12, 14), To = new(2026, 12, 20);
    private static Visit V(int day, string brand, string work = "", string price = "", string customer = "") =>
        new("v" + day + brand + price, new DateTime(2026, 12, day, 12, 0, 0), new DateTime(2026, 12, day, 13, 0, 0), "", brand, [], [], [], false, customer, work, price);

    [Theory]
    [InlineData("400 TL", "400", "TL")]
    [InlineData("₺1.500", "1500", "TL")]
    [InlineData("1,500 ليرة", "1500", "TL")]
    [InlineData("12.500,50 TL", "12500.50", "TL")]
    [InlineData("٣٥٠ ليرة", "350", "TL")]
    [InlineData("20$", "20", "$")]
    [InlineData("12,50 €", "12.50", "€")]
    [InlineData("400", "400", WeeklyReport.NoCurrency)]
    public void A_typed_price_is_read(string text, string amount, string currency)
        => Assert.Equal(new Money(decimal.Parse(amount, CultureInfo.InvariantCulture), currency), WeeklyReport.ParsePrice(text));

    [Theory]
    [InlineData("")]
    [InlineData("مجاني")]
    [InlineData("400+200")]
    [InlineData("300 دفع والباقي بعدين")]
    [InlineData("1.50.3")]
    public void A_price_that_is_not_clear_is_never_guessed(string text) => Assert.Null(WeeklyReport.ParsePrice(text));

    [Fact]
    public void Totals_keep_currencies_apart_and_count_what_was_left_out()
    {
        var s = WeeklyReport.Summarize([V(14, "Samsung", "سوفت", "400 TL"), V(14, "Samsung", "شاشة", "1.500 TL"), V(16, "Xiaomi", "سوفت", "20$"),
            V(17, "Xiaomi", "", "نص المبلغ"), V(18, "Samsung")], From, To);
        Assert.Equal([new Money(1900, "TL"), new Money(20, "$")], s.Income);
        Assert.Equal((5, 3, 1), (s.Phones, s.Priced, s.UnreadPrices));
        Assert.Equal(("Samsung", 3), s.Brands[0]);
        Assert.Equal(("سوفت", 2), s.Works[0]);
        Assert.Equal(7, s.Days.Count);
        Assert.Equal((From, 2), s.Days[0]);
        Assert.Empty(WeeklyReport.Summarize([], From, From.AddDays(90)).Days);
    }

    [Fact]
    public void The_page_is_safe_and_can_leave_the_customers_out()
    {
        Visit[] v = [V(15, "Samsung", "<script>alert(1)</script>", "نص المبلغ", "أبو محمد")];
        string html = WeeklyReport.Html(v, From, To, ShopInfo.Default, To);
        Assert.DoesNotContain("<script>", html, StringComparison.Ordinal);
        Assert.Contains("default-src 'none'", html, StringComparison.Ordinal);
        Assert.Contains("أبو محمد", WebDecode(html), StringComparison.Ordinal);
        Assert.Contains("ما انفهمت", html, StringComparison.Ordinal);
        Assert.DoesNotContain("أبو محمد", WebDecode(WeeklyReport.Html(v, From, To, ShopInfo.Default, To, hideCustomers: true)), StringComparison.Ordinal);
        Assert.Contains("ما في جوالات", WeeklyReport.Html([], From, To, ShopInfo.Default, To), StringComparison.Ordinal);
    }

    private static string WebDecode(string s) => System.Net.WebUtility.HtmlDecode(s);
}

using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace Alyman.Core.Reports;

/// <summary>A price as the technician typed it, understood: "400 TL", "₺1.500", "20$", "٣٥٠ ليرة".</summary>
public sealed record Money(decimal Amount, string Currency);

/// <summary>The numbers of a period. Prices that could not be read are counted, never guessed.</summary>
public sealed record WeeklySummary(int Phones, IReadOnlyList<Money> Income, int Priced, int UnreadPrices,
    IReadOnlyList<(string Name, int Count)> Brands, IReadOnlyList<(string Name, int Count)> Works, IReadOnlyList<(DateTime Day, int Count)> Days);

/// <summary>
/// The customer log of a period as one printable page (self-contained HTML, no scripts, nothing fetched): totals,
/// income per currency, the most frequent brands and jobs, phones per day, and the list itself.
/// </summary>
public static partial class WeeklyReport
{
    /// <summary>Shown for a price typed without a currency.</summary>
    public const string NoCurrency = "بدون عملة مكتوبة";

    [GeneratedRegex(@"\d+(?:[.,]\d+)*", RegexOptions.CultureInvariant)]
    private static partial Regex Number();

    /// <summary>Null for an empty price and for one that is not exactly one number with at most one known currency.</summary>
    public static Money? ParsePrice(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var sb = new StringBuilder();
        foreach (char c in text)
            sb.Append(c is >= '٠' and <= '٩' ? (char)('0' + (c - '٠')) : c switch { '٫' => '.', '٬' => ',', _ => c });
        string s = sb.ToString();
        var numbers = Number().Matches(s);
        if (numbers.Count != 1) return null;                        // "400+200", "300 / 350": not ours to add up
        string rest = (s[..numbers[0].Index] + " " + s[(numbers[0].Index + numbers[0].Length)..]).Trim().Trim('.').Trim().ToLowerInvariant();
        string? currency = rest switch
        {
            "" => NoCurrency,
            "tl" or "₺" or "try" or "ل" or "ليرة" or "ليره" or "تركي" or "ليرة تركية" or "ليرة تركي" or "lira" => "TL",
            "$" or "usd" or "دولار" or "dolar" => "$",
            "€" or "eur" or "يورو" or "euro" => "€",
            _ => null,
        };
        if (currency is null || Amount(numbers[0].Value) is not { } amount) return null;
        return new Money(amount, currency);
    }

    /// <summary>"1.500" and "1,500" are 1500 (three digits after the mark); "12,50" is 12.5.</summary>
    private static decimal? Amount(string n)
    {
        string[] parts = n.Split('.', ',');
        bool grouped = parts.Length > 1 && parts[0].Length is >= 1 and <= 3 && parts[0] != "0" && parts.Skip(1).All(p => p.Length == 3);
        string plain = parts.Length == 1 || grouped ? string.Concat(parts)
            : parts[^1].Length <= 2 && (parts.Length == 2 || parts[1..^1].All(p => p.Length == 3)) ? string.Concat(parts[..^1]) + "." + parts[^1]
            : string.Empty;
        return decimal.TryParse(plain, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var d) && d < 100_000_000 ? d : null;
    }

    private static List<(string, int)> Top(IEnumerable<string> names, int n) => names.Select(x => x.Trim()).Where(x => x.Length > 0)
        .GroupBy(x => x, StringComparer.OrdinalIgnoreCase).Select(g => (g.First(), g.Count()))
        .OrderByDescending(g => g.Item2).ThenBy(g => g.Item1, StringComparer.Ordinal).Take(n).ToList();

    /// <param name="from">The first day.</param>
    /// <param name="to">The last day, included.</param>
    public static WeeklySummary Summarize(IReadOnlyList<Visit> visits, DateTime from, DateTime to)
    {
        ArgumentNullException.ThrowIfNull(visits);
        var prices = visits.Where(v => !string.IsNullOrWhiteSpace(v.Price)).Select(v => ParsePrice(v.Price)).ToList();
        var income = prices.OfType<Money>().GroupBy(m => m.Currency).Select(g => new Money(g.Sum(m => m.Amount), g.Key))
            .OrderBy(m => m.Currency == "TL" ? 0 : m.Currency == NoCurrency ? 2 : 1).ThenBy(m => m.Currency, StringComparer.Ordinal).ToList();
        var days = new List<(DateTime, int)>();
        if (to >= from && (to - from).TotalDays <= 31)              // a longer period gets no day-by-day chart
            for (var d = from.Date; d <= to.Date; d = d.AddDays(1)) days.Add((d, visits.Count(v => v.Start.Date == d)));
        return new WeeklySummary(visits.Count, income, prices.Count(p => p is not null), prices.Count(p => p is null),
            Top(visits.Select(v => v.Brand), 6), Top(visits.Select(v => v.Work), 6), days);
    }

    public static string FileName(DateTime from, DateTime to) =>
        "zabaen-" + from.ToString("yyyyMMdd", CultureInfo.InvariantCulture) + "-" + to.ToString("yyyyMMdd", CultureInfo.InvariantCulture) + ".html";

    private static string E(string s) => WebUtility.HtmlEncode(s);
    private static string N(int n) => n.ToString(CultureInfo.InvariantCulture);
    private static string D(DateTime d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static string DayName(DateTime d) => d.DayOfWeek switch
    {
        DayOfWeek.Saturday => "السبت", DayOfWeek.Sunday => "الأحد", DayOfWeek.Monday => "الاثنين", DayOfWeek.Tuesday => "الثلاثاء",
        DayOfWeek.Wednesday => "الأربعاء", DayOfWeek.Thursday => "الخميس", _ => "الجمعة",
    };

    private static void Bars(StringBuilder sb, string title, IEnumerable<(string Name, int Count)> rows)
    {
        var list = rows.ToList();
        if (list.Count == 0) return;
        int max = Math.Max(1, list.Max(r => r.Count));
        sb.Append("<section><h2>").Append(E(title)).Append("</h2>");
        foreach (var (name, count) in list)
            sb.Append("<div class=\"bar\"><span><bdi>").Append(E(name)).Append("</bdi></span><i><b style=\"width:").Append(N(count * 100 / max)).Append("%\"></b></i><em>").Append(N(count)).Append("</em></div>");
        sb.Append("</section>");
    }

    /// <param name="hideCustomers">Leaves the customers' names out, for a copy that is passed on.</param>
    public static string Html(IReadOnlyList<Visit> visits, DateTime from, DateTime to, ShopInfo shop, DateTime when, bool hideCustomers = false)
    {
        ArgumentNullException.ThrowIfNull(shop);
        var s = Summarize(visits, from, to);
        var sb = new StringBuilder();
        sb.Append("<!doctype html><html lang=\"ar\" dir=\"rtl\"><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width\">")
          .Append("<meta http-equiv=\"Content-Security-Policy\" content=\"default-src 'none'; style-src 'unsafe-inline'\">")
          .Append("<title>").Append(E("سجل الزبائن " + D(from) + " - " + D(to))).Append("</title><style>")
          .Append("body{font:14px/1.6 'Segoe UI',Tahoma,Arial,sans-serif;color:#1b1a17;background:#fff;margin:28px auto;max-width:900px;padding:0 16px}")
          .Append("header{display:flex;justify-content:space-between;align-items:flex-end;gap:16px;border-bottom:3px solid #b8912f;padding-bottom:12px;margin-bottom:18px}")
          .Append("h1{margin:0;font-size:22px}h2{margin:0 0 8px;font-size:15px}.m{color:#6b665b;font-size:13px}")
          .Append(".tiles{display:flex;flex-wrap:wrap;gap:12px;margin-bottom:20px}.tile{flex:1;min-width:140px;border:1px solid #e3dcc8;border-radius:10px;padding:10px 14px}.tile b{display:block;font-size:22px}")
          .Append(".cols{display:grid;grid-template-columns:1fr 1fr;gap:20px 28px;margin-bottom:22px}section{break-inside:avoid}")
          .Append(".bar{display:flex;align-items:center;gap:10px;margin:4px 0}.bar span{width:42%;overflow-wrap:anywhere}.bar i{flex:1;background:#f3eee0;border-radius:4px;height:12px}.bar b{display:block;height:12px;background:#b8912f;border-radius:4px}.bar em{font-style:normal;width:28px}")
          .Append("table{width:100%;border-collapse:collapse;font-size:13px}th{text-align:right;border-bottom:2px solid #b8912f;padding:6px 8px}td{padding:6px 8px;border-bottom:1px solid #ece7da;vertical-align:top;overflow-wrap:anywhere}thead{display:table-header-group}tr{break-inside:avoid}")
          .Append("@media(max-width:600px){.cols{grid-template-columns:1fr}}@media print{body{margin:0;max-width:none;-webkit-print-color-adjust:exact;print-color-adjust:exact}}</style></head><body>")
          .Append("<header><div><h1>").Append(E(shop.Name)).Append("</h1><div class=\"m\">").Append(E(shop.Address)).Append(" · <bdi>").Append(E(shop.Phone)).Append("</bdi></div></div>")
          .Append("<div class=\"m\">سجل الزبائن من <bdi>").Append(D(from)).Append("</bdi> لـ <bdi>").Append(D(to)).Append("</bdi><br>انعمل بـ <bdi>")
          .Append(E(when.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture))).Append("</bdi></div></header>");

        sb.Append("<div class=\"tiles\"><div class=\"tile\"><b>").Append(N(s.Phones)).Append("</b>جوال</div>");
        foreach (var m in s.Income)
            sb.Append("<div class=\"tile\"><b><bdi>").Append(m.Amount.ToString("#,0.##", CultureInfo.InvariantCulture)).Append("</bdi></b>مجموع الأسعار: <bdi>").Append(E(m.Currency)).Append("</bdi></div>");
        sb.Append("</div>");
        int blank = s.Phones - s.Priced - s.UnreadPrices;
        if (blank > 0 || s.UnreadPrices > 0)
            sb.Append("<p class=\"m\">المجموع من ").Append(N(s.Priced)).Append(" جوال مكتوب سعره.")
              .Append(blank > 0 ? " بدون سعر: " + N(blank) + "." : string.Empty)
              .Append(s.UnreadPrices > 0 ? " سعر مكتوب بطريقة ما انفهمت وما انحسب: " + N(s.UnreadPrices) + " (عليه * بالجدول)." : string.Empty).Append("</p>");

        sb.Append("<div class=\"cols\">");
        Bars(sb, "أكتر الماركات", s.Brands);
        Bars(sb, "أكتر الشغل", s.Works);
        if (s.Phones > 0) Bars(sb, "الجوالات كل يوم", s.Days.Select(d => (DayName(d.Day) + " " + d.Day.ToString("dd/MM", CultureInfo.InvariantCulture), d.Count)));
        sb.Append("</div>");

        if (visits.Count == 0) sb.Append("<p>ما في جوالات بهالفترة.</p>");
        else
        {
            sb.Append("<table><thead><tr><th>الوقت</th><th>الجهاز</th>").Append(hideCustomers ? string.Empty : "<th>الزبون</th>").Append("<th>شو انعمل</th><th>السعر</th></tr></thead><tbody>");
            foreach (var v in visits.OrderBy(v => v.Start))
            {
                string work = v.Work.Length > 0 ? v.Work : string.Join(" · ", v.Done);
                bool unread = v.Price.Trim().Length > 0 && ParsePrice(v.Price) is null;
                sb.Append("<tr><td><bdi>").Append(E(v.Start.ToString("MM-dd HH:mm", CultureInfo.InvariantCulture))).Append("</bdi></td><td><bdi>").Append(E(JobBook.Device(v))).Append("</bdi></td>");
                if (!hideCustomers) sb.Append("<td>").Append(E(v.Customer)).Append("</td>");
                sb.Append("<td>").Append(E(work)).Append("</td><td><bdi>").Append(E(v.Price)).Append("</bdi>").Append(unread ? " *" : string.Empty).Append("</td></tr>");
            }
            sb.Append("</tbody></table>");
        }
        return sb.Append("</body></html>").ToString();
    }
}

using System.Globalization;
using System.Net;
using System.Text;
using Alyman.Core.Phone;

namespace Alyman.Core.Reports;

/// <summary>The shop details printed at the top of every customer report.</summary>
public sealed record ShopInfo(string Name, string Address, string Phone)
{
    public static ShopInfo Default { get; } = new("اليمان للاتصالات", "Nizip - Gaziantep", "0534 118 22 67");
}

/// <summary>A printable customer report of one phone, as a self-contained HTML page (no scripts, no outside files).</summary>
public static class PhoneReport
{
    public static string FileName(PhoneCard c, DateTime when)
    {
        ArgumentNullException.ThrowIfNull(c);
        var sb = new StringBuilder();
        foreach (char ch in (c.Model.Length > 0 ? c.Model : "Phone") + "_" + c.Serial)
            sb.Append(char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_' ? ch : '-');
        return "Report_" + when.ToString("yyyy-MM-dd_HH-mm", CultureInfo.InvariantCulture) + "_" + sb + ".html";
    }

    public static string Html(PhoneCard c, ShopInfo shop, DateTime when)
    {
        ArgumentNullException.ThrowIfNull(c);
        ArgumentNullException.ThrowIfNull(shop);
        string lockText = c.Lock switch { BootloaderLock.Locked => "مقفول", BootloaderLock.Unlocked => "مفتوح", _ => "غير معروف" };
        var rows = new List<(string, string)>
        {
            ("الشركة", c.Brand), ("الموديل", c.Model), ("الاسم التجاري", c.MarketName), ("اسم الجهاز", c.Device),
            ("أندرويد", c.Android.Length > 0 ? c.Android + (c.Sdk.Length > 0 ? " (SDK " + c.Sdk + ")" : "") : ""),
            ("رقم البناء", c.Build), ("رقعة الأمان", c.SecurityPatch), ("المعالج", (c.Chip.Length > 0 ? c.Chip : c.Platform)),
            ("المنطقة", c.Region),
            ("IMEI", c.Imei.Length > 0 ? c.Imei + (c.ImeiValid ? " (صحيح)" : " (غير صحيح)") : ""),
            ("البوتلودر", lockText),
            ("الروت", c.Rooted is null ? "" : c.Rooted.Value ? "مفعّل" : "غير مفعّل"),
            ("البطارية", c.BatteryPercent is null ? "" : c.BatteryPercent.Value.ToString(CultureInfo.InvariantCulture) + "%"),
            ("الرقم التسلسلي", c.Serial),
        };
        var sb = new StringBuilder();
        sb.Append("<!doctype html><html lang=\"ar\" dir=\"rtl\"><head><meta charset=\"utf-8\">")
          .Append("<meta http-equiv=\"Content-Security-Policy\" content=\"default-src 'none'; style-src 'unsafe-inline'\">")
          .Append("<title>").Append(E("تقرير الجوال - " + (c.MarketName.Length > 0 ? c.MarketName : c.Name))).Append("</title><style>")
          .Append("body{font:14px/1.6 'Segoe UI',Tahoma,Arial,sans-serif;color:#17202b;margin:32px auto;max-width:760px;padding:0 16px}")
          .Append("header{display:flex;justify-content:space-between;align-items:flex-end;border-bottom:3px solid #0f8b80;padding-bottom:12px;margin-bottom:20px}")
          .Append("h1{margin:0;font-size:22px;color:#0f1f33}h2{margin:0 0 4px;font-size:18px}.m{color:#64707f;font-size:13px}")
          .Append("table{width:100%;border-collapse:collapse}td{padding:8px 10px;border-bottom:1px solid #e2e7ee;vertical-align:top}")
          .Append("td:first-child{color:#64707f;width:34%}td bdi{direction:ltr;unicode-bidi:isolate}")
          .Append(".sign{display:flex;justify-content:space-between;margin-top:48px;color:#64707f}.sign div{border-top:1px solid #94a1b2;padding-top:6px;width:40%;text-align:center}")
          .Append("@media print{body{margin:0}}</style></head><body>")
          .Append("<header><div><h1>").Append(E(shop.Name)).Append("</h1><div class=\"m\">").Append(E(shop.Address)).Append(" · <bdi>").Append(E(shop.Phone)).Append("</bdi></div></div>")
          .Append("<div class=\"m\">").Append(E(when.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture))).Append("</div></header>")
          .Append("<h2>تقرير فحص الجوال: <bdi>").Append(E(c.MarketName.Length > 0 ? c.MarketName : c.Name)).Append("</bdi></h2>")
          .Append("<p class=\"m\">قُرئت هذه المعلومات من الجوال مباشرة عبر ADB.</p><table>");
        foreach (var (k, v) in rows)
            sb.Append("<tr><td>").Append(E(k)).Append("</td><td><bdi>").Append(v.Length > 0 ? E(v) : "—").Append("</bdi></td></tr>");
        sb.Append("</table><div class=\"sign\"><div>توقيع الفني</div><div>توقيع الزبون</div></div></body></html>");
        return sb.ToString();
    }

    private static string E(string s) => WebUtility.HtmlEncode(s);
}

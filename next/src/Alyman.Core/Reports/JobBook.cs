using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Alyman.Core.Reports;

/// <summary>
/// One customer phone on the bench: from the moment it was plugged until it left, across its modes
/// (MTP → Download → MTP is one visit). No serial and no IMEI are kept: only what is shown here.
/// </summary>
/// <param name="Keys">The USB VID/PID of each mode it showed (to follow it while plugged).</param>
/// <param name="Open">Plugged in right now.</param>
/// <param name="Done">What ALYMAN did or opened for it ("إصلاح تعريف ✔", "فتح Chimera").</param>
/// <param name="Customer">Typed by the technician; empty by default. So are Work and Price.</param>
public sealed record Visit(string Id, DateTime Start, DateTime Last, string Model, string Brand, IReadOnlyList<string> Modes,
    IReadOnlyList<string> Done, IReadOnlyList<string> Keys, bool Open = false, string Customer = "", string Work = "", string Price = "");

/// <summary>Jobs\visits.json at the station.</summary>
public sealed record VisitFile(int Version, IReadOnlyList<Visit> Visits)
{
    public static VisitFile Empty { get; } = new(1, []);
}

/// <summary>One phone seen by the live scan: its VID/PID, brand, mode and model (empty when not known).</summary>
public sealed record SeenPhone(string Key, string Brand, string Mode, string Model);

/// <summary>
/// «سجل الزبائن»: every phone that was plugged, kept on this PC only, with what was done for it. The technician adds
/// the customer, the work and the price; a date range goes out as a CSV for the weekly log.
/// </summary>
public static class JobBook
{
    public const string FileName = "visits.json";
    public const int MaxVisits = 5000;

    /// <summary>A phone that comes back within this time (a mode switch, a reboot) is the same visit.</summary>
    public static readonly TimeSpan Gap = TimeSpan.FromMinutes(3);

    private static bool SameModel(string a, string b) => a.Length == 0 || b.Length == 0 || a.Equals(b, StringComparison.OrdinalIgnoreCase);

    /// <summary>Names of a chip or of Android itself: any brand shows them in a flash mode.</summary>
    private static bool AnyBrand(string brand) => brand is "" or "Qualcomm" or "MediaTek" or "Android" or "Google" or "Google Pixel" or "Unisoc/SPD" or "Rockchip" or "Allwinner" or "Amlogic";

    /// <summary>A Xiaomi that shows as "Android" in Fastboot is still that Xiaomi; a Xiaomi after a Samsung is another customer's phone.</summary>
    private static bool SameBrand(string a, string b) => AnyBrand(a) || AnyBrand(b) || a.Equals(b, StringComparison.OrdinalIgnoreCase);

    private static IReadOnlyList<string> With(IReadOnlyList<string> list, string item) =>
        item.Length == 0 || list.Contains(item, StringComparer.OrdinalIgnoreCase) ? list : [.. list, item];

    /// <summary>
    /// Follows the scan: phones still plugged keep their visit open; one that left closes it; one that comes back
    /// within <see cref="Gap"/> with a compatible model continues it; anything else opens a new visit.
    /// </summary>
    public static VisitFile Observe(VisitFile file, DateTime now, IReadOnlyList<SeenPhone> phones)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(phones);
        var list = file.Visits.ToList();
        var present = phones.Select(p => p.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        // close what left
        for (int i = 0; i < list.Count; i++)
            if (list[i].Open && !list[i].Keys.Any(present.Contains)) list[i] = list[i] with { Open = false, Last = now };
        foreach (var p in phones)
        {
            int i = list.FindIndex(v => v.Open && v.Keys.Contains(p.Key, StringComparer.OrdinalIgnoreCase));
            if (i < 0)
                i = list.FindIndex(v => !v.Open && now - v.Last <= Gap && SameModel(v.Model, p.Model) && SameBrand(v.Brand, p.Brand));
            if (i < 0)
            {
                list.Insert(0, new Visit(Guid.NewGuid().ToString("N")[..12], now, now, p.Model, p.Brand, p.Mode.Length > 0 ? [p.Mode] : [], [], [p.Key], Open: true));
                continue;
            }
            var v = list[i];
            list[i] = v with
            {
                Open = true, Last = now,
                Model = v.Model.Length > 0 ? v.Model : p.Model,
                Brand = AnyBrand(v.Brand) && p.Brand.Length > 0 ? p.Brand : v.Brand,
                Modes = With(v.Modes, p.Mode), Keys = With(v.Keys, p.Key),
            };
        }
        return file with { Visits = list.Take(MaxVisits).ToList() };
    }

    /// <summary>
    /// Writes what was done on the visit of that phone (its VID/PID key). Without a key (a tool was opened): on the
    /// open visit seen last, else on a visit that ended in the last <see cref="Gap"/>. Unchanged when there is none: work
    /// on one phone is never written on another customer's.
    /// </summary>
    public static VisitFile Note(VisitFile file, string? key, string text, DateTime now)
    {
        ArgumentNullException.ThrowIfNull(file);
        if (string.IsNullOrWhiteSpace(text)) return file;
        var list = file.Visits.ToList();
        int i = key is null ? -1 : list.FindIndex(v => v.Keys.Contains(key, StringComparer.OrdinalIgnoreCase) && (v.Open || now - v.Last <= Gap));
        if (key is null) i = list.FindIndex(v => v.Open);
        if (key is null && i < 0) i = list.FindIndex(v => now - v.Last <= Gap);
        if (i < 0) return file;
        var done = list[i].Done;
        if (done.Count > 0 && done[^1] == text) return file;
        list[i] = list[i] with { Done = [.. done.TakeLast(29), text.Trim()] };
        return file with { Visits = list };
    }

    private static string Cut(string? s, int n) { string t = (s ?? string.Empty).Replace('\r', ' ').Replace('\n', ' ').Trim(); return t.Length <= n ? t : t[..n]; }

    public static VisitFile Edit(VisitFile file, string id, string customer, string work, string price)
    {
        ArgumentNullException.ThrowIfNull(file);
        return file with { Visits = file.Visits.Select(v => v.Id == id ? v with { Customer = Cut(customer, 80), Work = Cut(work, 300), Price = Cut(price, 30) } : v).ToList() };
    }

    public static VisitFile Remove(VisitFile file, string id)
    {
        ArgumentNullException.ThrowIfNull(file);
        return file with { Visits = file.Visits.Where(v => v.Id != id).ToList() };
    }

    /// <summary>
    /// The log with the visits of an earlier copy that are missing in it. What is here stays as it is; a visit that comes
    /// back is over, even when the phone was plugged in at the moment of the copy.
    /// </summary>
    public static VisitFile Join(VisitFile here, VisitFile copy)
    {
        ArgumentNullException.ThrowIfNull(here);
        ArgumentNullException.ThrowIfNull(copy);
        var ids = here.Visits.Select(v => v.Id).ToHashSet(StringComparer.Ordinal);
        var back = copy.Visits.Where(v => ids.Add(v.Id)).Select(v => v with { Open = false }).ToList();
        return back.Count == 0 ? here : here with { Visits = here.Visits.Concat(back).OrderByDescending(v => v.Start).Take(MaxVisits).ToList() };
    }

    public static IReadOnlyList<Visit> Between(VisitFile file, DateTime from, DateTime to)
    {
        ArgumentNullException.ThrowIfNull(file);
        return file.Visits.Where(v => v.Start >= from && v.Start < to).OrderByDescending(v => v.Start).ToList();
    }

    /// <summary>What the device is called on the log: the model, else the brand.</summary>
    public static string Device(Visit v)
    {
        ArgumentNullException.ThrowIfNull(v);
        return v.Model.Length == 0 ? v.Brand : v.Brand.Length == 0 || v.Model.Contains(v.Brand, StringComparison.OrdinalIgnoreCase) ? v.Model : v.Brand + " " + v.Model;
    }

    private static string Field(string s)
    {
        // a cell that Excel would run as a formula starts with a quote mark instead
        if (s.Length > 0 && "=+-@\t".Contains(s[0], StringComparison.Ordinal)) s = "'" + s;
        return s.IndexOfAny([',', '"', '\n', '\r', ';']) >= 0 ? "\"" + s.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"" : s;
    }

    /// <summary>The visits as CSV (UTF-8 with BOM, so Excel shows Arabic), oldest first.</summary>
    public static string Csv(IEnumerable<Visit> visits)
    {
        ArgumentNullException.ThrowIfNull(visits);
        var sb = new StringBuilder();
        sb.Append("التاريخ,الوقت,الجهاز,الأوضاع,شو انعمل,الزبون,السعر\r\n");
        foreach (var v in visits.OrderBy(v => v.Start))
        {
            string work = string.Join(" · ", new[] { v.Work }.Concat(v.Done).Where(x => x.Length > 0));
            sb.Append(string.Join(",", new[]
            {
                v.Start.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), v.Start.ToString("HH:mm", CultureInfo.InvariantCulture),
                Device(v), string.Join(" ← ", v.Modes), work, v.Customer, v.Price,
            }.Select(Field))).Append("\r\n");
        }
        return sb.ToString();
    }

    private static readonly JsonSerializerOptions Options = new() { WriteIndented = false };

    public static string Serialize(VisitFile file) => JsonSerializer.Serialize(file, Options);

    /// <summary>Whether the text is a customers' log at all: a cut, empty or zeroed file is not (see <see cref="SafeFile"/>).</summary>
    public static bool IsGood(string json)
    {
        try { return JsonSerializer.Deserialize<VisitFile>(json)?.Visits is not null; }
        catch (JsonException) { return false; }
    }

    public static VisitFile Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return VisitFile.Empty;
        try
        {
            var f = JsonSerializer.Deserialize<VisitFile>(json);
            if (f?.Visits is null) return VisitFile.Empty;
            return new VisitFile(1, f.Visits.Where(v => v is not null && !string.IsNullOrEmpty(v.Id))
                .Select(v => v with
                {
                    Model = v.Model ?? string.Empty, Brand = v.Brand ?? string.Empty, Modes = v.Modes ?? [], Done = v.Done ?? [], Keys = v.Keys ?? [],
                    Customer = v.Customer ?? string.Empty, Work = v.Work ?? string.Empty, Price = v.Price ?? string.Empty,
                }).Take(MaxVisits).ToList());
        }
        catch (JsonException) { return VisitFile.Empty; }
    }
}

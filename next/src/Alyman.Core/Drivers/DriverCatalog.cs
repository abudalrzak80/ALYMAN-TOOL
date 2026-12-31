using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;

namespace Alyman.Core.Drivers;

/// <summary>One search result of the Microsoft Update Catalog.</summary>
public sealed record CatalogRow(string Id, string Title, string Products, string Classification, DateTime? Date, string Version, long Bytes);

/// <summary>One file of a catalog update: where it is and its SHA-1 as the catalog states it.</summary>
public sealed record CatalogFile(Uri Url, byte[] Sha1);

/// <summary>
/// The Microsoft Update Catalog, the official library where chip and phone makers publish signed drivers
/// (ported from v10 "DRIVER FROM THE INTERNET"). Pure parsing and choosing; the Windows side downloads.
/// Safety: only https links on Microsoft's download hosts, only .cab files, each checked against the SHA-1
/// the catalog gives; the package's catalog must be signed by Microsoft and an INF must name this exact device.
/// </summary>
public static partial class DriverCatalog
{
    public const string Base = "https://www.catalog.update.microsoft.com/";

    /// <summary>Packages bigger than this are skipped (graphics suites and the like are never a phone driver).</summary>
    public const long MaxBytes = 300L * 1024 * 1024;

    /// <summary>Rows on one page of results: a page this full has more behind it.</summary>
    public const int PageRows = 25;

    private static readonly string[] Hosts = ["download.windowsupdate.com", "download.microsoft.com", "delivery.mp.microsoft.com"];

    /// <summary>The chip or phone maker for a USB vendor ID, to try its own package before a modem OEM's that reuses the ID.</summary>
    private static readonly Dictionary<string, string> Makers = new(StringComparer.OrdinalIgnoreCase)
    {
        ["0E8D"] = "MediaTek", ["05C6"] = "Qualcomm", ["1782"] = "Unisoc|Spreadtrum|SPRD", ["04E8"] = "Samsung", ["18D1"] = "Google",
        ["0403"] = "FTDI|Future Technology", ["12D1"] = "Huawei", ["339B"] = "Honor", ["2717"] = "Xiaomi", ["22D9"] = "OPPO|OPLUS|realme",
        ["1A86"] = "WCH|QinHeng", ["067B"] = "Prolific", ["10C4"] = "Silicon Lab",
    };

    [GeneratedRegex(@"id=[""']([0-9a-fA-F\-]{36})_R\d+[""']", RegexOptions.CultureInvariant)]
    private static partial Regex RowId();

    [GeneratedRegex(@"files\[(\d+)\]\.(url|digest)\s*=\s*'([^']*)'", RegexOptions.CultureInvariant)]
    private static partial Regex FileField();

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex Spaces();

    [GeneratedRegex(@"<[^>]+>", RegexOptions.CultureInvariant)]
    private static partial Regex Tags();

    [GeneratedRegex(@"&REV_[0-9A-F]+", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex Rev();

    [GeneratedRegex(@"^(USB\\VID_[0-9A-F]{4}&PID_[0-9A-F]{4})&MI_", RegexOptions.CultureInvariant)]
    private static partial Regex UsbWithInterface();

    [GeneratedRegex(@"^(PCI\\VEN_[0-9A-F]{4}&DEV_[0-9A-F]{4})", RegexOptions.CultureInvariant)]
    private static partial Regex PciVenDev();

    /// <summary>Kinds of device, not one. And an ID with a brace: the library answers it with a page that says nothing, whatever it has.</summary>
    [GeneratedRegex(@"^USB\\(?:CLASS|COMPAT_|COMPOSITE)|^(?:USB|PCI|HID|ACPI)\\?$|[{}]", RegexOptions.CultureInvariant)]
    private static partial Regex NotSearchable();

    [GeneratedRegex(@"VID_([0-9A-F]{4})", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex Vid();

    [GeneratedRegex(@"\bARM64\b|\bx86\b", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex OtherArch();

    [GeneratedRegex(@"Windows 1[01]|Windows - Client|Windows 8\.1 and later", RegexOptions.CultureInvariant)]
    private static partial Regex ModernWindows();

    public static Uri SearchUrl(string query, int page = 0) =>
        new(Base + "Search.aspx?q=" + Uri.EscapeDataString(query) + (page > 0 ? "&p=" + page.ToString(CultureInfo.InvariantCulture) : string.Empty));

    [GeneratedRegex(@"searchDuration""[^>]*>[^<]*?\bof\s+([\d.,]+)", RegexOptions.CultureInvariant)]
    private static partial Regex TotalRows();

    /// <summary>How many rows the whole search has ("1 - 25 of 601 (page 1 of 25)"); the page's own number when it does not say.</summary>
    public static int Total(string html, int onPage)
    {
        ArgumentNullException.ThrowIfNull(html);
        return TotalRows().Match(html) is { Success: true } m
            && int.TryParse(m.Groups[1].Value.Replace(",", string.Empty, StringComparison.Ordinal).Replace(".", string.Empty, StringComparison.Ordinal), NumberStyles.None, CultureInfo.InvariantCulture, out int n)
            ? Math.Max(n, onPage) : onPage;
    }

    /// <summary>The page answers the search: with rows, or by saying that there are none.</summary>
    public static bool IsAnswer(string html)
    {
        ArgumentNullException.ThrowIfNull(html);
        return html.Contains("_searchDuration\"", StringComparison.Ordinal) || html.Contains("_noResultText\"", StringComparison.Ordinal) || RowId().IsMatch(html);
    }

    /// <summary>The page that refuses a search: too many came in a short time.</summary>
    public static bool IsBusy(string html)
    {
        ArgumentNullException.ThrowIfNull(html);
        return html.Contains("_searchThrottled\"", StringComparison.Ordinal);
    }

    /// <summary>The form body DownloadDialog.aspx takes for one update.</summary>
    public static string DownloadForm(string updateId)
    {
        if (!Guid.TryParseExact(updateId, "D", out _)) throw new ArgumentException("not an update id", nameof(updateId));
        string json = "[{\"size\":0,\"languages\":\"\",\"uidInfo\":\"" + updateId + "\",\"updateID\":\"" + updateId + "\"}]";
        return "updateIDs=" + Uri.EscapeDataString(json) + "&updateIDsBlockedForImport=&wsusApiPresent=&contentImport=&sku=&serverName=&ssl=&portNumber=&version=";
    }

    /// <summary>What to search for, most exact first: the IDs without revision, plus VID/PID without the interface and PCI VEN/DEV. At most 4.</summary>
    public static IReadOnlyList<string> Queries(IEnumerable<string> ids)
    {
        ArgumentNullException.ThrowIfNull(ids);
        var q = new List<string>();
        void Add(string s) { if (!q.Contains(s, StringComparer.Ordinal)) q.Add(s); }
        foreach (var raw in ids)
        {
            string u = Rev().Replace(raw.Trim().ToUpperInvariant(), string.Empty);
            if (u.Length == 0 || NotSearchable().IsMatch(u)) continue;
            Add(u);
            if (UsbWithInterface().Match(u) is { Success: true } m) Add(m.Groups[1].Value);
            if (PciVenDev().Match(u) is { Success: true } p) Add(p.Groups[1].Value);
        }
        return q.Take(4).ToList();
    }

    /// <summary>Reads the results table of a search page.</summary>
    public static IReadOnlyList<CatalogRow> ParseSearch(string html)
    {
        ArgumentNullException.ThrowIfNull(html);
        var rows = new List<CatalogRow>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match m in RowId().Matches(html))
        {
            string id = m.Groups[1].Value.ToLowerInvariant();
            if (!seen.Add(id)) continue;
            string q = Regex.Escape(m.Groups[1].Value);
            string title = Cell(html, @"id=['""]" + q + @"_link['""][^>]*>(.*?)</a>");
            if (title.Length == 0) title = Cell(html, @"id=""" + q + @"_C1_R\d+""[^>]*>(.*?)</td>");
            string date = Cell(html, @"id=""" + q + @"_C4_R\d+""[^>]*>(.*?)</td>");
            string size = Cell(html, @"id=""" + q + @"_originalSize""[^>]*>(.*?)</span>");
            rows.Add(new CatalogRow(id, title,
                Cell(html, @"id=""" + q + @"_C2_R\d+""[^>]*>(.*?)</td>"),
                Cell(html, @"id=""" + q + @"_C3_R\d+""[^>]*>(.*?)</td>"),
                DateTime.TryParseExact(date, ["M/d/yyyy", "MM/dd/yyyy"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null,
                Cell(html, @"id=""" + q + @"_C5_R\d+""[^>]*>(.*?)</td>"),
                long.TryParse(size, NumberStyles.Integer, CultureInfo.InvariantCulture, out var b) ? b : 0));
        }
        return rows;
    }

    private static string Cell(string html, string pattern)
    {
        var m = Regex.Match(html, pattern, RegexOptions.Singleline | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2));
        return m.Success ? Spaces().Replace(WebUtility.HtmlDecode(Tags().Replace(m.Groups[1].Value, string.Empty)), " ").Trim() : string.Empty;
    }

    /// <summary>
    /// Drivers only, not ARM64/x86, over <see cref="MaxBytes"/> dropped. First the ones made for this Windows
    /// (<see cref="WindowsFit"/>), then the ones for a newer Windows 10/11 (their INF may still fit), and only when there
    /// are none of those the old ones. In each group the maker's own package first (by the VID in the query), then the
    /// newest. The same package listed once per Windows version is one row.
    /// </summary>
    /// <param name="build">This PC's Windows build (19044, 26100…).</param>
    public static IReadOnlyList<CatalogRow> Rank(IEnumerable<CatalogRow> rows, string query, int build, long maxBytes = MaxBytes)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(query);
        var drivers = rows.Where(r => r.Classification.Contains("Driver", StringComparison.OrdinalIgnoreCase) && r.Bytes <= maxBytes).ToList();
        var native = drivers.Where(r => !OtherArch().IsMatch(r.Title)).ToList();
        var modern = native.Where(r => ModernWindows().IsMatch(r.Products)).ToList();
        var pick = modern.Count > 0 ? modern : native.Count > 0 ? native : drivers;
        Regex? maker = Vid().Match(query) is { Success: true } v && Makers.TryGetValue(v.Groups[1].Value, out var names)
            ? new Regex(names, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1))
            : null;
        int Fit(CatalogRow r) => WindowsFit.MinBuild(r.Products) is { } min ? (min <= build ? 0 : 2) : 1;
        return pick.Select(r => (Row: r, Fit: Fit(r)))
            .OrderBy(x => x.Fit).ThenByDescending(x => WindowsFit.MinBuild(x.Row.Products) ?? 0)      // of one package's rows, the one closest to this Windows
            .GroupBy(x => (x.Row.Title, x.Row.Bytes, x.Row.Date)).Select(g => g.First())
            .OrderBy(x => x.Fit)
            .ThenBy(x => maker is not null && maker.IsMatch(x.Row.Title) ? 0 : 1)
            .ThenByDescending(x => x.Row.Date ?? DateTime.MinValue)
            .Select(x => x.Row).ToList();
    }

    /// <summary>True for an https link to a .cab on one of Microsoft's download hosts (the host itself or a subdomain of it).</summary>
    public static bool IsTrustedDownload(Uri? url)
    {
        if (url is null || !url.IsAbsoluteUri || url.Scheme != Uri.UriSchemeHttps || !url.IsDefaultPort) return false;
        string host = url.IdnHost.ToLowerInvariant();
        bool hostOk = Hosts.Any(h => host == h || host.EndsWith("." + h, StringComparison.Ordinal));
        return hostOk && url.AbsolutePath.EndsWith(".cab", StringComparison.OrdinalIgnoreCase) && url.UserInfo.Length == 0;
    }

    /// <summary>The trusted .cab files in a DownloadDialog page, each with the SHA-1 the page states. A file without a usable digest is left out.</summary>
    public static IReadOnlyList<CatalogFile> ParseDownload(string html)
    {
        ArgumentNullException.ThrowIfNull(html);
        var urls = new Dictionary<int, string>();
        var digests = new Dictionary<int, string>();
        foreach (Match m in FileField().Matches(html))
        {
            int i = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            (m.Groups[2].Value == "url" ? urls : digests)[i] = m.Groups[3].Value;
        }
        var files = new List<CatalogFile>();
        foreach (var (i, u) in urls.OrderBy(x => x.Key))
        {
            if (!Uri.TryCreate(u, UriKind.Absolute, out var url) || !IsTrustedDownload(url)) continue;
            if (!digests.TryGetValue(i, out var d)) continue;
            byte[] sha1;
            try { sha1 = Convert.FromBase64String(d); }
            catch (FormatException) { continue; }
            if (sha1.Length == 20) files.Add(new CatalogFile(url, sha1));
        }
        return files;
    }

    /// <summary>A WHQL catalog is signed by Microsoft's hardware publisher (or by Microsoft Windows itself for inbox packages).</summary>
    public static bool IsMicrosoftSigner(string? subject) =>
        subject is not null && (subject.Contains("CN=Microsoft Windows Hardware Compatibility Publisher", StringComparison.OrdinalIgnoreCase)
            || subject.Contains("CN=Microsoft Windows,", StringComparison.OrdinalIgnoreCase)
            || subject.EndsWith("CN=Microsoft Windows", StringComparison.OrdinalIgnoreCase))
        && subject.Contains("O=Microsoft Corporation", StringComparison.OrdinalIgnoreCase);

    [GeneratedRegex(@"^\s*CatalogFile(?:\.(?<for>[A-Za-z0-9_.]+))?\s*=\s*""?(?<name>[^"";\s]+)""?", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.Multiline)]
    private static partial Regex CatalogLine();

    /// <summary>
    /// The .cat file that signs an INF on a 64-bit Windows, a bare file name: CatalogFile.NTamd64 when the INF has one, else
    /// CatalogFile.NT, else plain CatalogFile. The catalog of 32-bit Windows that comes along is not looked at by Windows, is
    /// often missing or not Microsoft's, and says nothing about the driver this PC gets (Broadcom's Wi-Fi packages).
    /// </summary>
    public static IReadOnlyList<string> InfCatalogs(string infText)
    {
        ArgumentNullException.ThrowIfNull(infText);
        var all = CatalogLine().Matches(infText).Select(m => (For: m.Groups["for"].Value, Name: m.Groups["name"].Value.Trim())).ToList();
        foreach (var platform in new[] { "NTamd64", "NT", string.Empty })
            if (all.Any(c => c.For.Equals(platform, StringComparison.OrdinalIgnoreCase)))
                return all.Where(c => c.For.Equals(platform, StringComparison.OrdinalIgnoreCase)).Select(c => c.Name)
                    .Where(n => n.EndsWith(".cat", StringComparison.OrdinalIgnoreCase) && n.IndexOfAny(['\\', '/', ':']) < 0)
                    .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return [];
    }

    /// <summary>A short folder name for one device under Drivers\_Web.</summary>
    public static string FolderTag(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        var chars = key.Select(c => char.IsAsciiLetterOrDigit(c) ? c : '_').ToArray();
        string s = new string(chars).Trim('_');
        return s.Length == 0 ? "device" : s.Length > 60 ? s[..60] : s;
    }
}

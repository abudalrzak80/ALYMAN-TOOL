using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;

namespace Alyman.Core.Drivers;

/// <summary>What the Microsoft Update Catalog says about one driver on its own page: before a megabyte of it is downloaded.</summary>
/// <param name="Class">The catalog's coarse kind ("Networking", "Video", "Sound", "OtherHardware", "Firmware").</param>
/// <param name="Date">The driver's own date (DriverVer), the one Windows compares; not the day it was published.</param>
/// <param name="HardwareIds">The exact IDs it is for, upper case. A driver for many devices is published in parts of <see cref="IdsPerPart"/>.</param>
public sealed record CatalogDetail(string Title, string Class, string Provider, string Version, DateTime? Date, IReadOnlyList<string> HardwareIds)
{
    /// <summary>A driver with more IDs than this is published as several updates with the same file, each naming a part of them.</summary>
    public const int IdsPerPart = 300;

    /// <summary>True when more IDs of the same driver are on another update's page: an ID missing here proves nothing.</summary>
    public bool OnePart => HardwareIds.Count >= IdsPerPart;
}

public static partial class DriverCatalog
{
    [GeneratedRegex(@"id=""driverhwIDs""[^>]*>(.*?)(?=<div[^>]*\bid=""|</form|$)", RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex IdsBox();

    [GeneratedRegex(@"<div[^>]*>\s*([^<]+?)\s*</div>", RegexOptions.CultureInvariant)]
    private static partial Regex OneId();

    /// <summary>Add-ons to a driver and board firmware: named like drivers in the catalog, but never the driver of a device.</summary>
    [GeneratedRegex(@"\b(?:Extension|SoftwareComponent|Firmware)\b\s*(?:-|Driver Update)", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex NotADriver();

    public static Uri DetailUrl(string updateId) => Guid.TryParseExact(updateId, "D", out _)
        ? new Uri(Base + "ScopedViewInline.aspx?updateid=" + updateId)
        : throw new ArgumentException("not an update id", nameof(updateId));

    /// <summary>Reads an update's own page; null when it is not one.</summary>
    public static CatalogDetail? ParseDetail(string html)
    {
        ArgumentNullException.ThrowIfNull(html);
        string Field(string name) => Cell(html, @"id=""ScopedViewHandler_" + name + @"""[^>]*>(.*?)</span>");
        string version = Field("version"), cls = Field("driverClass");
        if (version.Length == 0 && cls.Length == 0) return null;
        var ids = IdsBox().Match(html) is { Success: true } box
            ? OneId().Matches(box.Groups[1].Value).Select(m => WebUtility.HtmlDecode(m.Groups[1].Value).Trim().ToUpperInvariant())
                .Where(i => i.Contains('\\', StringComparison.Ordinal)).Distinct(StringComparer.Ordinal).ToList()
            : [];
        return new CatalogDetail(Field("titleText"), cls, Field("driverProvider"), version,
            DateTime.TryParseExact(Field("versionDate"), ["M/d/yyyy", "MM/dd/yyyy"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null, ids);
    }

    /// <summary>
    /// The rows that can be a PC part's own driver on this Windows, newest first: drivers for this Windows and this
    /// processor, no add-ons and no firmware. Rows that look alike all stay: they can be parts of one driver, each for other IDs.
    /// </summary>
    public static IReadOnlyList<CatalogRow> ForPart(IEnumerable<CatalogRow> rows, int build, long maxBytes)
    {
        ArgumentNullException.ThrowIfNull(rows);
        return rows.Where(r => r.Classification.Contains("Driver", StringComparison.OrdinalIgnoreCase) && r.Bytes <= maxBytes
                               && !OtherArch().IsMatch(r.Title) && !NotADriver().IsMatch(r.Title)
                               && WindowsFit.MinBuild(r.Products) is { } min && min <= build)
            .DistinctBy(r => r.Id)
            .OrderByDescending(r => r.Date ?? DateTime.MinValue).ThenByDescending(r => WindowsFit.MinBuild(r.Products))
            .ToList();
    }

    /// <summary>
    /// Whether the update's page says that it is not for these IDs. Never on a guess: a page that lists nothing, or
    /// one part of a long list, does not say it.
    /// </summary>
    /// <param name="exact">True for a present device (its whole ID list is known); false for a bare VID/PID, which any longer form of it matches.</param>
    public static bool SaysNotFor(CatalogDetail? detail, IReadOnlyList<string> ids, bool exact)
    {
        ArgumentNullException.ThrowIfNull(ids);
        if (detail is null || detail.HardwareIds.Count == 0 || detail.OnePart) return false;
        var mine = ids.Select(i => i.Trim().ToUpperInvariant()).Where(i => i.Length > 0).ToHashSet(StringComparer.Ordinal);
        return !detail.HardwareIds.Any(h => mine.Contains(h) || !exact && mine.Any(m => h.StartsWith(m + "&", StringComparison.Ordinal)));
    }
}

using System.Text.RegularExpressions;

namespace Alyman.Core.Drivers;

/// <summary>One third-party driver package in the Windows driver store.</summary>
public sealed record DriverPackage(string Published, string Original, string Provider, string ClassName, string Version);

/// <summary>Reads <c>pnputil /enum-drivers</c> output on any Windows language.</summary>
public static partial class PnpUtil
{
    [GeneratedRegex(@"^oem\d+\.inf$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PublishedRx();

    [GeneratedRegex(@"\s(\d+\.\d+\.\d+(?:\.\d+)?)$", RegexOptions.CultureInvariant)]
    private static partial Regex VersionRx();

    /// <summary>
    /// pnputil prints the same fields in the same order on every Windows language
    /// (Published, Original, Provider, Class, ...). The labels are translated, so the
    /// fields are read by POSITION inside each block, never by label.
    /// </summary>
    public static IReadOnlyList<DriverPackage> ParseEnumDrivers(IEnumerable<string> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var list = new List<DriverPackage>();
        var vals = new List<string>();
        void Flush()
        {
            if (vals.Count >= 4)
            {
                string ver = string.Empty;
                foreach (var v in vals)
                {
                    var m = VersionRx().Match(v);
                    if (m.Success) ver = m.Groups[1].Value;
                }
                list.Add(new DriverPackage(vals[0], vals[1], vals[2], vals[3], ver));
            }
            vals.Clear();
        }
        foreach (var raw in lines)
        {
            if (raw is null) continue;
            int i = raw.IndexOf(':', StringComparison.Ordinal);
            if (i < 1) continue;
            string val = raw[(i + 1)..].Trim();
            bool start = PublishedRx().IsMatch(val);
            if (start) Flush();
            if (start || vals.Count > 0) vals.Add(val);
        }
        Flush();
        return list;
    }
}

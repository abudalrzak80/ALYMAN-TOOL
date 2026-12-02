using System.Globalization;
using System.Text.RegularExpressions;

namespace Alyman.Core.Drivers;

/// <summary>Names of driver backup folders: &lt;PC name&gt;_&lt;yyyy-MM-dd_HH-mm&gt;.</summary>
public static partial class DriverBackup
{
    [GeneratedRegex(@"^[A-Za-z0-9\-]{1,63}_\d{4}-\d{2}-\d{2}_\d{2}-\d{2}$", RegexOptions.CultureInvariant)]
    private static partial Regex NamePattern();

    [GeneratedRegex(@"[^A-Za-z0-9\-]", RegexOptions.CultureInvariant)]
    private static partial Regex Unsafe();

    public static string NewName(string machine, DateTime when)
    {
        string m = Unsafe().Replace(machine ?? string.Empty, "-");
        if (m.Length == 0) m = "PC";
        if (m.Length > 63) m = m[..63];
        return m + "_" + when.ToString("yyyy-MM-dd_HH-mm", CultureInfo.InvariantCulture);
    }

    /// <summary>True only for a name this app made: no path parts, so it cannot point outside the backup folder.</summary>
    public static bool IsValidName(string? name) => name is not null && NamePattern().IsMatch(name);
}

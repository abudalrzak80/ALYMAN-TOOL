using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Alyman.Core.Drivers;

namespace Alyman.Core.Phone;

/// <summary>
/// Google's Android SDK Platform-Tools (adb and fastboot), fetched by the program itself from Google's own SDK
/// repository the first time they are needed, so nothing has to be installed by hand. Only the stable channel is taken.
/// The archive's size and SHA-1 come from Google's repository list over HTTPS; the files are never kept in the
/// program's own repository (they are under Google's Android SDK terms).
/// </summary>
public static partial class PlatformTools
{
    public const string RepositoryUrl = GoogleUsbDriver.Base + "repository2-3.xml";
    public const string PackagePath = "platform-tools";
    public const long MaxBytes = 64L * 1024 * 1024;

    /// <summary>How often a newer stable version is looked for.</summary>
    public static readonly TimeSpan UpdateEvery = TimeSpan.FromDays(7);

    [GeneratedRegex(@"^platform-tools_r[0-9.]{1,20}-win(?:dows)?\.zip$", RegexOptions.CultureInvariant)]
    private static partial Regex ArchiveName();

    [GeneratedRegex(@"^[0-9a-fA-F]{40}$", RegexOptions.CultureInvariant)]
    private static partial Regex Sha1Hex();

    [GeneratedRegex(@"^\s*Pkg\.Revision\s*=\s*([0-9]+(?:\.[0-9]+){0,3})\s*$", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex PkgRevision();

    /// <summary>A stable Windows archive and its version.</summary>
    public sealed record Release(RepoArchive Archive, Version Version);

    /// <summary>The stable Windows archive of platform-tools in Google's repository list; null when it is not there or odd.</summary>
    public static Release? Parse(string xml)
    {
        ArgumentNullException.ThrowIfNull(xml);
        XDocument doc;
        try
        {
            using var reader = XmlReader.Create(new StringReader(xml), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            doc = XDocument.Load(reader);
        }
        catch (XmlException) { return null; }

        // the channel whose name is "stable" (channel-0 today); never beta, dev or canary
        string? stable = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "channel" && e.Value.Trim() == "stable")?.Attribute("id")?.Value;
        if (stable is null) return null;

        Release? best = null;
        foreach (var pkg in doc.Descendants().Where(e => e.Name.LocalName == "remotePackage" && (string?)e.Attribute("path") == PackagePath))
        {
            // a package without a channel is stable too, as in Google's own SDK manager
            string channel = pkg.Elements().FirstOrDefault(e => e.Name.LocalName == "channelRef")?.Attribute("ref")?.Value ?? stable;
            if (channel != stable) continue;
            var rev = pkg.Elements().FirstOrDefault(e => e.Name.LocalName == "revision");
            int Part(string n) => int.TryParse(rev?.Elements().FirstOrDefault(e => e.Name.LocalName == n)?.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var v) ? v : 0;
            var version = new Version(Part("major"), Part("minor"), Part("micro"));
            foreach (var archive in pkg.Descendants().Where(e => e.Name.LocalName == "archive"))
            {
                if (archive.Elements().FirstOrDefault(e => e.Name.LocalName == "host-os")?.Value.Trim() != "windows") continue;
                var complete = archive.Elements().FirstOrDefault(e => e.Name.LocalName == "complete");
                string? url = complete?.Elements().FirstOrDefault(e => e.Name.LocalName == "url")?.Value.Trim();
                string? sum = complete?.Elements().FirstOrDefault(e => e.Name.LocalName == "checksum")?.Value.Trim();
                string? size = complete?.Elements().FirstOrDefault(e => e.Name.LocalName == "size")?.Value.Trim();
                if (url is null || !ArchiveName().IsMatch(url) || sum is null || !Sha1Hex().IsMatch(sum)) continue;
                if (!long.TryParse(size, NumberStyles.None, CultureInfo.InvariantCulture, out long bytes) || bytes <= 0 || bytes > MaxBytes) continue;
                if (best is null || version > best.Version)
                    best = new Release(new RepoArchive(new Uri(GoogleUsbDriver.Base + url), Convert.FromHexString(sum), bytes, version.Major), version);
            }
        }
        return best;
    }

    /// <summary>The version in platform-tools\source.properties ("Pkg.Revision=37.0.3"); null when unknown.</summary>
    public static Version? InstalledVersion(string? sourceProperties)
    {
        var m = PkgRevision().Match(sourceProperties ?? string.Empty);
        string text = m.Success ? m.Groups[1].Value : string.Empty;
        if (!text.Contains('.', StringComparison.Ordinal)) text += ".0";      // "36": Version needs a minor part
        if (!m.Success || !Version.TryParse(text, out var v)) return null;
        return new Version(v.Major, Math.Max(v.Minor, 0), Math.Max(v.Build, 0));
    }

    /// <summary>True when the files every tool needs are in the folder.</summary>
    public static bool Complete(IEnumerable<string> fileNames)
    {
        ArgumentNullException.ThrowIfNull(fileNames);
        var have = fileNames.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return Needed.All(have.Contains);
    }

    /// <summary>adb, fastboot and the two DLLs adb needs on Windows.</summary>
    public static IReadOnlyList<string> Needed { get; } = ["adb.exe", "fastboot.exe", "AdbWinApi.dll", "AdbWinUsbApi.dll"];
}

using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Alyman.Core.Drivers;

/// <summary>One archive listed in Google's Android SDK repository: where it is, how big, and its SHA-1.</summary>
public sealed record RepoArchive(Uri Url, byte[] Sha1, long Size, int Revision);

/// <summary>
/// Google's own USB driver (ADB / Fastboot / Recovery), straight from Google's Android SDK repository: the second
/// official source after the Microsoft catalog. The archive's size and SHA-1 come from Google's repository list over
/// HTTPS, and the package's catalog must be signed by Google and trusted by Windows before anything is installed.
/// </summary>
public static partial class GoogleUsbDriver
{
    public const string Base = "https://dl.google.com/android/repository/";
    public const string RepositoryUrl = Base + "addon2-1.xml";
    public const string PackagePath = "extras;google;usb_driver";
    public const long MaxBytes = 64L * 1024 * 1024;

    [GeneratedRegex(@"^[A-Za-z0-9._-]{1,80}\.zip$", RegexOptions.CultureInvariant)]
    private static partial Regex ArchiveName();

    [GeneratedRegex(@"^[0-9a-fA-F]{40}$", RegexOptions.CultureInvariant)]
    private static partial Regex Sha1Hex();

    [GeneratedRegex(@"(^|,)\s*O=(""?)Google(?: LLC| Inc\.?|, Inc\.)\2\s*(,|$)", RegexOptions.CultureInvariant)]
    private static partial Regex GoogleOrg();

    /// <summary>The Windows archive of the USB driver package in the repository list; null when it is not there or malformed.</summary>
    public static RepoArchive? Parse(string xml)
    {
        ArgumentNullException.ThrowIfNull(xml);
        XDocument doc;
        try
        {
            using var reader = XmlReader.Create(new StringReader(xml), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            doc = XDocument.Load(reader);
        }
        catch (XmlException) { return null; }

        var pkg = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "remotePackage" && (string?)e.Attribute("path") == PackagePath);
        if (pkg is null) return null;
        int revision = int.TryParse(Child(pkg, "revision", "major"), NumberStyles.None, CultureInfo.InvariantCulture, out var r) ? r : 0;
        foreach (var archive in pkg.Descendants().Where(e => e.Name.LocalName == "archive"))
        {
            string? os = Child(archive, "host-os");
            if (os is not null && os != "windows") continue;
            var complete = archive.Elements().FirstOrDefault(e => e.Name.LocalName == "complete");
            if (complete is null) continue;
            string? url = Child(complete, "url"), sum = Child(complete, "checksum"), size = Child(complete, "size");
            if (url is null || !ArchiveName().IsMatch(url) || sum is null || !Sha1Hex().IsMatch(sum)) continue;
            if (!long.TryParse(size, NumberStyles.None, CultureInfo.InvariantCulture, out long bytes) || bytes <= 0 || bytes > MaxBytes) continue;
            return new RepoArchive(new Uri(Base + url), Convert.FromHexString(sum), bytes, revision);
        }
        return null;
    }

    private static string? Child(XElement e, params string[] path)
    {
        XElement? at = e;
        foreach (var name in path) at = at?.Elements().FirstOrDefault(x => x.Name.LocalName == name);
        return at?.Value.Trim();
    }

    /// <summary>Only Google's download host, over HTTPS on the default port.</summary>
    public static bool IsTrustedDownload(Uri? url) =>
        url is { Scheme: "https", IsDefaultPort: true, UserInfo.Length: 0 } && url.Host.Equals("dl.google.com", StringComparison.OrdinalIgnoreCase);

    /// <summary>The certificate subject belongs to Google (its own code-signing certificate).</summary>
    public static bool IsGoogleSigner(string? subject) => subject is not null && GoogleOrg().IsMatch(subject);

    /// <summary>The folder the package is kept in under Drivers\_Web, per revision.</summary>
    public static string FolderName(int revision) => "google-usb-driver-r" + revision.ToString(CultureInfo.InvariantCulture);
}

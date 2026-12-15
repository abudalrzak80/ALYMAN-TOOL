using System.Text.RegularExpressions;

namespace Alyman.Core.Drivers;

/// <summary>
/// A phone maker's own PC suite, downloaded from the maker's site only for the drivers inside it. The drivers are taken
/// out of the installer (nothing of the suite is installed) and every one must be WHQL-signed by Microsoft.
/// </summary>
/// <param name="Download">The maker's official download link; it redirects to the maker's file server.</param>
/// <param name="Hosts">The only hosts the download may come from (after every redirect).</param>
/// <param name="Signer">The organisation that signs the installer (Authenticode).</param>
/// <param name="Vid">The USB vendor ID the suite's drivers serve.</param>
/// <param name="Inner">For a .zip download: the installer inside it (a file name pattern); null when the download is the installer.</param>
/// <param name="DriverDir">The 64-bit driver folder inside the installer.</param>
public sealed record VendorSuite(string Key, string Name, Uri Download, IReadOnlyList<string> Hosts, string Signer, string Vid, string? Inner, string DriverDir)
{
    public string FolderName => Key + "-suite";
}

public static partial class VendorSuites
{
    /// <summary>A suite is a big installer, never more than this.</summary>
    public const long MaxBytes = 300L * 1024 * 1024;

    public static VendorSuite Huawei { get; } = new("huawei", "HUAWEI HiSuite",
        new Uri("https://consumer-tkb.huawei.com/weknow/servlet/download/public?contextNo=W00018218"),
        ["consumer-tkb.huawei.com", "consumer-tkbdownload.huawei.com"], "Huawei Technologies Co., Ltd.", "12D1", null, @"Driver\all\Driver\X64");

    public static VendorSuite Honor { get; } = new("honor", "HONOR Suite",
        new Uri("https://iknow.service.hihonor.com/weknow/servlet/download/public?contextNo=W00066136"),
        ["iknow.service.hihonor.com", "iknow-dl.service.hihonor.com"], "Honor Device Co., Ltd.", "339B", "HonorSuite_*.exe", @"driver\new\Driver\X64");

    public static IReadOnlyList<VendorSuite> All { get; } = [Huawei, Honor];

    [GeneratedRegex(@"VID_([0-9A-F]{4})", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex VidOf();

    /// <summary>The suite whose drivers serve this device, by the USB vendor ID of any of its IDs.</summary>
    public static VendorSuite? For(IEnumerable<string> ids)
    {
        ArgumentNullException.ThrowIfNull(ids);
        foreach (var id in ids)
            if (VidOf().Match(id ?? string.Empty) is { Success: true } m && All.FirstOrDefault(s => s.Vid.Equals(m.Groups[1].Value, StringComparison.OrdinalIgnoreCase)) is { } s)
                return s;
        return null;
    }

    /// <summary>HTTPS on the default port, one of the suite's own hosts exactly, no user info.</summary>
    public static bool IsTrustedDownload(VendorSuite suite, Uri? url) =>
        suite is not null && url is { IsAbsoluteUri: true } && url.Scheme == Uri.UriSchemeHttps && url.IsDefaultPort && url.UserInfo.Length == 0
        && suite.Hosts.Any(h => h.Equals(url.Host, StringComparison.OrdinalIgnoreCase));

    /// <summary>The installer's certificate subject names the maker as its organisation (O=) or common name (CN=).</summary>
    public static bool IsSigner(VendorSuite suite, string? subject)
    {
        if (suite is null || string.IsNullOrWhiteSpace(subject)) return false;
        string want = Regex.Escape(suite.Signer);
        return Regex.IsMatch(subject, @"(^|,)\s*(O|CN)=(""?)" + want + @"\3\s*(,|$)", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    }

    /// <summary>"HonorSuite_11.0.0.738_OVE.exe" for the pattern "HonorSuite_*.exe": one folder level at most, no way out of it.</summary>
    public static bool IsInner(VendorSuite suite, string entry)
    {
        if (suite?.Inner is null || string.IsNullOrEmpty(entry) || entry.Contains("..", StringComparison.Ordinal)) return false;
        string name = entry.Replace('\\', '/');
        if (name.Count(c => c == '/') > 1) return false;
        name = name[(name.LastIndexOf('/') + 1)..];
        string[] parts = suite.Inner.Split('*');
        return parts.Length == 2 && name.Length > parts[0].Length + parts[1].Length
            && name.StartsWith(parts[0], StringComparison.OrdinalIgnoreCase) && name.EndsWith(parts[1], StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>
/// 7-Zip, only to open the makers' installers (NSIS): taken from the official 7-Zip release and pinned by SHA-256, so a
/// changed file is refused. 7zr.exe opens the 7-Zip setup (a 7z archive) to get 7z.exe and 7z.dll, which read NSIS.
/// </summary>
public static class SevenZip
{
    public const string Version = "26.06";
    public static Uri Reader { get; } = new("https://github.com/ip7z/7zip/releases/download/26.06/7zr.exe");
    public const string ReaderSha256 = "E80DB2DAD715A6C5ADABE292D31ED54E11F4E9B99CA349827B50573B175891BC";
    public const long ReaderSize = 600064;
    public static Uri Setup { get; } = new("https://github.com/ip7z/7zip/releases/download/26.06/7z2606-x64.exe");
    public const string SetupSha256 = "9B697F65ECC2D9B0152F5EE96D72DDE522A7827690349D9307935DACF40F42EC";
    public const long SetupSize = 1659704;

    /// <summary>The two files taken out of <see cref="Setup"/>: a copy that no longer matches is never run.</summary>
    public const string ExeSha256 = "DC0493429FE28136FCB177A0E77C9875CBB3B0BFF5F2F8EEBA4DF302E98CEF76";
    public const string DllSha256 = "500DB9EB17F3C21B729BA41DD02ECFE1823DA05028C7E4BA129084CC74CC364E";
}

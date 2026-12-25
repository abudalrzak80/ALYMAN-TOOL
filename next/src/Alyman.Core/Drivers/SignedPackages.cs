using System.Text.RegularExpressions;

namespace Alyman.Core.Drivers;

/// <summary>One place a package can be downloaded from.</summary>
/// <param name="Size">Exact size in bytes; a file of any other size is refused.</param>
/// <param name="Sha256">The fingerprint of the exact file that was examined; anything else is refused.</param>
/// <param name="Dir">The driver folder inside the archive. Nothing outside it is taken out.</param>
public sealed record PackageSource(Uri Url, long Size, string Sha256, string Dir);

/// <summary>
/// A chip maker's driver that Microsoft signed (WHQL) but that is in no Microsoft library: the maker hands it out only
/// inside its flashing tools. Which site holds the copy does not matter for safety: the file must be the exact one that
/// was examined (SHA-256), only the driver files are taken out of it (never a program), and every driver must still
/// carry Microsoft's own signature on this PC, which Windows checks once more before it accepts it.
/// </summary>
/// <param name="Vid">The USB vendor ID its drivers serve.</param>
/// <param name="Drivers">The drivers kept, by file name without extension; any other in the archive is left there.</param>
public sealed record SignedPackage(string Key, string Name, string Vid, IReadOnlyList<string> Drivers, IReadOnlyList<PackageSource> Sources)
{
    /// <summary>The folder under Drivers\_Web that keeps what came from this source.</summary>
    public string FolderFor(PackageSource source) => Key + "-" + source.Sha256[..8].ToLowerInvariant();
}

public static partial class SignedPackages
{
    // sprdadb and rdavcom stay out: they also claim Google's and Linux' own numbers, and would take other brands' phones
    public static SignedPackage Unisoc { get; } = new("unisoc", "Unisoc / SPD", "1782", ["sprdvcom", "sprdvmdm"],
    [
        new(new Uri("https://drv.oemdrivers.com/phone-spd-usb-driver-spreadturm/SPD_Driver_R4.24.2705.zip"), 8_929_184,
            "68395B1DD1E96C8458606A29E222AD4905E3AD22D1085AB6BE42F867FBA5DB7C", "SPD_Driver_R4.24.2705/Drivers"),
        // the version before it, from another site: when the first is down
        new(new Uri("https://androiddatahost.com/wp-content/uploads/SPD_Driver_R4.20.4201.zip"), 22_659_714,
            "8DB534F1EF654BBC2C341D37360A8A8CF7504B41095AA13FAA44A02C40B0F6A4", "SPD_Driver_R4.20.4201/Win10/Drivers"),
    ]);

    public static SignedPackage Rockchip { get; } = new("rockchip", "Rockchip (Rockusb)", "2207", ["rockusb"],
    [
        new(new Uri("https://dl.khadas.com/products/edge2/tools/driver-assitant-v5.13.zip"), 9_775_583,
            "B2CABCE5AB23551D8649C1201EF741FD73C8326044B78EDAC5439F013F034FF9", "DriverAssitant_v5.13/Driver/x64/win10"),
    ]);

    public static IReadOnlyList<SignedPackage> All { get; } = [Unisoc, Rockchip];

    [GeneratedRegex(@"VID_([0-9A-F]{4})", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex VidOf();

    /// <summary>The package made for this device's chip, by the USB vendor ID of any of its IDs; null for every other device.</summary>
    public static SignedPackage? For(IEnumerable<string> ids)
    {
        ArgumentNullException.ThrowIfNull(ids);
        foreach (var id in ids)
            if (VidOf().Match(id ?? string.Empty) is { Success: true } m && All.FirstOrDefault(p => p.Vid.Equals(m.Groups[1].Value, StringComparison.OrdinalIgnoreCase)) is { } p)
                return p;
        return null;
    }

    private static readonly string[] Described = [".inf", ".cat"], Binaries = [".sys", ".dll"];

    /// <summary>
    /// Where an archive entry goes under the package's folder ("amd64\sprdvcom.sys"), or null when it stays in the
    /// archive: outside the driver folder, more than one folder deep, any way out of it, a driver that is not wanted, or
    /// not a driver file at all (a program is never taken out).
    /// </summary>
    public static string? Target(SignedPackage package, PackageSource source, string? entry)
    {
        ArgumentNullException.ThrowIfNull(package);
        ArgumentNullException.ThrowIfNull(source);
        string name = (entry ?? string.Empty).Replace('\\', '/');
        string dir = source.Dir + "/";
        if (!name.StartsWith(dir, StringComparison.OrdinalIgnoreCase)) return null;
        string rest = name[dir.Length..];
        var parts = rest.Split('/');
        if (parts.Length is 0 or > 2) return null;
        foreach (var p in parts)
            if (p.Length == 0 || p.Trim('.', ' ') != p || p.Any(c => char.IsControl(c) || "<>:\"|?*".Contains(c, StringComparison.Ordinal))) return null;
        string ext = Path.GetExtension(parts[^1]);
        bool wanted = Binaries.Contains(ext, StringComparer.OrdinalIgnoreCase)
            || (Described.Contains(ext, StringComparer.OrdinalIgnoreCase) && package.Drivers.Contains(Path.GetFileNameWithoutExtension(parts[^1]), StringComparer.OrdinalIgnoreCase));
        return wanted ? string.Join('\\', parts) : null;
    }
}

namespace Alyman.Core.Drivers;

public enum InstallMethod
{
    /// <summary>A winget package that carries the driver (Samsung, ADB, Huawei, Apple).</summary>
    Winget,
    /// <summary>INF files the technician unpacks into the station's Drivers\&lt;Folder&gt;; installed with pnputil.</summary>
    InfFolder,
    /// <summary>Installed together with the flashing tool that needs it; nothing to do here.</summary>
    WithTool,
}

/// <summary>How one driver family is installed.</summary>
/// <param name="Target">winget id, or the folder name under Drivers\.</param>
/// <param name="HelpUrl">https page where the INF package can be downloaded (InfFolder only).</param>
/// <param name="Program">For a Windows without winget: the program of ALYMAN's own catalogue that brings the driver; empty when one of its driver groups does.</param>
public sealed record DriverInstallPlan(string Key, InstallMethod Method, string Target, string Title, string HelpUrl, string Program = "")
{
    private static readonly Dictionary<string, DriverInstallPlan> Plans = new(StringComparer.OrdinalIgnoreCase)
    {
        ["samsung"] = new("samsung", InstallMethod.Winget, "Samsung.SmartSwitch", "Samsung Smart Switch + تعريف سامسونج", "", "smartswitch"),
        ["adb"] = new("adb", InstallMethod.Winget, "ClockworkMod.UniversalADBDriver", "Universal ADB Driver", ""),
        ["huawei"] = new("huawei", InstallMethod.Winget, "Huawei.HiSuite", "Huawei HiSuite + HDB", "", "hisuite"),
        ["apple"] = new("apple", InstallMethod.Winget, "Apple.AppleMobileDeviceSupport", "Apple Mobile Device Support", "", "itunes"),
        ["mtk"] = new("mtk", InstallMethod.InfFolder, "MediaTek", "تعريف MediaTek", "https://www.hovatek.com/forum/thread-16640.html"),
        ["qc"] = new("qc", InstallMethod.InfFolder, "Qualcomm", "تعريف Qualcomm", "https://www.hovatek.com/forum/thread-16965.html"),
        ["spd"] = new("spd", InstallMethod.InfFolder, "Unisoc-SPD", "تعريف Unisoc / SPD", "https://www.hovatek.com/forum/thread-16832.html"),
        ["libusb"] = new("libusb", InstallMethod.WithTool, "", "LibUSB", ""),
        ["usbdk"] = new("usbdk", InstallMethod.WithTool, "", "UsbDk", ""),
    };

    /// <summary>The plan for a family key from <see cref="DriverHealth"/>; null when it has none (e.g. mtp).</summary>
    public static DriverInstallPlan? For(string? key) => key is not null && Plans.TryGetValue(key, out var p) ? p : null;

    public static IReadOnlyCollection<string> Keys => Plans.Keys;
}

public enum InstallOutcome { Installed, AlreadyInstalled, Failed }

/// <summary>Reads the exit codes of the installers.</summary>
public static class InstallResult
{
    // winget: APPINSTALLER_CLI_ERROR_UPDATE_NOT_APPLICABLE and _PACKAGE_ALREADY_INSTALLED
    private const int WingetNoUpdate = unchecked((int)0x8A15002B);
    private const int WingetAlready = unchecked((int)0x8A150061);

    public static InstallOutcome Winget(int exitCode, IEnumerable<string> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        if (exitCode == 0) return InstallOutcome.Installed;
        if (exitCode is WingetNoUpdate or WingetAlready) return InstallOutcome.AlreadyInstalled;
        string all = string.Join(' ', lines);
        foreach (var s in new[] { "already installed", "existing package", "No newer package", "No available upgrade" })
            if (all.Contains(s, StringComparison.OrdinalIgnoreCase)) return InstallOutcome.AlreadyInstalled;
        return InstallOutcome.Failed;
    }

    /// <summary>
    /// pnputil /add-driver /install: 0 = done, 3010 = done but restart needed,
    /// 259 = added to the store but no matching device is plugged in now (still a success).
    /// </summary>
    public static bool PnpAddOk(int exitCode) => exitCode is 0 or 259 or 3010;

    public static bool PnpNeedsRestart(int exitCode) => exitCode == 3010;
}

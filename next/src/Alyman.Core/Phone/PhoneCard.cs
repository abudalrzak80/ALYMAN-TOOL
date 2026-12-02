using Alyman.Core.Devices;

namespace Alyman.Core.Phone;

public enum BootloaderLock
{
    Unknown,
    Locked,
    Unlocked,
}

/// <summary>Everything the device card shows about an Android phone read over ADB.</summary>
public sealed record PhoneCard(
    string Serial,
    string Brand,
    string Model,
    string MarketName,
    string Device,
    string Android,
    string Sdk,
    string Build,
    string SecurityPatch,
    string Platform,
    string Chip,
    ChipVendor Vendor,
    string Region,
    string Fingerprint,
    BootloaderLock Lock,
    string Imei,
    bool ImeiValid,
    bool? Rooted,
    int? BatteryPercent)
{
    public string Name => (Brand + " " + Model).Trim();

    /// <summary>Builds the card from <c>getprop</c>, plus the optional extra reads.</summary>
    public static PhoneCard FromProps(string serial, IReadOnlyDictionary<string, string> p, string imei = "", bool? rooted = null, int? battery = null)
    {
        ArgumentNullException.ThrowIfNull(p);
        string P(params string[] keys)
        {
            foreach (var k in keys)
                if (p.TryGetValue(k, out var v) && !string.IsNullOrWhiteSpace(v)) return v.Trim();
            return string.Empty;
        }
        string flashLocked = P("ro.boot.flash.locked");
        string vbs = P("ro.boot.verifiedbootstate").ToLowerInvariant();
        var lockState = flashLocked == "0" || vbs is "orange" or "red" ? BootloaderLock.Unlocked
                      : flashLocked == "1" || vbs == "green" ? BootloaderLock.Locked
                      : BootloaderLock.Unknown;
        string platform = P("ro.board.platform", "ro.hardware");
        string chip = P("ro.soc.model");
        if (string.IsNullOrEmpty(imei)) imei = Phone.Imei.FromProps(p);
        return new PhoneCard(
            Serial: serial,
            Brand: P("ro.product.brand", "ro.product.manufacturer"),
            Model: P("ro.product.model"),
            MarketName: P("ro.product.marketname", "ro.product.vendor.marketname"),
            Device: P("ro.product.device"),
            Android: P("ro.build.version.release"),
            Sdk: P("ro.build.version.sdk"),
            Build: P("ro.build.display.id", "ro.build.id"),
            SecurityPatch: P("ro.build.version.security_patch"),
            Platform: platform,
            Chip: chip,
            Vendor: ChipPlatform.Detect(platform, chip),
            Region: P("ro.miui.region", "ro.csc.sales_code", "ro.boot.sales_code", "persist.omc.sales_code", "ro.oem.key1"),
            Fingerprint: P("ro.build.fingerprint"),
            Lock: lockState,
            Imei: imei,
            ImeiValid: Phone.Imei.IsValid(imei),
            Rooted: rooted,
            BatteryPercent: battery);
    }

    /// <summary>Battery level from <c>dumpsys battery</c>.</summary>
    public static int? ParseBattery(IEnumerable<string> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        foreach (var l in lines)
        {
            var t = l?.Trim() ?? string.Empty;
            if (t.StartsWith("level:", StringComparison.OrdinalIgnoreCase)
                && int.TryParse(t[6..].Trim(), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int v)
                && v is >= 0 and <= 100)
                return v;
        }
        return null;
    }
}

/// <summary>What fastboot tells about a phone in bootloader mode.</summary>
public sealed record FastbootCard(string Serial, string Product, BootloaderLock Lock, string Slot, string AntiRollback, string Secure)
{
    public static FastbootCard FromVars(string serial, IReadOnlyDictionary<string, string> v)
    {
        ArgumentNullException.ThrowIfNull(v);
        string G(string k) => v.TryGetValue(k, out var s) ? s : string.Empty;
        var unlocked = G("unlocked").ToLowerInvariant();
        var lockState = unlocked is "yes" or "true" ? BootloaderLock.Unlocked : unlocked is "no" or "false" ? BootloaderLock.Locked : BootloaderLock.Unknown;
        return new FastbootCard(serial.Length > 0 ? serial : G("serialno"), G("product"), lockState, G("current-slot"), G("anti"), G("secure"));
    }
}

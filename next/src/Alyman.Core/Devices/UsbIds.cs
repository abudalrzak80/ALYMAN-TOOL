using System.Globalization;

namespace Alyman.Core.Devices;

/// <summary>Who made a USB device, and what it is, by its VID/PID (from the usb.ids list, embedded; works offline).</summary>
public sealed class UsbIds
{
    private readonly Dictionary<ushort, string> _vendors = [];
    private readonly Dictionary<uint, string> _devices = [];

    private static readonly Lazy<UsbIds> Embedded = new(() =>
    {
        using var s = typeof(UsbIds).Assembly.GetManifestResourceStream("Alyman.usb.ids");
        return s is null ? new UsbIds() : Parse(new StreamReader(s));
    });

    /// <summary>The list shipped inside the tool.</summary>
    public static UsbIds Default => Embedded.Value;

    public int VendorCount => _vendors.Count;

    /// <summary>Reads the usb.ids format: "vvvv  Vendor" lines, each followed by "\tpppp  Device" lines.</summary>
    public static UsbIds Parse(TextReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var ids = new UsbIds();
        ushort? vendor = null;
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            if (line.Length < 7 || line[0] == '#') continue;
            bool device = line[0] == '\t';
            if (device && line.Length > 1 && line[1] == '\t') continue;   // interfaces: not needed
            string body = device ? line[1..] : line;
            if (body.Length < 7 || body[4] != ' ' || body[5] != ' ') { if (!device) vendor = null; continue; }
            if (!ushort.TryParse(body.AsSpan(0, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var id)) { if (!device) vendor = null; continue; }
            string name = body[6..].Trim();
            if (!device) { vendor = id; ids._vendors[id] = name; }
            else if (vendor is { } v) ids._devices[((uint)v << 16) | id] = name;
        }
        return ids;
    }

    public string? Vendor(ushort vid) => _vendors.TryGetValue(vid, out var n) ? n : null;

    public string? Device(ushort vid, ushort pid) => _devices.TryGetValue(((uint)vid << 16) | pid, out var n) ? n : null;

    /// <summary>"MediaTek Inc. · MT65xx Preloader" for an instance or hardware ID with VID/PID; null when the vendor is unknown.</summary>
    public string? Describe(string? id)
    {
        if (UsbId.TryParse(id) is not { } u) return null;
        string? v = Vendor(u.Vid);
        if (v is null) return null;
        string? d = u.Pid is { } p ? Device(u.Vid, p) : null;
        return d is null ? v : v + " · " + d;
    }
}

using System.Globalization;
using System.Management;
using System.Security;
using Alyman.Core.Pc;
using Microsoft.Win32;

namespace Alyman.Windows;

/// <summary>Reads this PC's hardware and Device Manager problems through WMI. Read-only.</summary>
public static class PcInfo
{
    /// <summary>What Windows wrote down about this PC when it started, or empty.</summary>
    private static string Noted(string key, string name)
    {
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\" + key);
            return k?.GetValue(name)?.ToString()?.Trim() ?? string.Empty;
        }
        catch (Exception e) when (e is SecurityException or IOException or UnauthorizedAccessException) { return string.Empty; }
    }

    /// <summary>The processor's name. Asked over WMI only where Windows did not write it down: WMI measures its load first, a second long.</summary>
    internal static string Processor() => Noted(@"CentralProcessor\0", "ProcessorNameString") is { Length: > 0 } name ? name : One("Win32_Processor", "Name");

    private static string One(string kind, string what) =>
        Query("SELECT " + what + " FROM " + kind).Select(o => S(o, what)).FirstOrDefault(v => v.Length > 0) ?? string.Empty;

    public static HardwareInfo Read()
    {
        string vendor = "", board = "", bios = "", cpu = "", os = "";
        double ram = 0;
        bool battery = false;
        IReadOnlyList<GpuInfo> gpus = [];
        IReadOnlyList<DiskInfo> disks = [];
        // every question waits for Windows on its own: asked together, only the longest one counts
        Parallel.Invoke(
            () =>
            {
                (vendor, board, bios, cpu) = (Noted("BIOS", "BaseBoardManufacturer"), Noted("BIOS", "BaseBoardProduct"), Noted("BIOS", "BIOSVersion"), Processor());
                if (vendor.Length == 0) vendor = One("Win32_BaseBoard", "Manufacturer");
                if (board.Length == 0) board = One("Win32_BaseBoard", "Product");
                if (bios.Length == 0) bios = One("Win32_BIOS", "SMBIOSBIOSVersion");
            },
            () =>
            {
                foreach (var o in Query("SELECT TotalPhysicalMemory FROM Win32_ComputerSystem"))
                    if (o["TotalPhysicalMemory"] is ulong b) ram = Math.Round(b / 1073741824.0, 1);
            },
            () => { foreach (var o in Query("SELECT Caption, BuildNumber FROM Win32_OperatingSystem")) os = (S(o, "Caption") + " (build " + S(o, "BuildNumber") + ")").Trim(); },
            () => gpus = Query("SELECT Name, DriverVersion FROM Win32_VideoController").Select(o => new GpuInfo(S(o, "Name"), S(o, "DriverVersion"))).ToList(),
            () => battery = Query("SELECT DeviceID FROM Win32_Battery").Count > 0,
            () => disks = Disks());
        return new HardwareInfo(Environment.MachineName, os, vendor, board, bios, cpu, ram, gpus, disks, battery);
    }

    /// <summary>Physical disks with SMART-like counters (temperature, wear, hours) where Windows has them.</summary>
    public static IReadOnlyList<DiskInfo> Disks()
    {
        const string ns = @"root\Microsoft\Windows\Storage";
        var counters = new Dictionary<string, ManagementBaseObject>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in Query("SELECT DeviceId, Temperature, Wear, PowerOnHours FROM MSFT_StorageReliabilityCounter", ns))
            counters[S(c, "DeviceId")] = c;
        var list = new List<DiskInfo>();
        foreach (var d in Query("SELECT DeviceId, FriendlyName, MediaType, Size, HealthStatus FROM MSFT_PhysicalDisk", ns))
        {
            string media = Convert.ToInt32(d["MediaType"] ?? 0, CultureInfo.InvariantCulture) switch { 3 => "HDD", 4 => "SSD", 5 => "SCM", _ => "" };
            string health = Convert.ToInt32(d["HealthStatus"] ?? 5, CultureInfo.InvariantCulture) switch { 0 => "Healthy", 1 => "Warning", 2 => "Unhealthy", _ => "" };
            long size = d["Size"] is ulong sz ? (long)sz : 0;
            int? temp = null, wear = null; long? hours = null;
            if (counters.TryGetValue(S(d, "DeviceId"), out var c))
            {
                temp = N(c["Temperature"]) is { } t && t > 0 ? (int)t : null;
                wear = N(c["Wear"]) is { } w ? (int)w : null;
                hours = N(c["PowerOnHours"]) is { } h && h > 0 ? h : null;
            }
            list.Add(new DiskInfo(S(d, "FriendlyName"), media, size, health, temp, wear, hours));
        }
        return list;
    }

    /// <summary>Every device with a yellow mark, explained; unplugged ghosts (code 45) are left out.</summary>
    public static IReadOnlyList<DeviceProblem> Problems()
    {
        var bad = new List<DeviceProblem>();
        var working = new List<string>();
        foreach (string id in DeviceProps.PresentIds())
        {
            if (DeviceProps.Look(id) is not { } d) continue;
            if (d.Code == 0) { working.Add(id); continue; }
            var p = DeviceProblem.From(d.Name, id, d.Code) with { Phone = UsbScanner.PhoneOf(id) };
            if (p.IsReal) bad.Add(p);
        }
        if (bad.Count == 0) return bad;
        var rows = bad.Select(p => p with { Minor = MinorOf(p.InstanceId, p.Name, p.Code, DeviceProps.CompatibleIds(p.InstanceId), working) }).ToList();
        // a refused driver: which one, by name and file, and why on this PC. A driver the policy stops may show as "did not load" too
        bool policy = DriverPolicyStore.Build() >= Alyman.Core.Drivers.DriverPolicy.FirstBuild;
        bool Refused(DeviceProblem p) => p.Minor is null && (p.Code is 48 or 52 || policy && p.Code is 10 or 31 or 37 or 39);
        if (rows.Any(Refused))
        {
            var win = WindowsReadiness.Read();
            rows = rows.Select(p => Refused(p) ? p with { Blocked = BlockedFor(p, win) } : p).ToList();
        }
        return rows;
    }

    private static BlockedAdvice? BlockedFor(DeviceProblem p, WindowsFacts win)
    {
        var b = DeviceProps.Binding(p.InstanceId, p.Code);
        string file = DeviceProps.ServiceFile(DeviceProps.Service(p.InstanceId));
        return BlockedDriver.Explain(new BlockedFacts(p.Code, b?.Description ?? p.Name, b?.Provider ?? string.Empty, b?.Version ?? string.Empty,
            b?.Inf ?? string.Empty, file, win.MemoryIntegrity, win.VulnerableDriverBlocklist, win.SecureBoot, DriverPolicyStore.Stopped(file)));
    }

    /// <summary>Why this device's mark does not matter, or null (it is a real problem). See <see cref="DeviceProblem.Triage"/>.</summary>
    public static string? MinorFor(string instanceId, string name, IReadOnlyList<string> ids) =>
        MinorOf(instanceId, name, DeviceProps.Look(instanceId)?.Code ?? 0, ids, DeviceProps.PresentIds().Where(id => DeviceProps.Look(id) is { Code: 0 }).ToList());

    private static readonly Guid KeyboardClass = new("4d36e96b-e325-11ce-bfc1-08002be10318");
    private static readonly Guid MouseClass = new("4d36e96f-e325-11ce-bfc1-08002be10318");

    private static string? MinorOf(string instanceId, string name, int code, IReadOnlyList<string> ids, List<string> working)
    {
        if (DeviceProblem.Triage(instanceId, name, ids, working) is { } minor) return minor;
        // asked first as if all else fits: the rest is read only for a PS/2 port
        if (DeviceProblem.EmptyPs2(instanceId, code, otherKeyboard: true, otherMouse: true, laptop: false) is null) return null;
        bool Has(Guid kind) => working.Any(id => Guid.TryParse(DeviceProps.Part(id)?.ClassGuid, out var g) && g == kind);
        return DeviceProblem.EmptyPs2(instanceId, code, Has(KeyboardClass), Has(MouseClass), IsLaptop());
    }

    /// <summary>Windows calls it mobile, or it has a battery.</summary>
    private static bool IsLaptop() =>
        Query("SELECT PCSystemType FROM Win32_ComputerSystem").Any(o => N(o["PCSystemType"]) == 2)
        || Query("SELECT DeviceID FROM Win32_Battery").Count > 0;

    internal static List<ManagementBaseObject> Query(string wql, string ns = @"root\cimv2")
    {
        var list = new List<ManagementBaseObject>();
        try
        {
            using var s = new ManagementObjectSearcher(ns, wql);
            using var all = s.Get();
            foreach (ManagementBaseObject o in all) list.Add(o);
        }
        catch (ManagementException) { }               // class missing on this Windows: leave it empty
        catch (System.Runtime.InteropServices.COMException) { }
        catch (UnauthorizedAccessException) { }
        return list;
    }

    internal static string S(ManagementBaseObject o, string p) => (o[p]?.ToString() ?? string.Empty).Trim();

    private static long? N(object? v) => v switch
    {
        null => null,
        byte b => b, ushort us => us, uint ui => ui, ulong ul => (long)ul, int i => i, long l => l,
        _ => long.TryParse(v.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var x) ? x : null,
    };
}

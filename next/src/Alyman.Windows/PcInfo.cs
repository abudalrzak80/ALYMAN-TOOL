using System.Globalization;
using System.Management;
using Alyman.Core.Pc;

namespace Alyman.Windows;

/// <summary>Reads this PC's hardware and Device Manager problems through WMI. Read-only.</summary>
public static class PcInfo
{
    public static HardwareInfo Read()
    {
        string vendor = "", board = "", bios = "", cpu = "", os = "";
        double ram = 0;
        foreach (var o in Query("SELECT Manufacturer, Product FROM Win32_BaseBoard")) { vendor = S(o, "Manufacturer"); board = S(o, "Product"); }
        foreach (var o in Query("SELECT SMBIOSBIOSVersion FROM Win32_BIOS")) bios = S(o, "SMBIOSBIOSVersion");
        foreach (var o in Query("SELECT Name FROM Win32_Processor")) { if (cpu.Length == 0) cpu = S(o, "Name"); }
        foreach (var o in Query("SELECT TotalPhysicalMemory FROM Win32_ComputerSystem"))
            if (o["TotalPhysicalMemory"] is ulong b) ram = Math.Round(b / 1073741824.0, 1);
        foreach (var o in Query("SELECT Caption, BuildNumber FROM Win32_OperatingSystem")) os = (S(o, "Caption") + " (build " + S(o, "BuildNumber") + ")").Trim();
        var gpus = Query("SELECT Name, DriverVersion FROM Win32_VideoController").Select(o => new GpuInfo(S(o, "Name"), S(o, "DriverVersion"))).ToList();
        bool battery = Query("SELECT DeviceID FROM Win32_Battery").Count > 0;
        return new HardwareInfo(Environment.MachineName, os, vendor, board, bios, cpu, ram, gpus, Disks(), battery);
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
        var bad = Query("SELECT Name, DeviceID, ConfigManagerErrorCode FROM Win32_PnPEntity WHERE ConfigManagerErrorCode <> 0")
            .Select(o => DeviceProblem.From(S(o, "Name"), S(o, "DeviceID"), o["ConfigManagerErrorCode"] is uint u ? (int)u : 0))
            .Where(p => p.IsReal)
            .ToList();
        if (bad.Count == 0) return bad;
        // asked apart, so the list itself never depends on them: what each broken device is, and what works now
        var compat = Query("SELECT DeviceID, CompatibleID FROM Win32_PnPEntity WHERE ConfigManagerErrorCode <> 0")
            .GroupBy(o => S(o, "DeviceID"), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First()["CompatibleID"] as string[] ?? [], StringComparer.OrdinalIgnoreCase);
        var working = Query("SELECT DeviceID FROM Win32_PnPEntity WHERE ConfigManagerErrorCode = 0").Select(o => S(o, "DeviceID")).ToList();
        var rows = bad.Select(p => p with { Minor = DeviceProblem.Triage(p.InstanceId, p.Name, compat.GetValueOrDefault(p.InstanceId, []), working) }).ToList();
        // a refused driver (48, 52): which one, by name and file, and why on this PC
        if (rows.Any(p => p.Code is 48 or 52 && p.Minor is null))
        {
            var win = WindowsReadiness.Read();
            rows = rows.Select(p => p.Code is 48 or 52 && p.Minor is null ? p with { Blocked = BlockedFor(p, win) } : p).ToList();
        }
        return rows;
    }

    private static BlockedAdvice? BlockedFor(DeviceProblem p, WindowsFacts win)
    {
        var b = DeviceProps.Binding(p.InstanceId, p.Code);
        string file = DeviceProps.ServiceFile(DeviceProps.Service(p.InstanceId));
        return BlockedDriver.Explain(new BlockedFacts(p.Code, b?.Description ?? p.Name, b?.Provider ?? string.Empty, b?.Version ?? string.Empty,
            b?.Inf ?? string.Empty, file, win.MemoryIntegrity, win.VulnerableDriverBlocklist, win.SecureBoot));
    }

    /// <summary>Why this device's mark does not matter, or null (it is a real problem). See <see cref="DeviceProblem.Triage"/>.</summary>
    public static string? MinorFor(string instanceId, string name, IReadOnlyList<string> ids) =>
        DeviceProblem.Triage(instanceId, name, ids, Query("SELECT DeviceID FROM Win32_PnPEntity WHERE ConfigManagerErrorCode = 0").Select(o => S(o, "DeviceID")).ToList());

    private static List<ManagementBaseObject> Query(string wql, string ns = @"root\cimv2")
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

    private static string S(ManagementBaseObject o, string p) => (o[p]?.ToString() ?? string.Empty).Trim();

    private static long? N(object? v) => v switch
    {
        null => null,
        byte b => b, ushort us => us, uint ui => ui, ulong ul => (long)ul, int i => i, long l => l,
        _ => long.TryParse(v.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var x) ? x : null,
    };
}

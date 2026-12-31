using System.Globalization;
using System.Reflection;
using System.Security;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Alyman.Core;
using Alyman.Core.Devices;
using Alyman.Core.Drivers;
using Alyman.Core.Pc;
using Alyman.Core.Programs;
using Microsoft.Win32;

namespace Alyman.Windows;

/// <summary>
/// Moves the shop to a new PC (or back after a format). On the old PC: one folder on a USB drive that is a whole
/// station (the tool, the vault, Drivers, Tools, reports, a copy of every driver, the list of programs). On the new
/// PC: run the tool from that folder and one job puts it all back.
/// </summary>
public static partial class ShopKitStore
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private static readonly UTF8Encoding Utf8Bom = new(encoderShouldEmitUTF8Identifier: true);

    public static string ManifestPath(string stationRoot) => Path.Combine(stationRoot, ShopKit.ManifestName);

    /// <summary>The kit this station was made from, or null (not a kit, or kit.json unreadable).</summary>
    public static KitManifest? Read(string stationRoot)
    {
        string path = ManifestPath(stationRoot);
        if (!File.Exists(path)) return null;
        try
        {
            if (JsonSerializer.Deserialize<KitManifest>(File.ReadAllText(path), Json) is not { } k) return null;
            // written by us, but a file on a USB stick can be edited: nothing in it may be null below
            return k with
            {
                Machine = k.Machine ?? string.Empty,
                Source = k.Source ?? string.Empty,
                Windows = k.Windows ?? string.Empty,
                AppVersion = k.AppVersion ?? string.Empty,
                DriverBackup = k.DriverBackup ?? string.Empty,
                Personal = (k.Personal ?? []).Where(f => f is not null && KitRules.IsInside(f.Folder) && f.Folder.StartsWith(KitRules.FilesFolder + "\\", StringComparison.OrdinalIgnoreCase))
                    .Select(f => f with { Kind = f.Kind ?? string.Empty, Name = f.Name ?? string.Empty, User = f.User ?? string.Empty }).ToList(),
                Apps = (k.Apps ?? []).Where(a => a is not null && !string.IsNullOrWhiteSpace(a.Name))
                    .Select(a => a with { Version = a.Version ?? string.Empty, Publisher = a.Publisher ?? string.Empty }).ToList(),
            };
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException or NotSupportedException) { return null; }
    }

    /// <summary>This Windows on this PC: the machine name and a fingerprint of the Windows install.</summary>
    public static string Here()
    {
        string guid = string.Empty;
        try
        {
            using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var k = hklm.OpenSubKey(@"SOFTWARE\Microsoft\Cryptography");
            guid = k?.GetValue("MachineGuid") as string ?? string.Empty;
        }
        catch (Exception e) when (e is SecurityException or IOException or UnauthorizedAccessException) { }
        // only a short hash of the install id goes into the kit, never the id itself
        string install = guid.Length == 0 ? string.Empty : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(guid)))[..12];
        return ShopKit.Here(Environment.MachineName, install);
    }

    private static string RestoredPath(string stationRoot) => Path.Combine(stationRoot, ShopKit.RestoredName);

    private static List<string> RestoredOn(string stationRoot)
    {
        try { return File.Exists(RestoredPath(stationRoot)) ? File.ReadAllLines(RestoredPath(stationRoot)).ToList() : []; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    public static bool NeedsRestore(string stationRoot, KitManifest? kit) => ShopKit.NeedsRestore(kit, RestoredOn(stationRoot), Here());

    /// <summary>Drives the kit can go to: USB sticks and disks that are ready. Never the Windows drive: a format wipes it.</summary>
    public static IReadOnlyList<KitTarget> Targets()
    {
        string sys = (Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\").ToUpperInvariant();
        var list = new List<KitTarget>();
        foreach (var d in DriveInfo.GetDrives())
        {
            try
            {
                if (!d.IsReady || d.DriveType is not (DriveType.Removable or DriveType.Fixed)) continue;
                string root = d.RootDirectory.FullName.ToUpperInvariant();
                if (!ShopKit.IsDriveRoot(root) || root.Equals(sys, StringComparison.Ordinal)) continue;
                list.Add(new KitTarget(root, d.VolumeLabel, d.DriveType == DriveType.Removable ? "usb" : "disk", d.AvailableFreeSpace, d.DriveFormat));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or SecurityException) { }
        }
        return list;
    }

    /// <summary>The same drives, each told apart when it is a part of the very disk this Windows is on, or the one <paramref name="stationRoot"/> is on.</summary>
    public static IReadOnlyList<KitTarget> KitTargets(string? stationRoot = null)
    {
        static bool On(PlanDisk d, string root) => d.Partitions.Any(p => p.Letter.Length > 0 && root.StartsWith(p.Letter, StringComparison.OrdinalIgnoreCase));
        string station = stationRoot is null ? string.Empty : Path.GetPathRoot(Path.GetFullPath(stationRoot)) ?? string.Empty;
        var disks = FormatCheck.Disks().Where(d => d.HasWindows || station.Length > 0 && On(d, station)).ToList();
        return Targets().Select(t => t with { SameDisk = t.Root.Equals(station, StringComparison.OrdinalIgnoreCase) || disks.Any(d => On(d, t.Root)) }).ToList();
    }

    /// <summary>What the kit takes besides the technician's own folders: the station, the tool, and room for the export of every driver.</summary>
    public static long Need(string stationRoot)
    {
        long sum = Station(stationRoot, CancellationToken.None).Sum(p => p.Look.Bytes + p.Look.Files.Count * PerFile);
        if (Environment.ProcessPath is { } exe && File.Exists(exe)) sum += new FileInfo(exe).Length;
        return sum + DriversNeed(stationRoot);
    }

    private static long DriversNeed(string stationRoot) => ShopKit.DriversEstimate(DriverBackupStore.List(stationRoot).Select(b => b.Bytes));

    /// <summary>Installed programs, as "Apps" in Settings lists them (no system parts, no updates).</summary>
    public static IReadOnlyList<InstalledApp> Apps() => ShopKit.Sort(Listed(hidden: false));

    /// <summary>Where a program writes its own site.</summary>
    private static readonly string[] SiteNames = ["URLInfoAbout", "HelpLink", "URLUpdateInfo"];

    /// <summary>What Windows' list of installed programs holds.</summary>
    /// <param name="hidden">Also the parts it does not show: a runtime another program brought along is one of these.</param>
    internal static List<InstalledApp> Listed(bool hidden)
    {
        var list = new List<InstalledApp>();
        void Scan(RegistryHive hive, RegistryView view)
        {
            try
            {
                using var root = RegistryKey.OpenBaseKey(hive, view);
                using var un = root.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall");
                if (un is null) return;
                foreach (var n in un.GetSubKeyNames())
                {
                    using var k = un.OpenSubKey(n);
                    if (k?.GetValue("DisplayName") is not string name || string.IsNullOrWhiteSpace(name)) continue;
                    if (!hidden && k.GetValue("SystemComponent") is int sc && sc == 1) continue;
                    if (k.GetValue("ParentKeyName") is string) continue;
                    if (k.GetValue("ReleaseType") is string rt && (rt.Contains("Update", StringComparison.OrdinalIgnoreCase) || rt.Equals("Hotfix", StringComparison.OrdinalIgnoreCase))) continue;
                    list.Add(new InstalledApp(name.Trim(), (k.GetValue("DisplayVersion") as string ?? string.Empty).Trim(), (k.GetValue("Publisher") as string ?? string.Empty).Trim(),
                        SiteNames.Select(v => ShopPrograms.Site(k.GetValue(v) as string)).FirstOrDefault(v => v.Length > 0) ?? string.Empty));
                }
            }
            catch (Exception e) when (e is SecurityException or IOException or UnauthorizedAccessException) { }
        }
        Scan(RegistryHive.LocalMachine, RegistryView.Registry64);
        Scan(RegistryHive.LocalMachine, RegistryView.Registry32);
        Scan(RegistryHive.CurrentUser, RegistryView.Default);
        return list;
    }

    internal static string WindowsName()
    {
        int build = Environment.OSVersion.Version.Build;
        string display = string.Empty;
        try
        {
            using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var k = hklm.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
            display = k?.GetValue("DisplayVersion") as string ?? string.Empty;
        }
        catch (Exception e) when (e is SecurityException or IOException or UnauthorizedAccessException) { }
        return (build >= 22000 ? "Windows 11" : "Windows 10") + (display.Length > 0 ? " " + display : string.Empty)
            + " (build " + build.ToString(CultureInfo.InvariantCulture) + ")";
    }

    internal static string AppVersion() => Assembly.GetEntryAssembly()?.GetName().Version?.ToString(3) ?? string.Empty;

    private static string N(int n) => n.ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// A virus on this PC would travel on the USB drive to the next one: nothing is written there until Defender says
    /// this PC is clean. Says why and what to do when it is not.
    /// </summary>
    internal static async Task<bool> CleanAsync(string what, string why, IJobLog log, CancellationToken ct)
    {
        var infected = await Task.Run(DefenderReader.ActiveInfections, ct).ConfigureAwait(false);
        if (infected.Count == 0) return true;
        log.Write(LogKind.Bad, "ما رح اعمل " + what + ": في فيروس حقيقي لسّا على هالكمبيوتر، " + why);
        foreach (var t in infected)
        {
            log.Write(LogKind.Bad, "  " + t.Latest.Name + "  (" + t.Latest.Status + ")" + (t.Latest.Active ? "  · Defender بيعتبره نشط" : string.Empty));
            foreach (var f in t.Unresolved.Take(10)) log.Write(LogKind.Warn, "    لسّا موجود وما انتظّف: " + f);
        }
        log.Write(LogKind.Note, "نضّف الكمبيوتر أول: «أمان ويندوز ← خيارات الفحص ← Microsoft Defender Offline»، بعدين فحص كامل. وبعدها جرّب " + what + " من جديد");
        return false;
    }
}

using System.Globalization;
using System.Runtime.InteropServices;
using System.Security;
using System.Text.RegularExpressions;
using Alyman.Core.Drivers;
using Alyman.Core.Pc;
using Microsoft.Win32;

namespace Alyman.Windows;

/// <summary>Reads what <see cref="FormatPlan"/> asks about this PC, and what of the technician's lies on the Windows drive. Changes nothing.</summary>
public static partial class FormatCheck
{
    private const string Storage = @"root\Microsoft\Windows\Storage";

    /// <summary>What the last look found, by its number: the page only ever names a number.</summary>
    private static IReadOnlyList<WipedItem> _last = [];

    public static IReadOnlyList<WipedItem> Last => Volatile.Read(ref _last);

    /// <summary>Drive of this Windows, "C:\".</summary>
    internal static string SystemRoot => (Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\").ToUpperInvariant();

    [GeneratedRegex(@",\s*(?<c>[A-Z0-9_:]+) channel", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ChannelName();

    [GeneratedRegex(@"^\[[\d.]+\]\s*", RegexOptions.CultureInvariant)]
    private static partial Regex KeyFormat();

    public static FormatFacts Read()
    {
        var win = WindowsReadiness.Read();
        string channel = string.Empty, board = string.Empty, storage = string.Empty;
        bool active = false;
        double ram = 0;
        int? tpm = null;
        IReadOnlyList<string> locked = [];
        IReadOnlyList<PlanDisk> disks = [];
        // asked together: Windows' licence service alone can take seconds
        Parallel.Invoke(() => ram = Memory(), () => (channel, active) = Licence(), () => board = BoardLicence(), () => locked = Locked(),
            () => disks = Disks(), () => storage = StorageDriver(), () => tpm = Tpm());
        return new FormatFacts(Uefi(), tpm, win.SecureBoot, Math.Round(ram, 1), PcInfo.Processor(), win.Build, win.Edition, channel, active, board, disks, locked, storage);
    }

    private static double Memory()
    {
        double ram = PcInfo.Query("SELECT Capacity FROM Win32_PhysicalMemory").Sum(o => o["Capacity"] is ulong b ? b / 1073741824.0 : 0);
        return ram > 0 ? ram : PcInfo.Query("SELECT TotalPhysicalMemory FROM Win32_ComputerSystem").Sum(o => o["TotalPhysicalMemory"] is ulong b ? b / 1073741824.0 : 0);
    }

    private static (string Channel, bool Active) Licence()
    {
        string channel = string.Empty;
        bool active = false;
        foreach (var o in PcInfo.Query("SELECT Description, LicenseStatus FROM SoftwareLicensingProduct WHERE ApplicationID='55c92734-d682-4d71-983e-d6ec3f16059f' AND PartialProductKey IS NOT NULL"))
        {
            bool on = o["LicenseStatus"] is uint and 1;
            if (channel.Length > 0 && !on) continue;
            channel = ChannelName().Match(PcInfo.S(o, "Description")) is { Success: true } m ? m.Groups["c"].Value.ToUpperInvariant() : string.Empty;
            active = on;
        }
        return (channel, active);
    }

    /// <summary>Which edition the key in the firmware is for; the key itself is never read.</summary>
    private static string BoardLicence() => KeyFormat().Replace(
        PcInfo.Query("SELECT OA3xOriginalProductKeyDescription FROM SoftwareLicensingService").Select(o => PcInfo.S(o, "OA3xOriginalProductKeyDescription")).FirstOrDefault() ?? string.Empty,
        string.Empty).Trim();

    /// <summary>The other drives BitLocker protects.</summary>
    private static List<string> Locked()
    {
        string system = SystemRoot[..2];
        return PcInfo.Query("SELECT DriveLetter, ProtectionStatus FROM Win32_EncryptableVolume", @"root\cimv2\Security\MicrosoftVolumeEncryption")
            .Where(o => o["ProtectionStatus"] is uint and not 0).Select(o => PcInfo.S(o, "DriveLetter")).Where(l => l.Length > 0 && !l.Equals(system, StringComparison.OrdinalIgnoreCase)).Order().ToList();
    }

    // ---------- disks ----------

    private static PartitionKind KindOf(string letter, bool boot, bool system, string gpt, int mbr) =>
        letter.Equals(SystemRoot[..2], StringComparison.OrdinalIgnoreCase) || letter.Length == 0 && boot ? PartitionKind.Windows
        : gpt.Trim('{', '}').ToUpperInvariant() switch
        {
            "C12A7328-F81F-11D2-BA4B-00A0C93EC93B" => PartitionKind.Efi,
            "E3C9E316-0B5C-4DB8-817D-F92DF00215AE" => PartitionKind.Reserved,
            "DE94BBA4-06D1-4D40-A16A-BFD50179D6AC" => PartitionKind.Recovery,
            _ => mbr == 0x27 ? PartitionKind.Recovery : gpt.Length == 0 && system && letter.Length == 0 ? PartitionKind.Reserved : PartitionKind.Data,
        };

    internal static IReadOnlyList<PlanDisk> Disks()
    {
        static int I(object? v) => v is null ? 0 : Convert.ToInt32(v, CultureInfo.InvariantCulture);
        static long L(object? v) => v is ulong u ? (long)Math.Min(u, long.MaxValue) : 0;
        var parts = PcInfo.Query("SELECT DiskNumber, PartitionNumber, DriveLetter, Size, GptType, MbrType, IsBoot, IsSystem FROM MSFT_Partition", Storage).Select(o =>
        {
            char c = o["DriveLetter"] is { } d ? Convert.ToChar(d, CultureInfo.InvariantCulture) : '\0';
            string letter = char.IsAsciiLetter(c) ? char.ToUpperInvariant(c) + ":" : string.Empty;
            return (Disk: I(o["DiskNumber"]), Part: new PlanPartition(I(o["PartitionNumber"]), L(o["Size"]), letter,
                KindOf(letter, o["IsBoot"] is true, o["IsSystem"] is true, PcInfo.S(o, "GptType"), I(o["MbrType"]))));
        }).ToList();
        return PcInfo.Query("SELECT Number, FriendlyName, PartitionStyle, Size, BusType FROM MSFT_Disk", Storage).Select(o =>
        {
            int number = I(o["Number"]);
            return new PlanDisk(number, PcInfo.S(o, "FriendlyName"), L(o["Size"]), I(o["PartitionStyle"]) switch { 1 => false, 2 => true, _ => null },
                I(o["BusType"]) is 7 or 12 or 13, parts.Where(p => p.Disk == number).Select(p => p.Part).OrderBy(p => p.Number).ToList());
        }).OrderBy(d => d.Number).ToList();
    }

    private static readonly string[] StorageClasses = ["{4d36e97b-e325-11ce-bfc1-08002be10318}", "{4d36e96a-e325-11ce-bfc1-08002be10318}"];

    /// <summary>The disk controllers and network cards that work with their maker's driver: the setup of Windows may need those.</summary>
    internal static IReadOnlyList<PcPart> NeedsAtSetup() => PcCatalog.ReadParts()
        .Where(p => p.Code == 0 && !PcParts.IsWindowsOwn(p.Provider, p.Inf) && p.Inf.Length > 0 && (IsStorage(p) || p.ClassGuid.Equals(NetStickDoctor.NetClass, StringComparison.OrdinalIgnoreCase)))
        .Where(p => PcParts.OwnIds(p).Any()).ToList();

    internal static bool IsStorage(PcPart p) => StorageClasses.Contains(p.ClassGuid, StringComparer.OrdinalIgnoreCase);

    private static string StorageDriver()
    {
        var one = NeedsAtSetup().FirstOrDefault(IsStorage);
        return one is null ? string.Empty : "الأقراص هون بتشتغل بتعريف من الشركة: " + one.Name;
    }

    // ---------- firmware ----------

    private static bool? Uefi() => NativeMethods.GetFirmwareType(out uint type) ? type switch { 1 => false, 2 => true, _ => null } : null;

    private static int? Tpm()
    {
        try
        {
            uint r = NativeMethods.Tbsi_GetDeviceInfo((uint)Marshal.SizeOf<NativeMethods.TpmDeviceInfo>(), out var info);
            return r switch { 0 => info.TpmVersion switch { 2 => 20, 1 => 12, _ => null }, 0x8028400F => 0, _ => null };
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { return null; }
    }

    // ---------- what a format wipes ----------

    /// <summary>
    /// The technician's own things on the Windows drive: every user's folders, and what somebody put at C:\. Not the
    /// station (the kit takes it anyway), not programs (they have to be installed again), not what is on another drive.
    /// </summary>
    public static IReadOnlyList<WipedItem> Look(string stationRoot, CancellationToken ct)
    {
        string root = SystemRoot, station = Path.TrimEndingDirectorySeparator(Path.GetFullPath(stationRoot));
        var list = new List<WipedItem>();
        void Add(string kind, string name, string user, bool mine, string path, IReadOnlyCollection<string>? leave = null, bool deep = true)
        {
            ct.ThrowIfCancellationRequested();
            if (!OnWindowsDrive(path) || !Directory.Exists(path) || path.Equals(station, StringComparison.OrdinalIgnoreCase)) return;
            var look = KitCopy.Look(path, [.. leave ?? [], station], deep, ct);
            var files = deep ? look.Files : look.Files.Where(f => !IsHiddenAway(f.Path)).ToList();
            if (files.Count + look.Cloud + (deep ? look.Denied.Count : 0) == 0) return;
            list.Add(new WipedItem("k" + (list.Count + 1).ToString(CultureInfo.InvariantCulture), kind, name, user, mine, path, files.Count, files.Sum(f => f.Bytes), look.Cloud));
        }

        foreach (var (home, mine) in Homes())
        {
            string user = Path.GetFileName(home);
            var known = KitRules.KnownKinds.Select(k => (Kind: k, Path: mine ? KnownPath(k) : Path.Combine(home, KitRules.KnownFolder(k)))).Where(k => k.Path.Length > 0).ToList();
            // Pictures inside Documents, or two of them at one place: each file belongs to one item only
            var taken = known.Select(k => k.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var k in known.DistinctBy(k => k.Path, StringComparer.OrdinalIgnoreCase))
                Add(k.Kind, KitRules.KnownFolder(k.Kind), user, mine, k.Path, taken);
            foreach (var d in Folders(home).Where(d => !taken.Contains(d.FullName) && !HomeOfWindows.Contains(d.Name) && KitRules.IsPlainName(d.Name)))
                Add("home", d.Name, user, mine, d.FullName, taken);
            Add("homefiles", string.Empty, user, mine, home, deep: false);
        }
        foreach (var d in Folders(root).Where(d => !KitRules.IsOfWindows(d.Name) && KitRules.IsPlainName(d.Name))) Add("root", d.Name, string.Empty, false, d.FullName);
        Add("files", string.Empty, string.Empty, false, root, deep: false);
        Volatile.Write(ref _last, list);
        return list;
    }

    /// <summary>What an item holds now: it is read again when the kit is made.</summary>
    internal static FolderLook Again(WipedItem item, string stationRoot, CancellationToken ct)
    {
        var known = Last.Where(i => i.User.Equals(item.User, StringComparison.OrdinalIgnoreCase) && KitRules.KnownKinds.Contains(i.Kind)).Select(i => i.Path);
        bool deep = item.Kind is not ("files" or "homefiles");
        var look = KitCopy.Look(item.Path, [.. item.Kind == "root" ? [] : known.Where(p => !p.Equals(item.Path, StringComparison.OrdinalIgnoreCase)), stationRoot], deep, ct);
        return deep ? look : look with { Files = look.Files.Where(f => !IsHiddenAway(f.Path)).ToList(), Denied = [] };
    }

    private static bool OnWindowsDrive(string path) => path.StartsWith(SystemRoot, StringComparison.OrdinalIgnoreCase);

    /// <summary>pagefile.sys, bootmgr, NTUSER.DAT…: Windows hides its own files at C:\ and in a user's folder.</summary>
    private static bool IsHiddenAway(string path)
    {
        try { return (File.GetAttributes(path) & (FileAttributes.System | FileAttributes.Hidden)) != 0; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return true; }
    }

    private static List<DirectoryInfo> Folders(string path)
    {
        try
        {
            return new DirectoryInfo(path).EnumerateDirectories("*", new EnumerationOptions { AttributesToSkip = FileAttributes.System, IgnoreInaccessible = true })
                .Where(d => !(d.Attributes.HasFlag(FileAttributes.ReparsePoint) && d.LinkTarget is not null)).OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>What Windows and programs keep in a user's folder for themselves.</summary>
    private static readonly HashSet<string> HomeOfWindows = new(StringComparer.OrdinalIgnoreCase)
    { "AppData", "Application Data", "Local Settings", "Contacts", "Favorites", "Links", "Searches", "Saved Games", "3D Objects", "MicrosoftEdgeBackups", "IntelGraphicsProfiles", "Libraries", "AccountPictures" };

    /// <summary>The folders of the people who use this PC, this user's first, then the shared one.</summary>
    private static List<(string Home, bool Mine)> Homes()
    {
        string me = Path.TrimEndingDirectorySeparator(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        var homes = new List<(string, bool)> { (me, true) };
        try
        {
            using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var all = hklm.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList");
            foreach (var sid in all?.GetSubKeyNames() ?? [])
            {
                if (!sid.StartsWith("S-1-5-21-", StringComparison.Ordinal) && !sid.StartsWith("S-1-12-1-", StringComparison.Ordinal)) continue;
                using var k = all!.OpenSubKey(sid);
                if (k?.GetValue("ProfileImagePath") is string p && Directory.Exists(p) && !homes.Any(h => h.Item1.Equals(p, StringComparison.OrdinalIgnoreCase))) homes.Add((Path.TrimEndingDirectorySeparator(p), false));
            }
        }
        catch (Exception e) when (e is SecurityException or IOException or UnauthorizedAccessException) { }
        if (Environment.GetEnvironmentVariable("PUBLIC") is { Length: > 0 } shared && Directory.Exists(shared)) homes.Add((Path.TrimEndingDirectorySeparator(shared), false));
        return homes;
    }

    /// <summary>Where this user's folder of that kind really is (it may have been moved, or be OneDrive's).</summary>
    internal static string KnownPath(string kind)
    {
        string path = kind switch
        {
            "desktop" => Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            "documents" => Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            "pictures" => Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
            "videos" => Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
            "music" => Environment.GetFolderPath(Environment.SpecialFolder.MyMusic),
            _ => string.Empty,
        };
        if (kind == "downloads")
        {
            try
            {
                using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders");
                path = Environment.ExpandEnvironmentVariables(k?.GetValue("{374DE290-123F-4565-9164-39C4925E467B}") as string ?? string.Empty);
            }
            catch (Exception e) when (e is SecurityException or IOException or UnauthorizedAccessException) { }
        }
        if (path.Length == 0 || !Path.IsPathFullyQualified(path)) path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), KitRules.KnownFolder(kind));
        return Path.TrimEndingDirectorySeparator(path);
    }

    private static class NativeMethods
    {
        [StructLayout(LayoutKind.Sequential)]
        public struct TpmDeviceInfo
        {
            public uint StructVersion, TpmVersion, TpmInterfaceType, TpmImpRevision;
        }

#pragma warning disable SYSLIB1054 // a plain call with blittable values
        [DllImport("tbs.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern uint Tbsi_GetDeviceInfo(uint size, out TpmDeviceInfo info);

        [DllImport("kernel32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool GetFirmwareType(out uint type);
#pragma warning restore SYSLIB1054
    }
}

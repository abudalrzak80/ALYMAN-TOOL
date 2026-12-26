using System.Runtime.InteropServices;
using System.Text;
using Alyman.Core;
using Alyman.Core.Drivers;
using Alyman.Core.Pc;
using Alyman.Windows;

namespace Alyman.Windows.Tests;

/// <summary>The network stick from end to end; with ALYMAN_REAL_DRIVERS the real packages, on a real Windows.</summary>
[Collection("the driver store of this Windows")]      // one after the other: each looks at what it added there
public sealed class NetStickStoreTests
{
    private sealed class Log : IJobLog
    {
        public List<string> Lines { get; } = [];
        public void Write(LogKind kind, string text) { lock (Lines) Lines.Add(kind + ": " + text); Console.WriteLine(text); }
        public bool Says(string s) { lock (Lines) return Lines.Any(l => l.Contains(s, StringComparison.Ordinal)); }
        public override string ToString() { lock (Lines) return string.Join('\n', Lines); }
    }

    private static bool Asked => OperatingSystem.IsWindows() && Environment.GetEnvironmentVariable("ALYMAN_REAL_DRIVERS") is { Length: > 0 };

    private static PcPart Missing(params string[] ids) => new(ids[0] + @"\TEST", "Network Controller", string.Empty, string.Empty, ids, 28, string.Empty, string.Empty, string.Empty, null, string.Empty);

    private static void Clean(string root) { try { Directory.Delete(root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }

    [Fact]
    public void Only_a_program_beside_the_sticks_list_is_the_sticks()
    {
        string root = Directory.CreateTempSubdirectory("alyman-stick-").FullName;
        try
        {
            string exe = Path.Combine(root, NetStick.ExeName);
            Assert.Null(NetStickDoctor.StickOf(null));
            Assert.Null(NetStickDoctor.StickOf(exe));
            File.WriteAllText(Path.Combine(root, NetStick.ManifestName), "{}");
            Assert.Null(NetStickDoctor.StickOf(exe));
            Directory.CreateDirectory(Path.Combine(root, NetStick.DriversName));
            Assert.Equal(root, NetStickDoctor.StickOf(exe));
        }
        finally { Clean(root); }
    }

    [Fact]
    public void A_card_the_stick_has_nothing_for_is_written_on_it_without_the_pcs_own_number()
    {
        string root = Directory.CreateTempSubdirectory("alyman-stick-").FullName;
        try
        {
            var card = new StickCard(Missing(@"USB\VID_0BDA&PID_B812&REV_0210", @"USB\VID_0BDA&PID_B812") with { InstanceId = @"USB\VID_0BDA&PID_B812\SERIAL123" }, "Realtek", null, []);
            Assert.True(NetStickDoctor.Remember(root, card));
            Assert.True(NetStickDoctor.Remember(root, card));
            Assert.Equal(@"USB\VID_0BDA&PID_B812&REV_0210", Assert.Single(NetStickStore.ReadNeeds(root)).Ids[0]);
            Assert.DoesNotContain("SERIAL123", File.ReadAllText(Path.Combine(root, NetStick.NeededName)));
        }
        finally { Clean(root); }
    }

    [Fact]
    public async Task A_stick_is_written_checked_and_brought_up_to_date()
    {
        if (!Asked) return;
        string root = Directory.CreateTempSubdirectory("alyman-stick-").FullName;
        string station = Path.Combine(root, "station"), stick = Path.Combine(root, "stick"), exe = Path.Combine(root, "tool.exe");
        try
        {
            File.WriteAllText(exe, "the shop's copy");
            var two = NetPackages.All.Where(p => p.Bytes < 1_000_000).OrderByDescending(p => p.Bytes).Take(2).ToList();
            var log = new Log();
            Assert.True((await NetStickStore.MakeAsync(station, stick, two, exe, log, CancellationToken.None)).Ok, log.ToString());
            var made = NetStickStore.ReadManifest(stick)!;
            Assert.Equal(2, made.Packages.Count);
            Assert.All(made.Packages, p => Assert.True(NetStickStore.Intact(Path.Combine(stick, NetStick.DriversName, p.Folder), p)));
            Assert.Equal("the shop's copy", File.ReadAllText(Path.Combine(stick, NetStick.ExeName)));
            Assert.True(File.Exists(Path.Combine(stick, NetStick.ReadmeName)));
            Assert.NotEmpty(NetStickDoctor.ReadDrivers(stick, 19045));
            Assert.False(Directory.Exists(Path.Combine(station, "Temp")) && Directory.EnumerateFileSystemEntries(Path.Combine(station, "Temp")).Any());

            // a customer's PC changed the program and a driver, left a card, and somebody keeps a folder of his own there
            File.WriteAllText(Path.Combine(stick, NetStick.ExeName), "a virus' copy");
            File.WriteAllText(Path.Combine(stick, "version.dll"), "x");
            string sys = Directory.EnumerateFiles(Path.Combine(stick, NetStick.DriversName, made.Packages[0].Folder), "*.sys", SearchOption.AllDirectories).First();
            File.AppendAllText(sys, "x");
            Directory.CreateDirectory(Path.Combine(stick, NetStick.DriversName, "mine"));
            var lost = Missing(@"USB\VID_0BDA&PID_8153&REV_3100", @"USB\VID_0BDA&PID_8153");
            Assert.True(NetStickDoctor.Remember(stick, new StickCard(lost, "Realtek", null, [])));
            // what viruses do to sticks: everything hidden and locked against writing
            foreach (var f in new DirectoryInfo(stick).EnumerateFileSystemInfos("*", SearchOption.AllDirectories)) f.Attributes |= FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReadOnly;
            File.SetAttributes(Path.Combine(stick, NetStick.NeededName), FileAttributes.Normal);
            var nothing = Missing(@"PCI\VEN_FFFE&DEV_FFFE");
            Assert.True(NetStickDoctor.Remember(stick, new StickCard(nothing, string.Empty, null, [])));
            var again = new Log();
            Assert.True((await NetStickStore.MakeAsync(station, stick, two, exe, again, CancellationToken.None)).Ok, again.ToString());
            Assert.True(again.Says("انبدّل"), again.ToString());
            Assert.Equal("the shop's copy", File.ReadAllText(Path.Combine(stick, NetStick.ExeName)));
            var now = NetStickStore.ReadManifest(stick)!;
            Assert.All(now.Packages, p => Assert.True(NetStickStore.Intact(Path.Combine(stick, NetStick.DriversName, p.Folder), p), p.Folder));
            Assert.Equal(now.Packages.Count, now.Packages.Select(p => p.UpdateId).Distinct(StringComparer.OrdinalIgnoreCase).Count());
            Assert.True(Directory.Exists(Path.Combine(stick, NetStick.DriversName, "mine")));
            Assert.DoesNotContain(new DirectoryInfo(stick).EnumerateFileSystemInfos("*", SearchOption.AllDirectories), f => (f.Attributes & (FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReadOnly)) != 0);
            Assert.False(File.Exists(Path.Combine(stick, "version.dll")));
            Assert.True(again.Says("version.dll"), again.ToString());
            var drivers = NetStickDoctor.ReadDrivers(stick, Environment.OSVersion.Version.Build);
            Assert.NotEmpty(NetStickDoctor.For(lost, drivers));
            Assert.Equal(@"PCI\VEN_FFFE&DEV_FFFE", Assert.Single(NetStickStore.ReadNeeds(stick)).Ids[0]);

            // nothing changed: nothing is written again, and the card's own driver stays
            var third = new Log();
            Assert.True((await NetStickStore.MakeAsync(station, stick, two, exe, third, CancellationToken.None)).Ok, third.ToString());
            Assert.False(third.Says("انبدّل"), third.ToString());
            Assert.False(third.Says("✔ " + two[0].Name), third.ToString());
            Assert.Equal(now.Packages.Select(p => p.Folder).Order(StringComparer.Ordinal), NetStickStore.ReadManifest(stick)!.Packages.Select(p => p.Folder).Order(StringComparer.Ordinal));
        }
        finally { Clean(root); }
    }

    /// <summary>The whole list as the shop gets it; then Windows itself is asked to take every package, and to give one card its driver.</summary>
    [Fact]
    public async Task Every_package_is_still_there_and_windows_accepts_it()
    {
        if (!Asked) return;
        string root = Directory.CreateTempSubdirectory("alyman-stick-").FullName;
        string stick = Path.Combine(root, "stick");
        try
        {
            var log = new Log();
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var made = await NetStickStore.MakeAsync(Path.Combine(root, "station"), stick, NetPackages.All, null, log, CancellationToken.None);
            var m = NetStickStore.ReadManifest(stick)!;
            Console.WriteLine($"stick: {m.Packages.Count} of {NetPackages.All.Count} packages, {m.Packages.Sum(p => p.Files.Sum(f => f.Size)) >> 20} MB from {NetPackages.All.Sum(p => p.Bytes) >> 20} MB, {clock.Elapsed.TotalSeconds:0} s");
            Assert.True(made.Ok, log.ToString());
            Assert.Equal(NetPackages.All.Count, m.Packages.Count);
            Assert.InRange(m.Packages.Sum(p => p.Files.Sum(f => f.Size)), 1, NetStickStore.Need());

            clock.Restart();
            var ten = NetStickDoctor.ReadDrivers(stick, 19045);
            Console.WriteLine($"read in {clock.ElapsedMilliseconds} ms: {ten.Count} drivers, {ten.SelectMany(d => d.Ids).Distinct(StringComparer.OrdinalIgnoreCase).Count()} IDs for Windows 10");
            var eleven = NetStickDoctor.ReadDrivers(stick, 26200);
            foreach (var (name, build, id) in Common)
                Assert.True(NetStickDoctor.For(Missing(AllIds(id)), build < 22000 ? ten : eleven).Count > 0, name);

            var refused = new List<string>();
            clock.Restart();
            foreach (var p in m.Packages)
                foreach (var inf in ten.Concat(eleven).Where(d => d.Folder.StartsWith(Path.Combine(stick, NetStick.DriversName, p.Folder), StringComparison.OrdinalIgnoreCase)).Select(d => d.Inf).Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    var r = await ProcessRunner.RunAsync(Path.Combine(Environment.SystemDirectory, "pnputil.exe"), ["/add-driver", inf], TimeSpan.FromMinutes(3), ProcessRunner.Oem, CancellationToken.None);
                    if (!InstallResult.PnpAddOk(r.ExitCode)) refused.Add(p.Folder + " " + Path.GetFileName(inf) + ": " + r.ExitCode + " " + string.Join(' ', r.Lines.TakeLast(3)));
                }
            Console.WriteLine($"given to Windows in {clock.Elapsed.TotalSeconds:0} s, refused: {refused.Count}\n" + string.Join('\n', refused));
            Assert.Empty(refused);

            // a card that is not really there: Windows gives it the stick's driver all the same (which then finds no hardware)
            string id2 = FakeCard.Add(@"PCI\VEN_10EC&DEV_8168&SUBSYS_E0001458&REV_16", @"PCI\VEN_10EC&DEV_8168&SUBSYS_E0001458", @"PCI\VEN_10EC&DEV_8168&REV_16", @"PCI\VEN_10EC&DEV_8168");
            try
            {
                var part = DeviceProps.Part(id2)!;
                Console.WriteLine("card: " + id2 + "  code " + part.Code + "  " + part.Inf);
                var card = new StickCard(part, "Realtek", false, NetStickDoctor.For(part, NetStickDoctor.ReadDrivers(stick, Environment.OSVersion.Version.Build)).Take(1).ToList());
                Assert.Single(card.Drivers);
                await NetStickDoctor.FixAsync(card, log, CancellationToken.None);
                var after = DeviceProps.Part(id2)!;
                Console.WriteLine("card now: code " + after.Code + "  " + after.Inf + "  " + after.Provider + "  " + after.Version);
                Assert.StartsWith("oem", after.Inf, StringComparison.OrdinalIgnoreCase);
                Assert.Equal(card.Drivers[0].Version, after.Version);
            }
            finally { await ProcessRunner.RunAsync(Path.Combine(Environment.SystemDirectory, "pnputil.exe"), ["/remove-device", id2], TimeSpan.FromMinutes(1), ProcessRunner.Oem, CancellationToken.None); }
        }
        finally { Clean(root); }
    }

    /// <summary>The IDs Windows gives one card, the most exact first: some packages (Intel I225) name a card only together with its revision.</summary>
    private static string[] AllIds(string full)
    {
        string noRev = full.Split("&REV_")[0], chip = noRev.Split("&SUBSYS_")[0];
        return new[] { full, noRev, chip + full[noRev.Length..], chip }.Distinct(StringComparer.Ordinal).ToArray();
    }

    /// <summary>Cards every shop meets, each with a real board's own number and revision.</summary>
    private static readonly (string Name, int Build, string Id)[] Common =
    [
        ("Realtek LAN", 19045, @"PCI\VEN_10EC&DEV_8168&SUBSYS_E0001458&REV_16"), ("Realtek LAN 11", 26200, @"PCI\VEN_10EC&DEV_8168&SUBSYS_E0001458&REV_16"), ("Realtek 2.5G", 19045, @"PCI\VEN_10EC&DEV_8125&SUBSYS_7D251462&REV_05"),
        ("Intel I219", 19045, @"PCI\VEN_8086&DEV_15BC&SUBSYS_860F1043&REV_10"), ("Intel I225", 19045, @"PCI\VEN_8086&DEV_15F3&SUBSYS_00008086&REV_03"), ("Intel AX200", 19045, @"PCI\VEN_8086&DEV_2723&SUBSYS_00848086&REV_1A"),
        ("Intel AX201", 19045, @"PCI\VEN_8086&DEV_A0F0&SUBSYS_00748086&REV_20"), ("Intel AX211 11", 26200, @"PCI\VEN_8086&DEV_51F0&SUBSYS_00908086&REV_01"), ("USB LAN", 19045, @"USB\VID_0BDA&PID_8153&REV_3100"),
        ("USB Wi-Fi Realtek", 19045, @"USB\VID_0BDA&PID_B812&REV_0210"), ("USB Wi-Fi Realtek N", 19045, @"USB\VID_0BDA&PID_8179&REV_0000"),
    ];

    /// <summary>A device node with a network card's IDs and nothing behind it.</summary>
    private static class FakeCard
    {
        [StructLayout(LayoutKind.Sequential)] private struct Data { public int Size; public Guid Class; public uint DevInst; public IntPtr Reserved; }
        [DllImport("setupapi.dll", SetLastError = true)] private static extern IntPtr SetupDiCreateDeviceInfoList(ref Guid cls, IntPtr parent);
        [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)][return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetupDiCreateDeviceInfoW(IntPtr set, string name, ref Guid cls, string? text, IntPtr parent, int flags, ref Data data);
        [DllImport("setupapi.dll", SetLastError = true)][return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetupDiSetDeviceRegistryPropertyW(IntPtr set, ref Data data, int property, byte[] value, int size);
        [DllImport("setupapi.dll", SetLastError = true)][return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetupDiCallClassInstaller(int function, IntPtr set, ref Data data);
        [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)][return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetupDiGetDeviceInstanceIdW(IntPtr set, ref Data data, [Out] char[] id, int size, out int needed);
        [DllImport("setupapi.dll")][return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);

        private static void Must(bool ok) { if (!ok) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error()); }

        public static string Add(params string[] hardwareIds)
        {
            var net = new Guid(NetStickDoctor.NetClass);
            IntPtr set = SetupDiCreateDeviceInfoList(ref net, IntPtr.Zero);
            Must(set != new IntPtr(-1));
            try
            {
                var d = new Data { Size = Marshal.SizeOf<Data>() };
                Must(SetupDiCreateDeviceInfoW(set, "NET", ref net, "ALYMAN test card", IntPtr.Zero, 1, ref d));       // a number of its own
                byte[] ids = Encoding.Unicode.GetBytes(string.Join('\0', hardwareIds) + "\0\0");
                Must(SetupDiSetDeviceRegistryPropertyW(set, ref d, 1, ids, ids.Length));                             // SPDRP_HARDWAREID
                Must(SetupDiCallClassInstaller(0x19, set, ref d));                                                   // DIF_REGISTERDEVICE
                var id = new char[200];
                Must(SetupDiGetDeviceInstanceIdW(set, ref d, id, id.Length, out int length));
                return new string(id, 0, length - 1);                                                                // without the closing zero
            }
            finally { SetupDiDestroyDeviceInfoList(set); }
        }
    }
}

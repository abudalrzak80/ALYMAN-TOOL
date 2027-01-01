using System.Diagnostics;
using Alyman.Core.Drivers;

namespace Alyman.Windows.Tests;

/// <summary>Tests that need the whole thread pool for themselves.</summary>
[CollectionDefinition("alone", DisableParallelization = true)]
public sealed class Alone;

[Collection("alone")]
public class BusyPcTests
{
    [Fact]
    public async Task What_a_program_wrote_is_not_lost_when_every_thread_is_taken()
    {
        if (!OperatingSystem.IsWindows()) return;
        // the reads of the output wait behind all this work, longer than any fixed wait after a program has ended
        ThreadPool.GetMinThreads(out int threads, out _);
        for (int i = 0; i < threads * 14; i++) ThreadPool.UnsafeQueueUserWorkItem(static _ => Thread.Sleep(500), null);
        var r = await ProcessRunner.RunAsync(Path.Combine(Environment.SystemDirectory, "cmd.exe"), ["/c", "echo hello"], TimeSpan.FromSeconds(60));
        Assert.Equal(0, r.ExitCode);
        Assert.Equal(["hello"], r.Lines);
    }
}

// These run on a real Windows (the CI runner). Elsewhere they return at once.
public class ProcessRunnerTests
{
    private static readonly string Cmd = Path.Combine(Environment.SystemDirectory, "cmd.exe");

    [Fact]
    public async Task Output_and_exit_code()
    {
        if (!OperatingSystem.IsWindows()) return;
        var r = await ProcessRunner.RunAsync(Cmd, ["/c", "echo hello& echo oops 1>&2& exit 7"], TimeSpan.FromSeconds(20));
        Assert.True(r.Started);
        Assert.False(r.TimedOut);
        Assert.Equal(7, r.ExitCode);
        Assert.Equal(new[] { "hello", "oops " }, r.Lines);
    }

    [Fact]
    public async Task Time_limit_stops_the_program()
    {
        if (!OperatingSystem.IsWindows()) return;
        var sw = Stopwatch.StartNew();
        var r = await ProcessRunner.RunAsync(Cmd, ["/c", "ping -n 30 127.0.0.1"], TimeSpan.FromSeconds(1));
        Assert.True(r.TimedOut);
        Assert.Equal(-1, r.ExitCode);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(10), sw.Elapsed.ToString());
    }

    [Fact]
    public async Task A_background_child_holding_the_pipe_does_not_hang_it()
    {
        // what "adb devices" does the first time: it starts the adb server, which keeps the output pipe open
        if (!OperatingSystem.IsWindows()) return;
        var sw = Stopwatch.StartNew();
        var r = await ProcessRunner.RunAsync(Cmd, ["/c", "start /b ping -n 90 127.0.0.1& echo done"], TimeSpan.FromSeconds(80));
        Assert.False(r.TimedOut);
        Assert.Equal(0, r.ExitCode);
        Assert.Contains(r.Lines, l => l.Trim() == "done");
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(60), sw.Elapsed.ToString());      // the child is there for 90
    }

    [Fact]
    public async Task Cancellation_throws()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ProcessRunner.RunAsync(Cmd, ["/c", "ping -n 30 127.0.0.1"], TimeSpan.FromSeconds(30), cts.Token));
    }

    [Fact]
    public async Task Missing_program_is_reported_not_thrown()
    {
        if (!OperatingSystem.IsWindows()) return;
        var r = await ProcessRunner.RunAsync(@"C:\no\such\tool.exe", [], TimeSpan.FromSeconds(5));
        Assert.False(r.Started);
        Assert.NotNull(r.StartError);
    }

    [Fact]
    public void Oem_code_page_is_available()
    {
        if (!OperatingSystem.IsWindows()) return;
        Assert.NotNull(ProcessRunner.Oem);
        // it is the one of Windows, whatever region the user has
        using var nls = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Nls\CodePage");
        Assert.Equal(Assert.IsType<string>(nls!.GetValue("OEMCP")), ProcessRunner.Oem.CodePage.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }
}

public class ReadersTests
{
    [Fact]
    public void Pc_info_reads_without_errors()
    {
        if (!OperatingSystem.IsWindows()) return;
        var i = PcInfo.Read();
        Assert.Equal(Environment.MachineName, i.Machine);
        Assert.NotEmpty(i.Cpu);
        Assert.True(i.RamGb > 0);
        // what Windows wrote down at its start is what WMI says
        Assert.Equal(PcInfo.Query("SELECT Name FROM Win32_Processor").Select(o => PcInfo.S(o, "Name")).First(n => n.Length > 0), i.Cpu);
        Assert.Equal(PcInfo.Query("SELECT Manufacturer, Product FROM Win32_BaseBoard").Select(o => (PcInfo.S(o, "Manufacturer"), PcInfo.S(o, "Product"))).First(), (i.BoardVendor, i.BoardModel));
        Assert.Equal(PcInfo.Query("SELECT SMBIOSBIOSVersion FROM Win32_BIOS").Select(o => PcInfo.S(o, "SMBIOSBIOSVersion")).First(), i.Bios);
        _ = PcInfo.Problems();
        _ = UsbScanner.Scan();
    }

    [Fact]
    public async Task Driver_store_reads_and_evaluates()
    {
        if (!OperatingSystem.IsWindows()) return;
        var snap = await DriverStore.ReadAsync();
        Assert.NotEmpty(snap.Packages);            // every Windows has third-party (oem*.inf) packages
        Assert.NotEmpty(snap.Services);
        Assert.Equal(10, DriverHealth.Evaluate(snap).Count);
    }

    [Fact]
    public async Task The_driver_store_is_read_as_pnputil_prints_it()
    {
        if (!OperatingSystem.IsWindows()) return;
        var r = await ProcessRunner.RunAsync(Path.Combine(Environment.SystemDirectory, "pnputil.exe"), ["/enum-drivers"], TimeSpan.FromMinutes(2), ProcessRunner.Oem);
        Assert.True(r.Ok, "pnputil " + r.ExitCode);
        var said = Alyman.Core.Drivers.PnpUtil.ParseEnumDrivers(r.Lines).Select(p => (p.Published.ToLowerInvariant(), p.Original.ToLowerInvariant(), p.Provider, p.Version)).Order().ToList();
        var clock = Stopwatch.StartNew();
        var own = StoredDrivers.Read();
        long first = clock.ElapsedMilliseconds;
        Assert.Equal(said, own.Select(d => (d.Package.Published, d.Package.Original.ToLowerInvariant(), d.Package.Provider, d.Package.Version)).Order().ToList());
        Assert.All(own, d => Assert.True(Directory.Exists(d.Folder)));
        clock.Restart();
        Assert.Equal(own.Count, StoredDrivers.Read().Count);
        Assert.True(clock.ElapsedMilliseconds < 1000, first + " ms, then " + clock.ElapsedMilliseconds + " ms");      // nothing changed: nothing is read again
    }

    [Fact]
    public async Task The_cleaner_looks_without_any_other_program_and_knows_the_unplugged_devices()
    {
        if (!OperatingSystem.IsWindows()) return;
        _ = await DriverCleanStore.ScanAsync(CancellationToken.None);
        var here = DeviceProps.PresentIds().ToHashSet(StringComparer.OrdinalIgnoreCase);
        var gone = DeviceProps.Remembered();
        Assert.DoesNotContain(gone, g => here.Contains(g.InstanceId));
        var r = await ProcessRunner.RunAsync(Path.Combine(Environment.SystemDirectory, "pnputil.exe"), ["/enum-devices", "/disconnected"], TimeSpan.FromMinutes(2), ProcessRunner.Oem);
        if (r.Ok) foreach (var g in gone) Assert.Contains(r.Lines, l => l.Contains(g.InstanceId, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Winget_lookup_does_not_throw()
    {
        if (!OperatingSystem.IsWindows()) return;
        _ = DriverInstaller.FindWinget();
    }
}

public sealed class DriverBindTests
{
    [Fact]
    public void SetupApi_structs_have_the_sizes_Windows_expects_on_x64()
    {
        Assert.True(Environment.Is64BitProcess);
        Assert.Equal(32, System.Runtime.InteropServices.Marshal.SizeOf<DriverBind.Native.DevInfo>());
        Assert.Equal(584, System.Runtime.InteropServices.Marshal.SizeOf<DriverBind.Native.InstallParams>());
        Assert.Equal(1568, System.Runtime.InteropServices.Marshal.SizeOf<DriverBind.Native.DrvInfo>());
        Assert.Equal(32, System.Runtime.InteropServices.Marshal.SizeOf<CatalogSignature.Native.FileInfo>());
        Assert.Equal(88, System.Runtime.InteropServices.Marshal.SizeOf<CatalogSignature.Native.TrustData>());
        Assert.Equal(20, System.Runtime.InteropServices.Marshal.SizeOf<DeviceProps.Native.PropKey>());
    }
}

public sealed class WindowsReadinessTests
{
    [Fact]
    public void Reads_this_Windows_without_throwing()
    {
        if (!OperatingSystem.IsWindows()) return;
        var f = WindowsReadiness.Read();
        Assert.True(f.Build >= 10240);
        Assert.NotEmpty(Alyman.Core.Pc.FlashReadiness.Evaluate(f));
    }
}

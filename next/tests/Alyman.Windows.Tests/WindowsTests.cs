using System.Diagnostics;
using Alyman.Core.Drivers;

namespace Alyman.Windows.Tests;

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
        var r = await ProcessRunner.RunAsync(Cmd, ["/c", "start /b ping -n 12 127.0.0.1& echo done"], TimeSpan.FromSeconds(30));
        Assert.False(r.TimedOut);
        Assert.Equal(0, r.ExitCode);
        Assert.Contains(r.Lines, l => l.Trim() == "done");
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(8), sw.Elapsed.ToString());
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

using System.Diagnostics;
using System.Runtime.InteropServices;
using Alyman.Core.Pc;

namespace Alyman.Windows;

/// <summary>
/// Writes down every moment the whole PC hangs, with the processor, the free memory and what ALYMAN was doing then
/// (see <see cref="StallMeter"/>). One thread that wakes four times a second and reads three counters: no disk, no
/// WMI, nothing measurable. At most one line a minute and <see cref="MaxLines"/> a day.
/// </summary>
public sealed class StallWatch : IDisposable
{
    private const int PeriodMs = 250, LimitMs = 400, MaxLines = 60;
    private readonly ManualResetEvent _stop = new(false);
    private readonly Thread? _thread;

    public StallWatch()
    {
        if (!OperatingSystem.IsWindows()) return;
        // the program itself runs below normal beside the clock: at "highest" this one thread is then on a par with every
        // other program, so what holds it up holds them up too (and not merely a busy tool)
        _thread = new Thread(Run) { IsBackground = true, Priority = ThreadPriority.Highest, Name = "stall-watch" };
        _thread.Start();
    }

    private void Run()
    {
        var meter = new StallMeter(PeriodMs, LimitMs);
        using var self = Process.GetCurrentProcess();
        long lastLine = -60_000;
        int lines = 0, hidden = 0;
        var day = DateTime.Today;
        while (!_stop.WaitOne(PeriodMs))
        {
            if (Sample(self) is not { } s) return;
            if (meter.Take(s) is not { } stall) continue;
            if (day != DateTime.Today) { day = DateTime.Today; lines = 0; }
            if (s.Ms - lastLine < 60_000 || lines >= MaxLines) { hidden++; continue; }
            lastLine = s.Ms;
            lines++;
            AppLog.Warn(StallMeter.Words(stall, FreeMb(), Doing.Current()) + (hidden > 0 ? " · و" + hidden + " غيرها من آخر سطر" : string.Empty));
            hidden = 0;
        }
    }

    private static StallSample? Sample(Process self)
    {
        // the unbiased clock does not run while the PC sleeps: a lid that was closed is no hang
        if (!Native.QueryUnbiasedInterruptTime(out ulong t) || !Native.GetSystemTimes(out long idle, out long kernel, out long user)
            || !Native.GetProcessTimes(self.SafeHandle, out _, out _, out long ownK, out long ownU)) return null;
        // GetSystemTimes counts the idle time inside the kernel time
        return new StallSample((long)(t / 10_000), (kernel + user - idle) / 10_000, (kernel + user) / 10_000, (ownK + ownU) / 10_000);
    }

    private static long FreeMb()
    {
        var m = new Native.MemoryStatus { Length = (uint)Marshal.SizeOf<Native.MemoryStatus>() };
        return Native.GlobalMemoryStatusEx(ref m) ? (long)(m.AvailPhys / (1024 * 1024)) : -1;
    }

    public void Dispose()
    {
        _stop.Set();
        _thread?.Join(1000);
        _stop.Dispose();
    }

    private static class Native
    {
        [StructLayout(LayoutKind.Sequential)]
        public struct MemoryStatus
        {
            public uint Length, Load;
            public ulong TotalPhys, AvailPhys, TotalPage, AvailPage, TotalVirtual, AvailVirtual, AvailExtended;
        }

        [DllImport("kernel32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool QueryUnbiasedInterruptTime(out ulong time);

        [DllImport("kernel32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool GetSystemTimes(out long idle, out long kernel, out long user);

        [DllImport("kernel32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool GetProcessTimes(SafeHandle process, out long created, out long exited, out long kernel, out long user);

        [DllImport("kernel32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);
    }
}

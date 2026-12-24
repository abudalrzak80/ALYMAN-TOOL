using System.Diagnostics;
using System.Net.NetworkInformation;

namespace Alyman.Windows;

/// <summary>
/// The adb server ALYMAN itself started is stopped again shortly after its last use. adb leaves a server running for
/// ever: it goes on looking through the USB devices every second and keeps the phone's ADB interface for itself, long
/// after ALYMAN was closed. A server that another tool started, or that anybody is connected to, is never touched.
/// </summary>
public static class AdbServer
{
    private const int Port = 5037;
    private static readonly TimeSpan Idle = TimeSpan.FromSeconds(150);
    private static readonly object Gate = new();
    private static string? _ours;
    private static int _inUse;
    private static Timer? _timer;

    /// <summary>Call around every adb command: remembers whether this command is the one that starts the server.</summary>
    public static IDisposable Use(string adbPath)
    {
        lock (Gate)
        {
            _inUse++;
            if (_ours is null && !Running()) _ours = adbPath;
            _timer?.Change(Timeout.Infinite, Timeout.Infinite);
        }
        return new Lease();
    }

    private static bool Running()
    {
        var all = Process.GetProcessesByName("adb");
        foreach (var p in all) p.Dispose();
        return all.Length > 0;
    }

    private static void Release()
    {
        lock (Gate)
        {
            _inUse--;
            if (_ours is null || _inUse > 0) return;
            _timer ??= new Timer(_ => StopIfIdle(), null, Timeout.Infinite, Timeout.Infinite);
            _timer.Change(Idle, Timeout.InfiniteTimeSpan);
        }
    }

    /// <summary>
    /// Somebody (another tool, a shell window) is connected to the adb server; with <paramref name="lately"/> also when
    /// a connection ended within the last two minutes, which Windows still lists (ALYMAN's own last one is older then).
    /// </summary>
    private static bool Connected(bool lately)
    {
        try
        {
            return IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpConnections()
                .Any(c => (c.State == TcpState.Established || lately && c.State == TcpState.TimeWait) && (c.LocalEndPoint.Port == Port || c.RemoteEndPoint.Port == Port));
        }
        catch (NetworkInformationException) { return true; }      // cannot tell: leave it alone
    }

    /// <summary>The server that runs now was started from this adb.exe: another tool may have replaced ours meanwhile.</summary>
    private static bool RunsFrom(string adb)
    {
        bool any = false, all = true;
        foreach (var p in Process.GetProcessesByName("adb"))
        {
            using (p)
            {
                any = true;
                try { all &= string.Equals(p.MainModule?.FileName, adb, StringComparison.OrdinalIgnoreCase); }
                catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException) { all = false; }
            }
        }
        return any && all;
    }

    /// <summary>Stops the server when it is ours and nobody uses it. Also called when ALYMAN closes: then nothing is waited for.</summary>
    public static void StopIfIdle(bool wait = true)
    {
        string? adb;
        lock (Gate)
        {
            if (_ours is null || _inUse > 0) return;
            if (Connected(lately: wait)) { _timer?.Change(Idle, Timeout.InfiniteTimeSpan); return; }
            adb = _ours;
            _ours = null;
        }
        if (!RunsFrom(adb)) return;
        try
        {
            using var p = Process.Start(new ProcessStartInfo(adb, "kill-server") { UseShellExecute = false, CreateNoWindow = true });
            if (wait) p?.WaitForExit(5000);
            AppLog.Info("سيرفر adb يلي شغّله اليمان انسكّر: ما حدا عم يستعمله");
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { }
    }

    private sealed class Lease : IDisposable
    {
        private int _done;
        public void Dispose() { if (Interlocked.Exchange(ref _done, 1) == 0) Release(); }
    }
}

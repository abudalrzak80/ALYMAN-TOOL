using System.Runtime.InteropServices;
using Alyman.Core.Pc;

namespace Alyman.Windows;

/// <summary>
/// Runs heavy disk work on a thread in Windows' own background mode: it gets the processor AND the disk only when
/// nobody else wants them. A low thread priority alone (what was used before) leaves the disk at full priority, and on
/// a hard disk that is what makes everything else wait.
/// </summary>
public static class BackgroundWork
{
    private const int ModeBegin = 0x00010000, ModeEnd = 0x00020000;

    public static Task<T> RunAsync<T>(string name, Func<T> work, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(work);
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var t = new Thread(() =>
        {
            using var _ = Doing.Begin(name);
            bool quiet = OperatingSystem.IsWindows() && Native.SetThreadPriority(Native.GetCurrentThread(), ModeBegin);
            try { done.TrySetResult(work()); }
            catch (OperationCanceledException) { done.TrySetCanceled(ct); }
#pragma warning disable CA1031 // handed to whoever awaits it
            catch (Exception e) { done.TrySetException(e); }
#pragma warning restore CA1031
            finally { if (quiet) Native.SetThreadPriority(Native.GetCurrentThread(), ModeEnd); }
        }) { IsBackground = true, Name = "background-work" };
        t.Start();
        return done.Task;
    }

    private static class Native
    {
        [DllImport("kernel32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern IntPtr GetCurrentThread();

        [DllImport("kernel32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool SetThreadPriority(IntPtr thread, int priority);
    }
}

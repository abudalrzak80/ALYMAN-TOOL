using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace Alyman.Windows;

/// <summary>The result of running a console program.</summary>
/// <param name="ExitCode">-1 when it could not start or was stopped.</param>
/// <param name="Lines">stdout then stderr, empty lines and NULs removed.</param>
public sealed record ProcessResult(int ExitCode, IReadOnlyList<string> Lines, bool TimedOut, bool Started, string? StartError)
{
    public bool Ok => Started && !TimedOut && ExitCode == 0;
    public static ProcessResult NotStarted(string why) => new(-1, Array.Empty<string>(), false, false, why);
}

/// <summary>Runs a console program hidden, with a time limit and cancellation, and collects its output.</summary>
public static class ProcessRunner
{
    /// <summary>
    /// After the program exits, how long to wait for the end of its output. A program that starts a
    /// background server (adb does, the first time) hands its output pipe to that server, so the pipe
    /// never closes; waiting for it would hang forever.
    /// </summary>
    private static readonly TimeSpan DrainLimit = TimeSpan.FromSeconds(1.5);

    /// <summary>The console code page of this Windows (720 Arabic, 857 Turkish, 437 English…): what dism and chkdsk write.</summary>
    public static Encoding Oem { get; } = MakeOem();

    private static Encoding MakeOem()
    {
        // .NET knows only UTF/ASCII/Latin-1 until the code-page provider is registered
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        // the one of Windows itself: a user's own region (an Arabic one on a Turkish Windows) says nothing about it
        try { return Encoding.GetEncoding(OperatingSystem.IsWindows() ? checked((int)NativeMethods.GetOEMCP()) : System.Globalization.CultureInfo.CurrentCulture.TextInfo.OEMCodePage); }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or OverflowException) { return Encoding.UTF8; }
    }

    private static class NativeMethods
    {
#pragma warning disable SYSLIB1054 // a plain call; LibraryImport would need unsafe code for the whole project
        [DllImport("kernel32.dll", ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern uint GetOEMCP();
#pragma warning restore SYSLIB1054
    }

    public static Task<ProcessResult> RunAsync(string file, IEnumerable<string> args, TimeSpan timeout, CancellationToken ct = default)
        => RunAsync(file, args, timeout, null, ct);

    /// <param name="encoding">How the program writes its output. UTF-8 when null; sfc writes UTF-16 (Encoding.Unicode); dism and chkdsk write <see cref="Oem"/>.</param>
    public static async Task<ProcessResult> RunAsync(string file, IEnumerable<string> args, TimeSpan timeout, Encoding? encoding, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(file);
        ArgumentNullException.ThrowIfNull(args);
        var psi = new ProcessStartInfo(file)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = encoding ?? Encoding.UTF8,
            StandardErrorEncoding = encoding ?? Encoding.UTF8,
        };
        // ArgumentList quotes every argument correctly: no hand-built command lines
        foreach (var a in args) psi.ArgumentList.Add(a);

        var outLines = new List<string>();
        var errLines = new List<string>();
        var outEnd = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var errEnd = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        using var p = new Process { StartInfo = psi };
        p.OutputDataReceived += (_, e) => Collect(outLines, outEnd, e.Data);
        p.ErrorDataReceived += (_, e) => Collect(errLines, errEnd, e.Data);
        try
        {
            if (!p.Start()) return ProcessResult.NotStarted("did not start");
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return ProcessResult.NotStarted(e.Message);
        }
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(timeout);
        bool timedOut = false;
        try
        {
            await ExitedAsync(p, limit.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            timedOut = !ct.IsCancellationRequested;
            try { p.Kill(entireProcessTree: true); } catch (InvalidOperationException) { } catch (System.ComponentModel.Win32Exception) { }
        }
        await DrainAsync(Task.WhenAll(outEnd.Task, errEnd.Task), () => Count(outLines) + Count(errLines)).ConfigureAwait(false);

        var lines = new List<string>();
        lock (outLines) lines.AddRange(outLines);
        lock (errLines) lines.AddRange(errLines);
        int code = -1;
        if (!timedOut && p.HasExited) code = p.ExitCode;
        ct.ThrowIfCancellationRequested();
        return new ProcessResult(code, lines, timedOut, true, null);
    }

    /// <summary>
    /// Completes when the process itself ends. Process.WaitForExitAsync is not used: with redirected
    /// output it also waits for the output to close, which a background child can hold open forever.
    /// </summary>
    private static async Task ExitedAsync(Process p, CancellationToken ct)
    {
        var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var handle = new ManualResetEvent(false) { SafeWaitHandle = new Microsoft.Win32.SafeHandles.SafeWaitHandle(p.Handle, ownsHandle: false) };
        var reg = ThreadPool.RegisterWaitForSingleObject(handle, (_, _) => exited.TrySetResult(), null, Timeout.Infinite, executeOnlyOnce: true);
        try
        {
            using (ct.Register(() => exited.TrySetCanceled(ct)))
                await exited.Task.ConfigureAwait(false);
        }
        finally
        {
            reg.Unregister(null);
        }
    }

    /// <summary>
    /// The process is gone, but what it wrote may still be on its way: Windows tells of the end at once, while the reads
    /// wait in the thread pool's queue like any other work, and on a busy PC longer than <see cref="DrainLimit"/>. So the
    /// clock alone does not end the wait: the pool must have come past them, and nothing new may have arrived meanwhile.
    /// A background child can hold the output open, and write to it, for ever: after some rounds it is over anyway.
    /// </summary>
    private static async Task DrainAsync(Task ended, Func<int> count)
    {
        for (int round = 0, quiet = 0; round < 6 && !ended.IsCompleted; round++)
        {
            int before = count();
            var pool = Task.Factory.StartNew(static () => { }, CancellationToken.None, TaskCreationOptions.PreferFairness, TaskScheduler.Default);
            await Task.WhenAny(ended, Task.WhenAll(pool, Task.Delay(DrainLimit, CancellationToken.None))).ConfigureAwait(false);
            // not a word at all: once more, to be sure that it had none
            if (count() == before && (before > 0 || ++quiet == 2)) return;
        }
    }

    private static int Count(List<string> lines)
    {
        lock (lines) return lines.Count;
    }

    private static void Collect(List<string> into, TaskCompletionSource end, string? data)
    {
        if (data is null) { end.TrySetResult(); return; }
        var t = data.Replace("\0", string.Empty, StringComparison.Ordinal).TrimEnd('\r');
        if (t.Trim().Length == 0) return;
        lock (into) into.Add(t);
    }
}

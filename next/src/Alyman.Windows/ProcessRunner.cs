using System.Diagnostics;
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
    public static async Task<ProcessResult> RunAsync(string file, IEnumerable<string> args, TimeSpan timeout, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(file);
        ArgumentNullException.ThrowIfNull(args);
        var psi = new ProcessStartInfo(file)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        // ArgumentList quotes every argument correctly: no hand-built command lines
        foreach (var a in args) psi.ArgumentList.Add(a);

        using var p = new Process { StartInfo = psi };
        try
        {
            if (!p.Start()) return ProcessResult.NotStarted("did not start");
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return ProcessResult.NotStarted(e.Message);
        }

        var outTask = p.StandardOutput.ReadToEndAsync(CancellationToken.None);
        var errTask = p.StandardError.ReadToEndAsync(CancellationToken.None);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(timeout);
        bool timedOut = false;
        try
        {
            await p.WaitForExitAsync(limit.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            timedOut = !ct.IsCancellationRequested;
            try { p.Kill(entireProcessTree: true); } catch (InvalidOperationException) { } catch (System.ComponentModel.Win32Exception) { }
        }
        string stdout = await outTask.ConfigureAwait(false);
        string stderr = await errTask.ConfigureAwait(false);
        var lines = new List<string>();
        foreach (var chunk in new[] { stdout, stderr })
            foreach (var l in chunk.Split('\n'))
            {
                var t = l.Replace("\0", string.Empty, StringComparison.Ordinal).TrimEnd('\r');
                if (t.Trim().Length > 0) lines.Add(t);
            }
        int code = -1;
        if (p.HasExited) code = p.ExitCode;
        if (ct.IsCancellationRequested) ct.ThrowIfCancellationRequested();
        return new ProcessResult(code, lines, timedOut, true, null);
    }
}

using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace Alyman.Core.Pc;

/// <summary>
/// Ok: works. Warn: the code works, but this PC is set up in a way worth knowing (no WebView2, a driver missing…).
/// Fail: the code itself broke (an exception, a hang): a bug in ALYMAN, never the PC's fault.
/// </summary>
public enum CheckState { Ok, Warn, Fail }

/// <summary>One part of the program, tried for real on this PC.</summary>
public sealed record SelfCheck(string Key, string Title, CheckState State, string Detail, long Ms);

/// <summary>What the self-test found. Holds no machine name, user name or device serial.</summary>
public sealed record SelfTestReport(string Version, DateTime At, IReadOnlyList<SelfCheck> Checks);

/// <summary>
/// The self-test (ALYMAN.exe --selftest): every reader the program relies on runs once on the real Windows, without
/// the window, and says whether it worked. GitHub runs it on a Windows machine before every release; the shop runs it
/// from «ابعت تقرير». A release whose self-test has a Fail is not published.
/// </summary>
public static class SelfTest
{
    /// <summary>The argument: ALYMAN.exe --selftest [report.json].</summary>
    public const string Arg = "--selftest";

    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(60);

    /// <summary>
    /// Runs one check. An exception or a hang is a Fail with its reason; nothing escapes, so one broken part never
    /// hides the others.
    /// </summary>
    public static async Task<SelfCheck> RunAsync(string key, string title, Func<CancellationToken, Task<(CheckState State, string Detail)>> work,
        TimeSpan? timeout = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(work);
        var limit = timeout ?? DefaultTimeout;
        var sw = Stopwatch.StartNew();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        try
        {
            var (state, detail) = await Task.Run(() => work(cts.Token), cts.Token).WaitAsync(limit, ct).ConfigureAwait(false);
            return new SelfCheck(key, title, state, detail, sw.ElapsedMilliseconds);
        }
        catch (TimeoutException)
        {
            await cts.CancelAsync().ConfigureAwait(false);
            return new SelfCheck(key, title, CheckState.Fail, "ما خلص بـ " + ((int)limit.TotalSeconds).ToString(CultureInfo.InvariantCulture) + " ثانية", sw.ElapsedMilliseconds);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
#pragma warning disable CA1031 // the whole point: any failure of a part is reported, never thrown
        catch (Exception e)
        {
            return new SelfCheck(key, title, CheckState.Fail, e.GetType().Name + ": " + e.Message, sw.ElapsedMilliseconds);
        }
#pragma warning restore CA1031
    }

    /// <summary>0 when nothing failed, 1 otherwise (a Warn is about the PC, not the program).</summary>
    public static int ExitCode(SelfTestReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        return report.Checks.Count > 0 && report.Checks.All(c => c.State != CheckState.Fail) ? 0 : 1;
    }

    public static string Summary(SelfTestReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        static string N(int n) => n.ToString(CultureInfo.InvariantCulture);
        return "نجح " + N(report.Checks.Count(c => c.State == CheckState.Ok))
             + " · تنبيه " + N(report.Checks.Count(c => c.State == CheckState.Warn))
             + " · فشل " + N(report.Checks.Count(c => c.State == CheckState.Fail));
    }

    /// <summary>The report as plain text, one line per check.</summary>
    public static string Text(SelfTestReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        var sb = new StringBuilder();
        sb.Append("ALYMAN v").Append(report.Version).Append("  فحص ذاتي  ").AppendLine(report.At.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
        foreach (var c in report.Checks)
            sb.Append(Mark(c.State)).Append(' ').Append(c.Title).Append(": ").Append(c.Detail)
              .Append("  (").Append(c.Ms.ToString(CultureInfo.InvariantCulture)).AppendLine(" ms)");
        sb.AppendLine(Summary(report));
        return sb.ToString();
    }

    public static string Mark(CheckState s) => s switch { CheckState.Ok => "✔", CheckState.Warn => "⚠", _ => "✖" };
}

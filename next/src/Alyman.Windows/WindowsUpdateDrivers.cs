using System.Runtime.InteropServices;
using Alyman.Core;
using Alyman.Core.Pc;
using Microsoft.CSharp.RuntimeBinder;
using Microsoft.Win32;

namespace Alyman.Windows;

/// <summary>
/// Official drivers from Microsoft Update, through the Windows Update Agent (the same COM API Windows Update uses).
/// Only updates whose hardware ID is one of this device's own IDs are downloaded; nothing else is touched.
/// </summary>
public static class WindowsUpdateDrivers
{
    private const string Searching = @"SOFTWARE\Microsoft\Windows\CurrentVersion\DriverSearching";

    /// <summary>What Windows Update had for this PC when it was last asked. One search takes a minute or two and answers for every device that was there.</summary>
    private sealed record Answer(DateTime At, HashSet<string> Devices, List<string> Offers);

    private static Answer? _answer;

    /// <summary>Installs the matching drivers. Returns how many installed, 0 for none found, -1 when Windows Update could not be asked.</summary>
    /// <param name="instanceId">The device: it is not asked about twice in ten minutes.</param>
    public static Task<int> InstallForAsync(string instanceId, IReadOnlyList<string> ids, IJobLog log, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(ids);
        ArgumentNullException.ThrowIfNull(log);
        if (Volatile.Read(ref _answer) is { } a && DateTime.UtcNow - a.At is var age && age >= TimeSpan.Zero && age < TimeSpan.FromMinutes(10)
            && a.Devices.Contains(instanceId) && !a.Offers.Any(o => AutoHeal.WuMatches(o, ids)))
            return Task.FromResult(0);
        return InBackground(() => Run(ids, log), log, ct);
    }

    /// <summary>One Windows Update search or install at a time, in this whole program.</summary>
    private static readonly object Gate = new();

    /// <summary>
    /// Runs Windows Update work on a worker thread. The agent cannot be interrupted once it searches, so a stop
    /// ends the job at once but the work finishes in the background; the log says so, and the next Windows Update
    /// job waits for it (see <see cref="WithDriverSearch"/>) instead of running beside it.
    /// </summary>
    internal static async Task<T> InBackground<T>(Func<T> work, IJobLog log, CancellationToken ct)
    {
        try { return await Task.Run(work, CancellationToken.None).WaitAsync(ct).ConfigureAwait(false); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            log.Write(LogKind.Note, "  ويندوز أبديت ما بيوقف بالنص: رح يكمّل الخطوة يلي بلّش فيها بالخلفية، وأي مهمة ويندوز أبديت جاية بتستنّاه يخلص");
            throw;
        }
    }

    private static int Run(IReadOnlyList<string> ids, IJobLog log) => WithDriverSearch(() => Ask(ids, log), -1, log);

    /// <summary>
    /// Runs <paramref name="body"/> with "search Windows Update for drivers" on (the agent returns no drivers at all
    /// without it); the old value comes back after. <paramref name="failed"/> is returned when the agent cannot be asked.
    /// </summary>
    internal static T WithDriverSearch<T>(Func<T> body, T failed, IJobLog log)
    {
        // two runs side by side would also undo each other's SearchOrderConfig in the middle of a search
        if (!Monitor.TryEnter(Gate))
        {
            log.Write(LogKind.Note, "  ويندوز أبديت لسّا مشغول بمهمة سابقة، عم استنّاه يخلص…");
            Monitor.Enter(Gate);
        }
        try { return SearchOn(body, failed, log); }
        finally { Monitor.Exit(Gate); }
    }

    private static T SearchOn<T>(Func<T> body, T failed, IJobLog log)
    {
        object? old = null;
        bool changed = false;
        try
        {
            using (var k = Registry.LocalMachine.OpenSubKey(Searching, writable: true))
            {
                old = k?.GetValue("SearchOrderConfig");
                if (k is not null && old is not 1) { k.SetValue("SearchOrderConfig", 1, RegistryValueKind.DWord); changed = true; }
            }
            return body();
        }
        catch (Exception e) when (e is COMException or RuntimeBinderException or InvalidCastException or UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            log.Write(LogKind.Note, "  ما قدرت أسأل ويندوز أبديت: " + e.Message);
            return failed;
        }
        finally
        {
            if (changed)
            {
                try
                {
                    using var k = Registry.LocalMachine.OpenSubKey(Searching, writable: true);
                    if (old is null) k?.DeleteValue("SearchOrderConfig", throwOnMissingValue: false);
                    else k?.SetValue("SearchOrderConfig", old, RegistryValueKind.DWord);
                }
                catch (Exception e) when (e is UnauthorizedAccessException or System.Security.SecurityException or IOException) { }
            }
        }
    }

    private static int Ask(IReadOnlyList<string> ids, IJobLog log)
    {
        var sessionType = Type.GetTypeFromProgID("Microsoft.Update.Session");
        var collType = Type.GetTypeFromProgID("Microsoft.Update.UpdateColl");
        if (sessionType is null || collType is null) return -1;
        dynamic session = Activator.CreateInstance(sessionType)!;
        dynamic want = Activator.CreateInstance(collType)!;
        log.Write(LogKind.Progress, "البحث بويندوز أبديت (ممكن ياخد دقيقة أو دقيقتين)…");
        var there = DeviceProps.PresentIds().ToHashSet(StringComparer.OrdinalIgnoreCase);
        dynamic found = session.CreateUpdateSearcher().Search("IsInstalled=0 and Type='Driver'");
        int count = (int)found.Updates.Count;
        var offers = new List<string>();
        for (int i = 0; i < count; i++)
        {
            dynamic u = found.Updates[i];
            string hw = Convert.ToString(u.DriverHardwareID, System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;
            offers.Add(hw);
            if (!AutoHeal.WuMatches(hw, ids)) continue;
            log.Write(LogKind.Ok, "  تعريف رسمي من مايكروسوفت: " + (string)u.Title);
            if (!(bool)u.EulaAccepted) u.AcceptEula();       // Windows does not download it before
            want.Add(u);
        }
        if ((int)found.ResultCode == 2) Volatile.Write(ref _answer, new Answer(DateTime.UtcNow, there, offers));      // only an answer that is complete
        if ((int)want.Count == 0) return 0;

        log.Write(LogKind.Progress, "تنزيل التعريف الرسمي…");
        dynamic downloader = session.CreateUpdateDownloader();
        downloader.Updates = want;
        downloader.Download();
        log.Write(LogKind.Progress, "تثبيت…");
        dynamic installer = session.CreateUpdateInstaller();
        installer.Updates = want;
        dynamic result = installer.Install();
        int code = (int)result.ResultCode;   // 2 succeeded, 3 succeeded with errors
        if (code is 2 or 3) return (int)want.Count;
        log.Write(LogKind.Warn, "  ويندوز أبديت رجّع النتيجة " + code.ToString(System.Globalization.CultureInfo.InvariantCulture));
        return 0;
    }
}

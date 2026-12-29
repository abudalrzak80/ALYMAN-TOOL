using System.Text;
using System.Text.Json;
using Alyman.Core;
using Alyman.Core.Devices;
using Alyman.Core.Drivers;
using Alyman.Core.Link;
using Alyman.Core.Pc;
using Alyman.Core.Phone;
using Alyman.Core.Reports;
using Alyman.Windows;

namespace Alyman.App;

/// <summary>What the link needs from the program.</summary>
/// <param name="Ask">Shows the question on the screen and gives the answer.</param>
/// <param name="Run">Runs one of the program's jobs to its end. Throws <see cref="JobRunsException"/> while another one runs.</param>
/// <param name="Job">The title of the job that runs now, or null.</param>
/// <param name="Restart">Starts ALYMAN again (into its new version).</param>
/// <param name="Settled">A repair and the answer about it are over: what waited for that may go on.</param>
internal sealed record LinkHost(Func<IReadOnlyList<LinkFix>, Task<Consent>> Ask, Func<string, string, string, IJobLog, Task<JobResult>> Run,
    Func<string?> Job, Action Restart, Action Settled, UpdateService Updates);

/// <summary>
/// «الربط مع Claude»: Claude's app on this PC may ask what is wrong, and ask for one of ALYMAN's own repairs, which the
/// technician then allows with a click. Off until it is switched on. It never watches by itself: it answers when asked.
/// No customer names, no IMEI, no phone serials go through it (see <see cref="ReportScrub"/>).
/// </summary>
internal sealed class ClaudeLink : IDisposable
{
    /// <summary>After a repair, Claude has this long to fetch the result before a waiting update may restart ALYMAN.</summary>
    private static readonly TimeSpan Fetch = TimeSpan.FromSeconds(90);

    private readonly string _station;
    private readonly LinkHost _host;
    private readonly McpServer _server;
    private readonly FixRun _fixes;
    private readonly SemaphoreSlim _turn = new(1, 1);
    private readonly object _gate = new();
    private LinkPipe? _pipe;
    private bool _on, _disposed;
    private string _why = string.Empty;
    private DateTime? _last, _seen;
    private int _count;
    private long _busyUntil;
    private Task<SelfTestReport>? _test;
    private long _testAt;

    public ClaudeLink(string station, LinkHost host)
    {
        _station = station;
        _host = host;
        _server = new McpServer(AppUpdate.Current.ToString(3), CallAsync, Met);
        _fixes = new FixRun(AskAsync, RunAsync);
    }

    private string Folder => Path.Combine(_station, "Claude");
    private string McpJson => Path.Combine(_station, ".mcp.json");

    /// <summary>A repair Claude asked for waits, runs, or has just ended: ALYMAN must not restart itself now.</summary>
    public bool Engaged => _fixes.Active || Environment.TickCount64 < Interlocked.Read(ref _busyUntil);

    // ---------- on and off ----------

    /// <summary>At the program's start: opens the link when it was switched on.</summary>
    public void StartIfOn()
    {
        var settings = AppSettings.Read(_station);
        if (settings.ClaudeLink != true) return;
        lock (_gate) { _on = true; _seen ??= settings.ClaudeSeen; }
        Open();
    }

    public object Status()
    {
        bool claude = ClaudeApp.Find() is not null;
        lock (_gate)
            return new { on = _on, open = _pipe is not null, why = _why, seen = _seen, last = _last, count = _count, file = Path.Combine(Folder, LinkFiles.BundleName), claude };
    }

    /// <summary>Claude's side came through: what tells the technician that the extension is in and works.</summary>
    private void Met(string client)
    {
        var now = DateTime.UtcNow;
        bool first;
        lock (_gate)
        {
            first = _seen is null || now - _seen > TimeSpan.FromDays(1);
            _seen = now;
        }
        if (!first) return;
        AppLog.Info("الربط مع Claude وصل" + (client.Length > 0 ? ": " + LinkReport.Line(client, 40) : string.Empty));
        AppSettings.Change(_station, s => s with { ClaudeSeen = now });
    }

    public object Set(bool on)
    {
        AppSettings.Change(_station, s => on ? s with { ClaudeLink = true } : s with { ClaudeLink = false, ClaudeSeen = null });
        lock (_gate) { _on = on; _why = string.Empty; if (!on) _seen = null; }
        if (on) Open();
        else
        {
            LinkPipe? pipe;
            lock (_gate) { pipe = _pipe; _pipe = null; }
            pipe?.Dispose();
            RemoveFiles();
        }
        AppLog.Info(on ? "الربط مع Claude انشغل" : "الربط مع Claude انطفى");
        return Status();
    }

    private void Open()
    {
        lock (_gate)
        {
            if (_disposed || !_on || _pipe is not null) return;
            _why = WriteFiles() ?? string.Empty;
            string why = string.Empty;
            // right after an update the old copy may still hold the name for a moment
            for (int i = 0; i < 10; i++)
            {
                var pipe = new LinkPipe(LinkPipe.Name, _server.AnswerAsync);
                if (pipe.Start()) { _pipe = pipe; return; }
                why = pipe.Why;
                pipe.Dispose();
                Thread.Sleep(300);
            }
            AppLog.Error("الربط مع Claude ما انفتح: " + why);
            _why = "اسم الوصلة محجوز من برنامج تاني. أعد تشغيل الكمبيوتر وجرّب";
        }
    }

    /// <summary>The helper for Claude's side, written only when it differs. Null when all is well, else why not.</summary>
    private string? WriteFiles()
    {
        try
        {
            Directory.CreateDirectory(Folder);
            Put(Path.Combine(Folder, LinkFiles.BundleName), LinkFiles.Bundle());
            Put(Path.Combine(Folder, LinkFiles.ScriptName), LinkFiles.Script());
            Put(Path.Combine(Folder, LinkFiles.OfflineName), LinkFiles.Offline());
            string powershell = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
            string? json = LinkFiles.AddToMcpJson(File.Exists(McpJson) ? File.ReadAllText(McpJson, Encoding.UTF8) : null, powershell, Path.Combine(Folder, LinkFiles.ScriptName));
            if (json is null) AppLog.Warn("الربط مع Claude: ملف .mcp.json مو مفهوم، فما انلمس");
            else Put(McpJson, new UTF8Encoding(false).GetBytes(json));
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("ملفات الربط مع Claude: " + e.Message);
            return "ما قدرت اكتب ملفات الربط بمجلد البرنامج";
        }
    }

    private static void Put(string path, byte[] bytes)
    {
        if (File.Exists(path) && new FileInfo(path).Length == bytes.Length && File.ReadAllBytes(path).AsSpan().SequenceEqual(bytes)) return;
        File.WriteAllBytes(path + ".tmp", bytes);
        File.Move(path + ".tmp", path, overwrite: true);
    }

    /// <summary>Only what the program wrote itself; another entry in .mcp.json stays.</summary>
    private void RemoveFiles()
    {
        try
        {
            foreach (string f in new[] { LinkFiles.BundleName, LinkFiles.ScriptName, LinkFiles.OfflineName, ClaudeApp.ShortcutName }) File.Delete(Path.Combine(Folder, f));
            if (Directory.Exists(Folder) && !Directory.EnumerateFileSystemEntries(Folder).Any()) Directory.Delete(Folder);
            if (!File.Exists(McpJson) || LinkFiles.TakeFromMcpJson(File.ReadAllText(McpJson, Encoding.UTF8)) is not { } rest) return;
            if (rest.Length == 0) File.Delete(McpJson);
            else Put(McpJson, new UTF8Encoding(false).GetBytes(rest));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { AppLog.Warn("ملفات الربط مع Claude: " + e.Message); }
    }

    /// <summary>Switches the link on and hands the extension to Claude's app, which then asks its user to install it.</summary>
    public async Task<ClaudeGiven> InstallAsync(CancellationToken ct)
    {
        if (!Volatile.Read(ref _on)) Set(true);
        string file = Path.Combine(Folder, LinkFiles.BundleName);
        if (!File.Exists(file)) throw new BridgeException(_why.Length > 0 ? _why : "ملف الربط مو موجود");
        var given = await ClaudeApp.GiveAsync(file, ct).ConfigureAwait(false);
        AppLog.Info("إضافة Claude: " + given switch { ClaudeGiven.Given => "انبعتت لتطبيق Claude", ClaudeGiven.NoApp => "تطبيق Claude مو موجود على هالكمبيوتر", _ => "ما انبعتت" });
        return given;
    }

    public void Dispose()
    {
        lock (_gate) { _disposed = true; _pipe?.Dispose(); _pipe = null; }
    }

    // ---------- what Claude asks ----------

    private async Task<LinkAnswer> CallAsync(string tool, JsonElement args, CancellationToken ct)
    {
        lock (_gate) { _last = DateTime.Now; _seen = DateTime.UtcNow; _count++; }
        AppLog.Info("Claude طلب: " + LinkTools.Find(tool)!.Title);
        if (tool == LinkTools.Job) return Clean(await JobAsync(ct).ConfigureAwait(false));
        // one after the other: two apps asking together never make the PC read everything twice at once
        await _turn.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            using var activity = Doing.Begin("جواب لـ Claude: " + LinkTools.Find(tool)!.Title);
            switch (tool)
            {
                case LinkTools.Check: return Clean(new LinkAnswer(LinkReport.Text(await FactsAsync(ct).ConfigureAwait(false))));
                case LinkTools.Log: return Clean(await Task.Run(() => ReadLog(args), ct).ConfigureAwait(false));
                case LinkTools.SelfTest: return Clean(await SelfTestAsync(ct).ConfigureAwait(false));
                default:
                    if (await StartFixAsync(args, ct).ConfigureAwait(false) is { } refused) return Clean(refused);
                    break;
            }
        }
        finally { _turn.Release(); }
        return Clean(await JobAsync(ct).ConfigureAwait(false));       // the question is on the screen: others may ask meanwhile
    }

    private static LinkAnswer Clean(LinkAnswer a) => a with { Text = ReportScrub.Clean(a.Text, Environment.MachineName) };

    /// <summary>A slow PC may need longer than one call may wait: the test goes on, and the next call gets it.</summary>
    private async Task<LinkAnswer> SelfTestAsync(CancellationToken ct)
    {
        if (_test is null || _test.IsCompleted && Environment.TickCount64 - _testAt > 120_000)
        {
            _testAt = Environment.TickCount64;
            _test = Task.Run(() => SelfTestRunner.RunAsync(_station));
        }
        try { return new LinkAnswer(SelfTest.Text(await _test.WaitAsync(TimeSpan.FromSeconds(LinkTools.MaxWaitSeconds), ct).ConfigureAwait(false)).TrimEnd()); }
        catch (TimeoutException) { return new LinkAnswer("الفحص لسا عم يمشي: اطلب alyman_selftest مرة تانية"); }
    }

    private LinkAnswer ReadLog(JsonElement args)
    {
        int count = Number(args, "lines", 60, 1, 200), ago = Number(args, "days_ago", 0, 0, FileLog.KeepDays - 1);
        bool problems = args.ValueKind == JsonValueKind.Object && args.TryGetProperty("problems_only", out var p) && p.ValueKind == JsonValueKind.True;
        var day = DateTime.Today.AddDays(-ago);
        var lines = DayLines(day);
        string text = LogDigest.Tail(lines, count, problems);
        return new LinkAnswer("سجل " + day.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) + (text.Length == 0 ? ": ما في سطور" : "\n" + text));
    }

    private static int Number(JsonElement args, string name, int otherwise, int min, int max) =>
        args.ValueKind == JsonValueKind.Object && args.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int n) ? Math.Clamp(n, min, max) : otherwise;

    /// <summary>The log of one day as it is now (today's is being written).</summary>
    private List<string> DayLines(DateTime day)
    {
        var lines = new List<string>();
        string file = new FileLog(AppLog.Folder ?? Path.Combine(_station, "logs")).FileFor(day);
        if (!File.Exists(file)) return lines;
        using var s = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var r = new StreamReader(s, Encoding.UTF8);
        while (r.ReadLine() is { } line) lines.Add(line);
        return lines;
    }

    // ---------- repairs ----------

    /// <summary>Puts the question on the screen; an answer only when that was refused.</summary>
    private async Task<LinkAnswer?> StartFixAsync(JsonElement args, CancellationToken ct)
    {
        var ids = args.ValueKind == JsonValueKind.Object && args.TryGetProperty("fixes", out var a) && a.ValueKind == JsonValueKind.Array
            ? a.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).Take(12).ToList() : [];
        if (ids.Count == 0) return new LinkAnswer("لازم تحط إصلاح واحد عالأقل من القائمة يلي بيعطيها alyman_check", true);
        if (_fixes.Active) return new LinkAnswer("في إصلاح قبلو لسا ما خلص: استعمل alyman_job", true);
        if (FlashingNow() is { } busy) return new LinkAnswer(busy, true);
        if (_host.Job() is { } job) return new LinkAnswer("اليمان عم يعمل مهمة هلّق: " + LinkReport.Line(job) + ". استنّى لتخلص وجرّب من جديد", true);
        var (fixes, unknown) = LinkReport.Choose(await FactsAsync(ct).ConfigureAwait(false), ids);
        if (unknown.Count > 0)
            return new LinkAnswer("ما انعمل شي. هدول مو بالقائمة هلّق: " + string.Join("، ", unknown) + ". اعمل alyman_check من جديد وخود الأرقام منه (ممكن الجهاز انفصل أو تصلّح)", true);
        ct.ThrowIfCancellationRequested();
        Interlocked.Exchange(ref _busyUntil, Environment.TickCount64 + 60_000);       // no gap before the repair counts as active
        if (!_fixes.Start(fixes)) return new LinkAnswer("في إصلاح قبلو لسا ما خلص: استعمل alyman_job", true);
        _ = SettleAsync();
        return null;
    }

    private Task<LinkAnswer> JobAsync(CancellationToken ct) => _fixes.StateAsync(TimeSpan.FromSeconds(LinkTools.MaxWaitSeconds), ct);

    /// <summary>An update that waited for the repair goes on once Claude had time to read how it ended.</summary>
    private async Task SettleAsync()
    {
        while (_fixes.Active)
        {
            Interlocked.Exchange(ref _busyUntil, Environment.TickCount64 + 60_000);
            await Task.Delay(1000).ConfigureAwait(false);
        }
        Interlocked.Exchange(ref _busyUntil, Environment.TickCount64 + (long)Fetch.TotalMilliseconds);
        await Task.Delay(Fetch + TimeSpan.FromSeconds(1)).ConfigureAwait(false);
        if (!Engaged) _host.Settled();
    }

    private static string? FlashingNow() => ToolLauncher.IsQuiet
        ? "أداة تفليش شغّالة هلّق (" + LinkReport.Line(string.Join("، ", ToolLauncher.Names)) + ")، واليمان ما بيلمس التعاريف وقتها حتى ما يقطع شغلها. سكّرها وبعدين اطلب الإصلاح"
        : null;

    private async Task<Consent> AskAsync(IReadOnlyList<LinkFix> fixes)
    {
        string what = string.Join("، ", fixes.Select(f => f.Id));
        AppLog.Info("Claude طلب إصلاح، وعم نسأل صاحب المحل: " + what);
        var answer = await _host.Ask(fixes).ConfigureAwait(false);
        AppLog.Info("إصلاح Claude: " + answer switch { Consent.Yes => "انوافق عليه", Consent.No => "انرفض", _ => "ما حدا جاوب" } + ": " + what);
        return answer;
    }

    private async Task<JobResult> RunAsync(LinkFix fix, IJobLog log)
    {
        if (fix.Task == "update")
        {
            log.Write(LogKind.Info, "اليمان بيعيد تشغيل حاله بعد كم ثانية على النسخة الجديدة");
            _ = Task.Run(async () => { await Task.Delay(TimeSpan.FromSeconds(5)).ConfigureAwait(false); if (_host.Job() is null) _host.Restart(); });
            return JobResult.Done(true);
        }
        for (int i = 0; ; i++)
        {
            // a flashing tool may have been opened while the question was on the screen
            if (FlashingNow() is { } busy) { log.Write(LogKind.Bad, busy); return JobResult.Done(false); }
            try { return await _host.Run(fix.Task, fix.Arg, "Claude: " + fix.Title, log).ConfigureAwait(false); }
            catch (JobRunsException) when (i < 60) { await Task.Delay(1000).ConfigureAwait(false); }      // one of ALYMAN's own started meanwhile
        }
    }

    // ---------- the facts ----------

    /// <summary>
    /// Everything read now, each part by itself: one that fails or hangs is named, and the rest is still told.
    /// </summary>
    private async Task<LinkFacts> FactsAsync(CancellationToken ct)
    {
        var unread = new System.Collections.Concurrent.ConcurrentQueue<string>();
        async Task<T> Read<T>(string what, T otherwise, Func<Task<T>> read)
        {
            try { return await Task.Run(read, ct).WaitAsync(TimeSpan.FromSeconds(18), ct).ConfigureAwait(false); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
#pragma warning disable CA1031 // named in the answer and written down
            catch (Exception e)
            {
                AppLog.Warn("جواب لـ Claude، ما انقرأ «" + what + "»: " + e.GetType().Name + ": " + e.Message);
                unread.Enqueue(what);
                return otherwise;
            }
#pragma warning restore CA1031
        }
        static Func<Task<T>> Now<T>(Func<T> f) => () => Task.FromResult(f());

        var windows = Read("نسخة ويندوز", string.Empty, Now(() => FlashReadiness.Name(WindowsReadiness.Read())));
        var phones = Read<IReadOnlyList<LinkPhone>>("الجوالات", [], Now(Phones));
        var problems = Read("مدير الأجهزة", [], Now(PcInfo.Problems));
        var needs = Read<IReadOnlyList<NeededDriver>>("التعاريف الناقصة", [], Now(() => (IReadOnlyList<NeededDriver>)AutoHealer.Needs(_station)));
        var swaps = Read<IReadOnlyList<LinkSwap>>("حارس التعاريف", [], Now(() => (IReadOnlyList<LinkSwap>)GuardStore.Rows(_station).Where(r => r.State == "replaced")
            .Select(r => new LinkSwap(r.Entry.Key, r.Entry.Label, r.Entry.Description + " (" + r.Entry.Provider + ")", r.NowDescription + " (" + r.NowProvider + ")")).ToList()));
        var modes = Read<IReadOnlyList<string>>("أوضاع الجوال", [], Now(() => (IReadOnlyList<string>)ModeDriverStore.Status().Where(m => !m.Ready).Select(m => m.PackName + " " + m.Label).ToList()));
        var families = Read<IReadOnlyList<LinkFamily>>("تعاريف الشركات", [], async () => DriverHealth.Evaluate(await DriverStore.ReadAsync(ct).ConfigureAwait(false))
            .Where(r => !r.Ok && !r.InfoOnly).Select(r => new LinkFamily(r.Key, r.Title, r.Detail, DriverInstallPlan.For(r.Key) is { Method: not InstallMethod.WithTool })).ToList());
        var adb = Read("أدوات ADB", true, async () => (await AdbClient.LocateAsync(_station, ct).ConfigureAwait(false)).AdbPath is not null);
        // its title only: the words name the technician's disk
        var backup = Read("نسخة المحل", string.Empty, Now(() => ShopBackupStore.State(_station) is { Level: not (BackupLevel.Good or BackupLevel.Off) } s ? s.Title : string.Empty));
        var old = Read("سياسة ويندوز للتعاريف", string.Empty, async () => await DriverPolicyStore.ReportAsync(_station, ct).ConfigureAwait(false) is var p ? Alyman.Core.Drivers.DriverPolicy.Fact(p.Look.Mode, p.Drivers) : string.Empty);
        var logs = Read<(IReadOnlyList<LogNote>, (int, long, int))>("سجل اليمان", ([], default), Now(Logs));

        var (notes, stalls) = await logs.ConfigureAwait(false);
        return new LinkFacts
        {
            Version = AppUpdate.Current.ToString(3), Windows = await windows.ConfigureAwait(false), UpdateWords = _host.Updates.LastWords, UpdateReady = _host.Updates.ReadyVersion,
            AutoHeal = AppSettings.Read(_station).AutoHeal != false, FlashTools = ToolLauncher.IsQuiet ? ToolLauncher.Names : [], Job = _host.Job(), AdbReady = await adb.ConfigureAwait(false), Backup = await backup.ConfigureAwait(false), OldDrivers = await old.ConfigureAwait(false),
            Phones = await phones.ConfigureAwait(false), Problems = await problems.ConfigureAwait(false), Needs = await needs.ConfigureAwait(false), Swaps = await swaps.ConfigureAwait(false),
            MissingModes = await modes.ConfigureAwait(false), Families = await families.ConfigureAwait(false), Stalls = stalls, Notes = notes, Unread = unread.ToList(),
        };
    }

    /// <summary>One row for each plugged phone (all its USB parts together), without a word about whose it is.</summary>
    private static IReadOnlyList<LinkPhone> Phones()
    {
        var all = UsbScanner.Scan();
        var parts = all.Where(d => d.Phone is { Brand: not "UsbDk" }).ToList();
        var notPhones = UsbLinkReader.NotPhones(parts.Select(p => p.InstanceId));
        var working = all.Where(d => d.DriverOk).Select(d => d.InstanceId).ToList();
        return parts.GroupBy(p => UsbLinkAdvice.PhoneKey(p.InstanceId) ?? p.InstanceId, StringComparer.OrdinalIgnoreCase)
            .Where(g => !notPhones.Contains(g.Key))
            .Select(g => new LinkPhone(g.First().Phone!.Label, g.Select(p => p.Model).FirstOrDefault(m => m.Length > 0) ?? string.Empty,
                g.Where(p => p.ErrorCode != 0 && DeviceProblem.Triage(p.InstanceId, p.Name, [], working) is null).Select(p => p.ErrorCode).FirstOrDefault(),
                g.Select(p => p.ComPort).FirstOrDefault(c => c.Length > 0) ?? string.Empty))
            .ToList();
    }

    private (IReadOnlyList<LogNote>, (int, long, int)) Logs()
    {
        var days = Enumerable.Range(0, 7).Select(i => DateTime.Today.AddDays(-i)).Select(d => (Day: d, Lines: DayLines(d))).ToList();
        var now = DateTime.Now;
        return (LogDigest.Notes(days.Take(3).SelectMany(d => d.Lines.Select(l => (d.Day, l))), now.AddDays(-2), 8), StallMeter.Count(days.SelectMany(d => d.Lines)));
    }
}

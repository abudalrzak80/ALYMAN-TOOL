using System.Text.Json;
using System.Text.Json.Serialization;
using System.Collections.Concurrent;
using System.Diagnostics;
using Alyman.Core;
using Alyman.Core.Drivers;
using Alyman.Core.Pc;
using Alyman.Core.Phone;
using Alyman.Core.Programs;
using Alyman.Core.Reports;
using Alyman.Windows;

namespace Alyman.App;

/// <summary>
/// The page asks, the bridge answers. Messages are JSON over WebView2 postMessage:
/// no HTTP server and no open port. Request {id, cmd, args}; reply {id, ok, data} or {id, ok:false, error}.
/// </summary>
internal sealed class Bridge : IDisposable
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly string _stationRoot;
    private readonly Action<string> _push;
    private readonly Action _restart;
    private readonly Action<string> _openCopy;
    private readonly UpdateService _updates;
    private readonly SemaphoreSlim _adbLock = new(1, 1);
    private readonly ConcurrentDictionary<string, byte> _openable = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _jobGate = new();
    private readonly ConcurrentDictionary<string, PhoneCard> _cards = new(StringComparer.Ordinal);
    private IReadOnlyList<CleanItem> _clean = [];
    private AdbClient? _adb;
    private CancellationTokenSource? _job;
    private int _jobId;
    private string _jobTitle = string.Empty;
    private readonly Func<string?>? _pickExe;
    private readonly JobPanel _panel = new();

    /// <summary>The page has loaded and listens: the host sends it the last state of everything.</summary>
    public event Action? PageReady;

    /// <summary>A job ended (the engine may have another one waiting).</summary>
    public event Action? JobEnded;

    /// <summary>The technician switched «تعريف تلقائي».</summary>
    public event Action<bool>? AutoHealChanged;

    /// <summary>«نسخة المحل الأسبوعية», given by the window once both exist.</summary>
    public WeeklyCopy? Weekly { private get; set; }
    public PolicyWatch? Policy { private get; set; }

    /// <summary>«الربط مع Claude», given by the window once both exist.</summary>
    public ClaudeLink? Link { get; set; }

    /// <summary>A job (driver install, repair…) is running now.</summary>
    public bool Busy { get { lock (_jobGate) return _job is not null; } }

    /// <param name="push">Sends an event to the page (job lines, job end). Must be safe to call from any thread.</param>
    /// <param name="restart">Starts the app again (after an update was installed).</param>
    /// <param name="openCopy">Closes this program and opens the copy at that path (the kit's program, once it is in its place on the PC).</param>
    /// <param name="updates">The silent update, for the About page.</param>
    /// <param name="pickExe">Shows Windows' own file picker for an .exe on the window's thread; null when cancelled.</param>
    public Bridge(string stationRoot, Action<string> push, Action restart, Action<string> openCopy, UpdateService updates, Func<string?>? pickExe = null)
    {
        _pickExe = pickExe;
        _updates = updates;
        _stationRoot = stationRoot;
        _push = push;
        _restart = restart;
        _openCopy = openCopy;
    }

    public void Dispose()
    {
        lock (_jobGate) { _job?.Cancel(); _job?.Dispose(); _job = null; }
        _adbLock.Dispose();
    }

    private async Task<AdbClient> AdbAsync(CancellationToken ct)
    {
        await _adbLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            // look again while adb is missing: the technician may add platform-tools without restarting the app
            if (_adb is null || _adb.AdbPath is null) _adb = await AdbClient.LocateAsync(_stationRoot, ct).ConfigureAwait(false);
            return _adb;
        }
        finally { _adbLock.Release(); }
    }

    /// <summary>Handles one request and returns the reply JSON. Never throws.</summary>
    public async Task<string> HandleAsync(string requestJson, CancellationToken ct)
    {
        int id = 0;
        try
        {
            using var doc = JsonDocument.Parse(requestJson);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return Fail(0, "طلب غير صالح");
            if (root.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.Number) id = idEl.GetInt32();
            string cmd = root.TryGetProperty("cmd", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString()! : string.Empty;
            root.TryGetProperty("args", out var args);
            object? data = cmd switch
            {
                "page.ready" => Ready(),
                "settings.set" => SetSettings(args),
                "app.info" => new
                {
                    version = typeof(Bridge).Assembly.GetName().Version?.ToString(3),
                    machine = Environment.MachineName,
                    os = Environment.OSVersion.VersionString,
                    station = _stationRoot,
                },
                "usb.scan" => await Task.Run(UsbScanner.Scan, ct).ConfigureAwait(false),
                "phone.list" => await PhoneListAsync(ct).ConfigureAwait(false),
                "phone.read" => await ReadCardAsync(args, ct).ConfigureAwait(false),
                "report.phone" => await PhoneReportAsync(args, ct).ConfigureAwait(false),
                "backup.list" => await Task.Run(() => DriverBackupStore.List(_stationRoot), ct).ConfigureAwait(false),
                "fastboot.read" => await (await AdbAsync(ct).ConfigureAwait(false)).ReadFastbootAsync(Serial(args), ct).ConfigureAwait(false),
                "drivers.health" => DriverHealth.Evaluate(await DriverStore.ReadAsync(ct).ConfigureAwait(false)).Select(r => new
                {
                    r.Key, r.Title, r.Description, r.Ok, r.InfoOnly, r.Detail,
                    install = DriverInstallPlan.For(r.Key) is { Method: not InstallMethod.WithTool } p ? p.Method.ToString() : null,
                }).ToList(),
                "pc.info" => await Task.Run(() =>
                {
                    using var activity = Doing.Begin("قراءة العتاد والأقراص");
                    var i = PcInfo.Read();
                    var links = PcDrivers.VendorLinks(i);
                    foreach (var l in links) _openable["url|" + l.Url] = 0;
                    return new { info = i, advice = i.Advice(), links };
                }, ct).ConfigureAwait(false),
                "all.look" => await Task.Run(AllLook, ct).ConfigureAwait(false),
                "pcdrivers.list" => new
                {
                    scanned = PcDriverUpdates.Scanned,
                    left = PcDriverUpdates.Unserved,
                    rows = PcDriverUpdates.Last.Select(u => new
                    {
                        u.Id, u.Title, cls = u.ClassName, u.Manufacturer, u.Device, u.CurrentVersion, u.CurrentDate, u.NewVersion, u.NewDate, u.Bytes,
                        advice = u.Advice.ToString(), u.Why, source = u.Source.ToString(),
                    }).ToList(),
                },
                "clean.scan" => await CleanScanAsync(ct).ConfigureAwait(false),
                "pc.readiness" => await Task.Run(() =>
                {
                    var f = WindowsReadiness.Read();
                    bool? signed = AppUpdate.ExePath is { } exe ? CatalogSignature.TrustedFile(exe) : null;
                    return new { name = FlashReadiness.Name(f), rows = FlashReadiness.Evaluate(f, signed) };
                }, ct).ConfigureAwait(false),
                "pc.problems" => (await Task.Run(PcInfo.Problems, ct).ConfigureAwait(false))
                    .OrderBy(p => p.Minor is null ? 0 : 1)
                    .Select(p => new { p.Name, p.InstanceId, p.Code, p.Meaning, p.Fix, p.Phone, p.Minor, p.Blocked, maker = Alyman.Core.Devices.UsbIds.Default.Describe(p.InstanceId) }).ToList(),
                "needs.list" => Needs(),
                "needs.forget" => AutoHealer.ForgetNeed(_stationRoot, Str(args, "id")) ? new { } : throw new BridgeException("مش موجود بالقائمة"),
                "vault.list" => VaultStore.List(_stationRoot).Select(v => new { v.Name, signature = v.Signature.ToString(), words = VaultStore.SignatureWords(v.Signature), v.Ids, v.Files, v.AddedAt, v.Sample }).ToList(),
                "vault.inbox" => OpenInbox(),
                "backup.state" => await Task.Run(() => TheWeekly().State(), ct).ConfigureAwait(false),
                "backup.status" => await Task.Run(BackupStatus, ct).ConfigureAwait(false),
                "backup.choose" => await Task.Run(() => ChooseBackup(Str(args, "root")), ct).ConfigureAwait(false),
                "backup.set" => await Task.Run(() => SwitchBackup(args.ValueKind == JsonValueKind.Object && args.TryGetProperty("on", out var bk) && bk.ValueKind == JsonValueKind.True), ct).ConfigureAwait(false),
                "kit.targets" => await Task.Run(() => new { targets = ShopKitStore.KitTargets(), kits = ShopKitStore.Kits(), need = ShopKitStore.Need(_stationRoot), margin = ShopKit.Margin, perFile = ShopKitStore.PerFile }, ct).ConfigureAwait(false),
                "format.check" => await Task.Run(() => FormatStatusAsync(ct), ct).ConfigureAwait(false),
                "format.contents" => await Task.Run(() =>
                {
                    using var activity = Doing.Begin("حساب ملفات قرص ويندوز");
                    return FormatCheck.Look(_stationRoot, ct);
                }, ct).ConfigureAwait(false),
                "netstick.targets" => await Task.Run(() => new { targets = NetStickStore.Targets(), need = NetStickStore.Need() + NetStick.Margin, packages = NetPackages.All.Count }, ct).ConfigureAwait(false),
                "kit.status" => await Task.Run(KitStatus, ct).ConfigureAwait(false),
                "modes.status" => await Task.Run(ModeDriverStore.Status, ct).ConfigureAwait(false),
                "phone.identify" => Mtp.IsValidInstanceId(Str(args, "instanceId"))
                    ? IdentJson(Str(args, "instanceId"), await PhoneIdentityReader.AskAsync(_stationRoot, Str(args, "instanceId"), ct).ConfigureAwait(false))
                    : throw new BridgeException("جهاز غير صالح"),
                "phone.details" => Mtp.IsValidInstanceId(Str(args, "instanceId"))
                    ? await DetailsJsonAsync(Str(args, "instanceId"), ct).ConfigureAwait(false)
                    : throw new BridgeException("جهاز غير صالح"),
                "security.review" => await Task.Run(SecurityJson, ct).ConfigureAwait(false),
                "security.open" => OpenWindowsSecurity(),
                "guard.list" => await Task.Run(() => GuardStore.Rows(_stationRoot).Select(GuardJson).ToList(), ct).ConfigureAwait(false),
                "guard.forget" => GuardKey(args) is { } fk && GuardStore.Forget(_stationRoot, fk) ? new { } : throw new BridgeException("مش محفوظ بالحارس"),
                "guard.accept" => GuardKey(args) is { } ak && await Task.Run(() => GuardStore.Accept(_stationRoot, ak), ct).ConfigureAwait(false)
                    ? new { } : throw new BridgeException("الجوال مش موصول، أو تعريفه الحالي مش تعريف شركة"),
                "phone.shot" => await ScreenshotAsync(args, ct).ConfigureAwait(false),
                "phone.reboot" => await RebootAsync(args, ct).ConfigureAwait(false),
                "phone.shell" => await ShellAsync(args, ct).ConfigureAwait(false),
                "repair.list" => RepairTool.All,
                "tools.list" => ToolsJson(),
                "drivers.policy" => await PolicyJsonAsync(ct).ConfigureAwait(false),
                "policy.state" => ThePolicy().State(),
                "programs.list" => await Task.Run(ProgramsJson, ct).ConfigureAwait(false),
                "programs.state" => await Task.Run(ProgramsNotice, ct).ConfigureAwait(false),
                "programs.forget" => await Task.Run(() => { ProgramStore.Forget(_stationRoot); return ProgramsJson(); }, ct).ConfigureAwait(false),
                "jobs.list" => await Task.Run(() => JobsJson(args), ct).ConfigureAwait(false),
                "jobs.edit" => Empty(JobBookStore.ChangeByHand(_stationRoot, f => Alyman.Core.Reports.JobBook.Edit(f, Str(args, "id"), Str(args, "customer"), Str(args, "work"), Str(args, "price")))),
                "jobs.remove" => Empty(JobBookStore.ChangeByHand(_stationRoot, f => Alyman.Core.Reports.JobBook.Remove(f, Str(args, "id")))),
                "jobs.report" => await Task.Run(() => JobsReport(args), ct).ConfigureAwait(false),
                "jobs.export" => await Task.Run(() => ExportJobs(args), ct).ConfigureAwait(false),
                "tools.found" => await Task.Run(FoundTools, ct).ConfigureAwait(false),
                "tools.pick" => _pickExe?.Invoke() is { } picked ? Picked(picked) : new { path = string.Empty, name = string.Empty },
                "tools.save" => ShopTools.IsExePath(Str(args, "path")) && File.Exists(Str(args, "path"))
                    ? Saved(ShopToolStore.Change(_stationRoot, f => ShopTools.Add(f, Str(args, "name"), Str(args, "path"), Strs(args, "families"))))
                    : throw new BridgeException("اختار ملف exe موجود"),
                "tools.families" => Saved(ShopToolStore.Change(_stationRoot, f => ShopTools.SetFamilies(f, Str(args, "id"), Strs(args, "families")))),
                "tools.remove" => Saved(ShopToolStore.Change(_stationRoot, f => ShopTools.Remove(f, Str(args, "id")))),
                "tools.launch" => ShopToolStore.Read(_stationRoot).Tools.FirstOrDefault(t => t.Id == Str(args, "id")) is { } tool
                    ? (ToolLauncher.Launch(tool) is { } why ? throw new BridgeException("ما انفتحت: " + why) : Launched(tool))
                    : throw new BridgeException("الأداة مش بالقائمة"),
                "job.start" => StartJob(args),
                "job.stop" => StopJob(),
                "shell.open" => Open(args),
                "app.restart" => Restart(),
                "update.status" => _updates.Status(),
                "update.check" => await _updates.CheckNowAsync(ct).ConfigureAwait(false),
                "logs.open" => OpenLogs(),
                "link.status" => TheLink().Status(),
                "link.set" => await Task.Run(() => TheLink().Set(args.ValueKind == JsonValueKind.Object && args.TryGetProperty("on", out var on) && on.ValueKind == JsonValueKind.True), ct).ConfigureAwait(false),
                "link.install" => await Task.Run(() => InstallLinkAsync(ct), ct).ConfigureAwait(false),
                _ => throw new BridgeException("أمر غير معروف: " + cmd),
            };
            return JsonSerializer.Serialize(new { id, ok = true, data }, Json);
        }
        catch (OperationCanceledException) { return Fail(id, "أُلغي الطلب"); }
        catch (BridgeException e) { return Fail(id, e.Message); }
        catch (JsonException) { return Fail(id, "طلب غير صالح"); }
        catch (ShopFileBusyException e) { return Fail(id, e.Message); }
#pragma warning disable CA1031 // the page must always get an answer; the details go to the reply
        catch (Exception e)
        {
            AppLog.Error("أمر فشل: " + Trim(requestJson), e);
            return Fail(id, "خطأ غير متوقّع: " + e.Message);
        }
#pragma warning restore CA1031
    }

    private async Task<object> PhoneListAsync(CancellationToken ct)
    {
        var adb = await AdbAsync(ct).ConfigureAwait(false);
        var devices = await adb.DevicesAsync(ct).ConfigureAwait(false);
        var fastboot = await adb.FastbootDevicesAsync(ct).ConfigureAwait(false);
        return new { adbFound = adb.AdbPath is not null, adb = devices, fastboot, toolsReady = PlatformToolsStore.Ready(_stationRoot) };
    }

    // ---------- phone actions ----------

    private async Task<PhoneCard> ReadCardAsync(JsonElement args, CancellationToken ct)
    {
        string serial = Serial(args);
        var card = await (await AdbAsync(ct).ConfigureAwait(false)).ReadCardAsync(serial, ct).ConfigureAwait(false);
        _cards[serial] = card;
        return card;
    }

    /// <summary>Saves the last card read of this phone as a printable page and opens it.</summary>
    private async Task<object> PhoneReportAsync(JsonElement args, CancellationToken ct)
    {
        string serial = Serial(args);
        if (!_cards.TryGetValue(serial, out var card)) throw new BridgeException("اقرأ بطاقة الجوال أولاً");
        var now = DateTime.Now;
        string folder = Path.Combine(_stationRoot, "Reports");
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, PhoneReport.FileName(card, now));
        await File.WriteAllTextAsync(path, PhoneReport.Html(card, ShopInfo.Default, now), new System.Text.UTF8Encoding(true), ct).ConfigureAwait(false);
        _openable["folder|" + folder] = 0;
        OpenUnelevated(path);
        return new { path, folder };
    }

    private async Task<object> ScreenshotAsync(JsonElement args, CancellationToken ct)
    {
        string serial = Serial(args);
        string folder = Path.Combine(_stationRoot, "Screenshots");
        var adb = await AdbAsync(ct).ConfigureAwait(false);
        string path = await adb.ScreenshotAsync(serial, folder, ct).ConfigureAwait(false)
            ?? throw new BridgeException("تعذّر أخذ لقطة الشاشة. تأكد أن الجوال مفتوح القفل");
        byte[] png = await File.ReadAllBytesAsync(path, ct).ConfigureAwait(false);
        _openable["folder|" + folder] = 0;
        return new { path, folder, image = "data:image/png;base64," + Convert.ToBase64String(png) };
    }

    private async Task<object> RebootAsync(JsonElement args, CancellationToken ct)
    {
        string serial = Serial(args);
        var target = RebootTarget.For(Str(args, "target")) ?? throw new BridgeException("وضع غير معروف");
        var adb = await AdbAsync(ct).ConfigureAwait(false);
        var r = await adb.RunFixedAsync(serial, target.Fastboot, target.Args, ct).ConfigureAwait(false);
        if (!r.Started) throw new BridgeException(target.Fastboot ? "أداة fastboot غير موجودة" : "أداة adb غير موجودة");
        return new { ok = r.ExitCode == 0, lines = r.Lines };
    }

    private async Task<object> ShellAsync(JsonElement args, CancellationToken ct)
    {
        string serial = Serial(args);
        string cmd = Str(args, "cmd");
        if (!ShellCommand.IsValid(cmd)) throw new BridgeException("الأمر فارغ أو طويل جداً أو فيه أكثر من سطر");
        var adb = await AdbAsync(ct).ConfigureAwait(false);
        var r = await adb.ShellLineAsync(serial, cmd.Trim(), ct).ConfigureAwait(false);
        if (!r.Started) throw new BridgeException("أداة adb غير موجودة");
        return new { code = r.ExitCode, r.TimedOut, lines = r.Lines.Take(2000).ToList() };
    }

    // ---------- long jobs: one at a time, lines streamed to the page ----------

    private static async Task<object> DetailsJsonAsync(string instanceId, CancellationToken ct)
    {
        var (rows, notes) = await PhoneIdentityReader.DetailsAsync(instanceId, ct).ConfigureAwait(false);
        return new { instanceId, rows = rows.Select(r => new { r.Group, r.Label, r.Value }).ToList(), notes };
    }

    /// <summary>Defender's alerts explained, its state, its exclusions and the remote-control programs. Read-only.</summary>
    private static object SecurityJson()
    {
        using var activity = Doing.Begin("مراجعة Defender");
        var status = DefenderReader.Status();
        // one row per threat (a file infector is detected once per file), standing where its newest detection says
        var detections = SecurityReview.Summaries(DefenderReader.Detections(), status.FullScanEnded).Select(t =>
        {
            var d = t.Latest;
            var v = SecurityReview.Judge(d);
            bool active = t.Active && v.Kind == ThreatKind.Danger;
            return new
            {
                d.Name, severity = SecurityReview.SeverityWords(d.Severity), d.Status, d.At, times = t.Detections,
                fileCount = t.Files.Count, files = t.Files.Take(8).ToList(), present = t.Unresolved.Take(8).ToList(), active,
                kind = v.Kind.ToString(), v.Title, v.Advice,
            };
        }).ToList();
        return new { status, days = DefenderReader.Days, detections, infected = detections.Count(x => x.active),
            exclusions = DefenderReader.Exclusions(), remote = DefenderReader.RemotePrograms() };
    }

    /// <summary>A phone's identity as the page reads it.</summary>
    internal static object IdentJson(string instanceId, Alyman.Core.Phone.PhoneIdentity i) =>
        new { instanceId, model = i.Model, extra = i.Extra, source = i.Source, note = i.Note };

    /// <summary>A guard row as the page reads it.</summary>
    internal static object GuardJson(GuardRow r) => new
    {
        key = r.Entry.Key, label = r.Entry.Label, state = r.State, instanceId = r.InstanceId,
        kept = r.Entry.Description, keptProvider = r.Entry.Provider, keptVersion = r.Entry.Version, learnedAt = r.Entry.LearnedAt,
        now = r.NowDescription, nowProvider = r.NowProvider,
        // put back by itself only when that cannot cut off a flashing tool that is using the phone now
        autoRestore = AutoHeal.AutoMayRestore(UsbScanner.PhoneOf(r.InstanceId)?.Service == true, r.Working),
    };

    private static string? GuardKey(JsonElement args)
    {
        string k = Str(args, "key");
        return DriverGuard.Key(k + "\\x") == k ? k : null;
    }

    /// <summary>The page's first question: the choices kept by the program, and the job that runs (or ended while no page was open).</summary>
    private object Ready()
    {
        object reply = new { autoHeal = AppSettings.Read(_stationRoot).AutoHeal, job = _panel.ForPage() };
        PageReady?.Invoke();
        return reply;
    }

    private object SetSettings(JsonElement args)
    {
        if (args.ValueKind == JsonValueKind.Object && args.TryGetProperty("autoHeal", out var a) && a.ValueKind is JsonValueKind.True or JsonValueKind.False)
            AutoHealChanged?.Invoke(a.ValueKind == JsonValueKind.True);
        return new { };
    }

    private object StartJob(JsonElement args) => StartJob(Str(args, "task"), Str(args, "arg"), Str(args, "title"), byItself: false);

    /// <summary>
    /// Starts one of ALYMAN's own jobs (see AutoPilot). False when another job runs: it is tried again later. Any other
    /// refusal is written down and dropped, never tried for ever.
    /// </summary>
    public bool TryStart(PilotJob job)
    {
        ArgumentNullException.ThrowIfNull(job);
        try { StartJob(job.Task, job.Arg, job.Title, byItself: true); return true; }
        catch (JobRunsException) { return false; }
        catch (BridgeException e)
        {
            AppLog.Warn("مهمة تلقائية انرفضت: " + job.Task + " " + job.Arg + ": " + e.Message);
            return true;
        }
    }

    /// <summary>The title of the job that runs now, or null.</summary>
    public string? RunningTitle { get { lock (_jobGate) return _job is null ? null : _jobTitle; } }

    /// <summary>
    /// A repair asked for through the link and allowed on the screen: the same jobs as the page's buttons, followed to
    /// their end. Throws <see cref="JobRunsException"/> while another one runs.
    /// </summary>
    public Task<JobResult> RunAsync(string task, string arg, string title, IJobLog log)
    {
        var done = new TaskCompletionSource<JobResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        StartJob(task, arg, title, byItself: true, log, done);
        return done.Task;
    }

    private ClaudeLink TheLink() => Link ?? throw new BridgeException("الربط مو جاهز بعد");

    private async Task<object> InstallLinkAsync(CancellationToken ct)
    {
        var given = await TheLink().InstallAsync(ct).ConfigureAwait(false);
        return new { given = given == ClaudeGiven.Given, app = given != ClaudeGiven.NoApp, status = TheLink().Status() };
    }

    /// <summary>
    /// Why no program may be installed now; null when it may. A silent installer closes whatever uses a file it replaces:
    /// never a tool in the middle of a phone.
    /// </summary>
    private string? OpenTools() => ShopToolStore.Open(_stationRoot) is { Count: > 0 } open
        ? "سكّر " + string.Join("، ", open) + " أول: التنصيب ممكن يسكّر البرامج المفتوحة لحاله، وإذا في جوال عم يتفلّش بيخرب" : null;

    private object StartJob(string task, string arg, string title, bool byItself, IJobLog? also = null, TaskCompletionSource<JobResult>? done = null)
    {
        Func<IJobLog, CancellationToken, Task<JobResult>> work = task switch
        {
            "driver.install" => DriverInstallPlan.For(arg) is not { } plan
                ? throw new BridgeException("تعريف غير معروف")
                : plan.Method == InstallMethod.Winget && OpenTools() is { } inUse
                ? throw new BridgeException(inUse)
                : (log, ct) => DriverInstaller.InstallAsync(plan, _stationRoot, log, ct),
            // «عرّف كل شي»: some of what it installs are programs' own drivers, so never beside an open flashing tool
            "all.drivers" => OpenTools() is { } inHand
                ? throw new BridgeException(inHand)
                : (log, ct) => AllDrivers.RunAsync(_stationRoot, OpenTools, log, ct),
            "drivers.backup" => (log, ct) => DriverBackupStore.BackupAsync(_stationRoot, log, ct),
            "drivers.restore" => DriverBackup.IsValidName(arg)
                ? (log, ct) => DriverBackupStore.RestoreAsync(_stationRoot, arg, log, ct)
                : throw new BridgeException("اسم النسخة غير صالح"),
            "repair" => RepairTool.For(arg) is { } tool
                ? tool.Key == "mtpfix"
                    ? (log, ct) => MtpRepair.FixAsync(_stationRoot, log, ct)
                    : (log, ct) => PcRepair.RunAsync(tool, log, ct)
                : throw new BridgeException("أداة غير معروفة"),
            "drivers.clean" => Chosen(arg) is { Count: > 0 } chosen
                ? (log, ct) => DriverCleanStore.ApplyAsync(_stationRoot, chosen, log, ct)
                : throw new BridgeException("ما اخترت شي، أو القائمة قديمة: افحص من جديد"),
            "modes.prepare" => arg.Length == 0 || Alyman.Core.Devices.ModeDrivers.Find(arg) is not null
                ? (log, ct) => ModeDriverStore.PrepareAsync(_stationRoot, arg.Length == 0 ? null : arg, log, ct)
                : throw new BridgeException("مجموعة غير معروفة"),
            "policy.prepare" => (log, ct) => DriverPolicyStore.PrepareAsync(_stationRoot, log, ct),
            "programs.install" => OpenTools() is { } open
                ? throw new BridgeException(open)
                : ShopPrograms.Asked(arg, ProgramStore.State) is { Count: > 0 } programs
                ? (log, ct) => ProgramStore.InstallAsync(_stationRoot, programs, log, ct)
                : throw new BridgeException("ما اخترت شي، أو القائمة قديمة: حدّث الصفحة"),
            // a phone that left before it could be given a driver: its driver is put in Windows for the next time
            "modes.stage" => ModeDriverStore.IsHardwareId(arg)
                ? (log, ct) => ModeDriverStore.StageOneAsync(_stationRoot, arg, log, ct)
                : throw new BridgeException("جهاز غير صالح"),
            "tools.install" => async (log, ct) =>
            {
                log.Write(LogKind.Head, "أدوات ADB و Fastboot من Google");
                bool ok = await PlatformToolsStore.EnsureAsync(_stationRoot, log, force: true, ct).ConfigureAwait(false);
                return JobResult.Done(ok);
            },
            "report.make" => (log, ct) => HelpReport.MakeAsync(_stationRoot, log, ct),
            "vault.import" => (log, ct) => VaultStore.ImportAsync(_stationRoot, log, ct),
            "vault.verify" => (log, ct) => VaultStore.VerifyAsync(_stationRoot, log, ct),
            "vault.remove" => Vault.IsValidName(arg) && VaultStore.Read(_stationRoot).Packages.Any(p => p.Name.Equals(arg, StringComparison.OrdinalIgnoreCase))
                ? (log, ct) => Task.FromResult(VaultStore.Remove(_stationRoot, arg, log))
                : throw new BridgeException("الحزمة مش موجودة بالخزنة"),
            "backup.run" => ShopBackupStore.Choice(_stationRoot) is not null
                ? (log, ct) => { ProgramStore.Note(_stationRoot); return ShopBackupStore.RunAsync(_stationRoot, log, ct); }
                : throw new BridgeException("اختار القرص أول"),
            "backup.check" => BackupFolder(arg) is var folder ? (log, ct) => ShopBackupStore.CheckAsync(folder, log, ct) : throw new BridgeException("النسخة مش موجودة"),
            "backup.return" => BackupFolder(arg) is var source ? (log, ct) => ShopBackupStore.ReturnAsync(_stationRoot, source, log, ct) : throw new BridgeException("النسخة مش موجودة"),
            "kit.create" => KitArgs(arg) is { } what
                ? (log, ct) => { ProgramStore.Note(_stationRoot); return ShopKitStore.CreateAsync(_stationRoot, what.Drive, what.Items, log, ct); }
                : throw new BridgeException("قرص غير صالح، أو قائمة الملفات قديمة: حدّث الصفحة"),
            "kit.verify" => ShopKitStore.LastKits.FirstOrDefault(k => k.Folder.Equals(arg, StringComparison.OrdinalIgnoreCase)) is { } made
                ? (log, ct) => ShopKitStore.VerifyAsync(made.Folder, log, ct)
                : throw new BridgeException("الحقيبة مش موجودة: حدّث القائمة"),
            "netstick.create" => ShopKit.IsDriveRoot(arg)
                ? (log, ct) => NetStickStore.CreateAsync(_stationRoot, arg, log, ct)
                : throw new BridgeException("قرص غير صالح"),
            "kit.restore" => ShopKitStore.Read(_stationRoot) is not null
                ? (log, ct) => ShopKitStore.RestoreAsync(_stationRoot, log, ct)
                : throw new BridgeException("هالنسخة مش من حقيبة نقل"),
            "pcdrivers.scan" => (log, ct) => PcDriverUpdates.ScanAsync(log, ct),
            "pcdrivers.install" => ChosenUpdates(arg) is { Count: > 0 } updates
                ? (log, ct) => PcDriverUpdates.InstallAsync(_stationRoot, updates, log, ct)
                : throw new BridgeException("ما اخترت شي، أو القائمة قديمة: افحص من جديد"),
            // started by the engine itself when a device arrives without a driver: never cuts off another flashing tool
            "pc.autoheal" => Mtp.IsValidInstanceId(arg)
                ? ToolLauncher.IsQuiet
                    ? (log, ct) => { log.Write(LogKind.Info, "وضع الهدوء: " + string.Join("، ", ToolLauncher.Names) + " شغّالة، فما بلمس شي لحالي"); return Task.FromResult(JobResult.Done(true)); }
                    : (log, ct) => AutoHealer.HealAsync(_stationRoot, arg, log, ct, gentle: true)
                : throw new BridgeException("جهاز غير صالح"),
            "pc.heal" => arg.Length == 0
                ? (log, ct) => AutoHealer.HealAsync(_stationRoot, null, log, ct)
                : Mtp.IsValidInstanceId(arg)
                    ? (log, ct) => AutoHealer.HealAsync(_stationRoot, arg, log, ct)
                    : throw new BridgeException("جهاز غير صالح"),
            "guard.restore" => DriverGuard.Key(arg + "\\x") == arg
                ? (log, ct) => GuardStore.RestoreAsync(_stationRoot, arg, log, ct)
                : throw new BridgeException("جهاز غير صالح"),
            "driver.bind" => BindArgs(arg) is var (kind, device)
                ? (log, ct) => MtpRepair.BindAsync(device, kind, log, ct)
                : throw new BridgeException("طلب ربط غير صالح"),
            _ => throw new BridgeException("مهمة غير معروفة: " + task),
        };
        CancellationTokenSource cts;
        int id;
        lock (_jobGate)
        {
            if (_job is not null) throw new JobRunsException();
            cts = _job = new CancellationTokenSource();
            id = ++_jobId;
            _jobTitle = title.Length > 0 ? title : task;
        }
        _panel.Start(id, title.Length > 0 ? title : task);
        // told before its first line, so a page that did not ask for it opens its panel
        if (byItself) _push(JsonSerializer.Serialize(new { ev = "jobstart", data = new { id, title } }, Json));
        var log = new PushLog(id, _push, _panel, also);
        _ = Task.Run(async () =>
        {
            using var activity = Doing.Begin("مهمة " + task);
            JobResult result;
            try { result = await work(log, cts.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { log.Write(LogKind.Warn, "أُوقفت المهمة"); result = JobResult.Done(false); }
#pragma warning disable CA1031 // a failed job reports and ends; it must never take the app down
            catch (Exception e)
            {
                AppLog.Error("مهمة فشلت: " + task + " " + arg, e);
                log.Write(LogKind.Bad, "خطأ غير متوقّع: " + e.Message);
                result = JobResult.Done(false);
            }
#pragma warning restore CA1031
            foreach (var l in result.Links) _openable[l.Kind + "|" + l.Target] = 0;
            // «سجل الزبائن»: what the technician did for the phone on the bench
            if (task is "pc.heal" or "guard.restore" && arg.Length > 0)
            {
                try { JobBookStore.Note(_stationRoot, arg, (task == "pc.heal" ? "إصلاح تعريف" : "إرجاع تعريف محفوظ") + (result.Ok ? " ✔" : " ✖")); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
            // the driver guard follows what the job did before anyone is told it ended, so it never undoes it
            if (task != "guard.restore")
            {
                try { GuardStore.Follow(_stationRoot, deliberate: task is "driver.bind" or "repair" or "drivers.clean"); }
                catch (Exception e) when (e is System.Management.ManagementException or System.Runtime.InteropServices.COMException or IOException or UnauthorizedAccessException)
                { AppLog.Warn("حارس التعاريف بعد المهمة: " + e.Message); }
            }
            lock (_jobGate) { if (ReferenceEquals(_job, cts)) _job = null; }
            cts.Dispose();
            _panel.End(id, result);
            _push(JsonSerializer.Serialize(new { ev = "jobdone", data = new { id, result.Ok, result.RestartNeeded, result.Links } }, Json));
            done?.TrySetResult(result);
            JobEnded?.Invoke();
        });
        return new { id };
    }

    /// <summary>Null when this station is not a kit; else where it came from and whether this PC still needs it set up.</summary>
    private object? KitStatus() => ShopKitStore.Read(_stationRoot) is { } k
        ? new
        {
            k.Machine, k.Windows, k.Created, k.AppVersion, k.VaultPackages,
            drivers = k.DriverBackup.Length > 0,
            tools = k.Apps.Count(a => a.ShopTool),
            needsRestore = ShopKitStore.NeedsRestore(_stationRoot, k),
        }
        : null;

    private WeeklyCopy TheWeekly() => Weekly ?? throw new BridgeException("النسخة الأسبوعية مو جاهزة بعد");

    /// <summary>«نسخة المحل»: how the weekly copy is, the disks it could go to, and the copies that lie on them.</summary>
    private object BackupStatus()
    {
        using var activity = Doing.Begin("نسخة المحل");
        var c = ShopBackupStore.Choice(_stationRoot);
        string? folder = c is null ? null : ShopBackupStore.Find(c);
        if (folder is not null) _openable["folder|" + folder] = 0;
        return new
        {
            state = TheWeekly().State(),
            choice = c is null ? null : new { c.Disk, c.On, c.At, c.Files, c.Bytes, c.Problem, there = folder is not null, folder, root = folder is null ? null : Path.GetPathRoot(folder)?.ToUpperInvariant() },
            targets = ShopBackupStore.Targets(_stationRoot).Select(t => new { t.Root, name = ShopBackupStore.NameOf(t), t.Kind, t.FreeBytes, t.Format, t.SameDisk }).ToList(),
            copies = ShopBackupStore.Copies(_stationRoot),
            size = ShopBackupStore.SizeOf(_stationRoot),
        };
    }

    private object ChooseBackup(string root)
    {
        if (!ShopKit.IsDriveRoot(root)) throw new BridgeException("قرص غير صالح");
        if (ShopBackupStore.Choose(_stationRoot, root) is { } why) throw new BridgeException(why);
        TheWeekly().Changed();
        return BackupStatus();
    }

    private object SwitchBackup(bool on)
    {
        if (ShopBackupStore.Choice(_stationRoot) is not { } c) throw new BridgeException("اختار القرص أول");
        ShopBackupStore.Change(_stationRoot, c.Id, w => w with { On = on });
        TheWeekly().Changed();
        return BackupStatus();
    }

    /// <summary>One of the copies the page was shown: it never names a folder itself.</summary>
    private static string BackupFolder(string arg) => ShopBackupStore.LastFound.FirstOrDefault(f => f.Folder.Equals(arg, StringComparison.OrdinalIgnoreCase))?.Folder
        ?? throw new BridgeException("النسخة مش موجودة: حدّث القائمة");

    /// <summary>Whether this PC can take Windows 11 Pro, the disk map, and what to do in which order.</summary>
    private async Task<object> FormatStatusAsync(CancellationToken ct)
    {
        using var activity = Doing.Begin("فحص الجاهزية لويندوز 11 برو");
        var drivers = Task.Run(() => DriverPolicyStore.ReportAsync(_stationRoot, ct), ct);
        var f = FormatCheck.Read();
        var rows = FormatPlan.Evaluate(f);
        try { rows = [.. rows, FormatPlan.OldDrivers((await drivers.ConfigureAwait(false)).Drivers)]; }
        catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException) { AppLog.Warn("فحص الجاهزية: " + e.Message); }        // the rest of the check still counts
        foreach (var url in new[] { FormatPlan.MediaUrl, FormatPlan.IntelUrl, FormatPlan.AmdUrl }) _openable["url|" + url] = 0;
        return new
        {
            rows, verdict = FormatPlan.Verdict(rows), map = FormatPlan.Map(f),
            disks = f.Disks.Select(d => new { d.Number, d.Name, d.Bytes, d.External, windows = d.HasWindows }).ToList(),
            steps = FormatPlan.Steps.Select(s => new { s.When, s.Steps }).ToList(),
            media = FormatPlan.MediaUrl, cpus = f.Cpu.Contains("AMD", StringComparison.OrdinalIgnoreCase) ? FormatPlan.AmdUrl : FormatPlan.IntelUrl,
        };
    }

    /// <summary>"E:\|k1,k4": a drive, and folders of the last look only: the page never names a folder itself.</summary>
    private static (string Drive, IReadOnlyList<WipedItem> Items)? KitArgs(string arg)
    {
        string[] p = arg.Split('|');
        if (p.Length != 2 || !ShopKit.IsDriveRoot(p[0])) return null;
        var ids = p[1].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet(StringComparer.Ordinal);
        var items = FormatCheck.Last.Where(i => ids.Contains(i.Id)).ToList();
        return items.Count == ids.Count ? (p[0], items) : null;
    }

    private async Task<IReadOnlyList<CleanItem>> CleanScanAsync(CancellationToken ct)
    {
        var items = await DriverCleanStore.ScanAsync(ct).ConfigureAwait(false);
        Volatile.Write(ref _clean, items);
        return items;
    }

    /// <summary>"u1,u4": updates from the last scan only; the page never names an update itself.</summary>
    private static List<PcDriverUpdate> ChosenUpdates(string arg)
    {
        var ids = arg.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet(StringComparer.Ordinal);
        return PcDriverUpdates.Last.Where(u => ids.Contains(u.Id)).ToList();
    }

    /// <summary>"b1,d3,g2": ids from the last scan only; the page never names a driver or device itself.</summary>
    private List<CleanItem> Chosen(string arg)
    {
        var last = Volatile.Read(ref _clean);
        var ids = arg.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet(StringComparer.Ordinal);
        var chosen = last.Where(i => ids.Contains(i.Id)).ToList();
        return chosen.Count == ids.Count ? chosen : [];
    }

    /// <summary>"auto|USB\VID_…" or "mtp|…": the kind, then the device instance ID.</summary>
    private static (BindKind Kind, string Device)? BindArgs(string arg)
    {
        int i = arg.IndexOf('|', StringComparison.Ordinal);
        if (i < 1) return null;
        string device = arg[(i + 1)..];
        BindKind? kind = arg[..i] switch
        {
            "auto" => BindKind.None, "mtp" => BindKind.Mtp, "adb" => BindKind.Adb, "fastboot" => BindKind.Fastboot, "serial" => BindKind.Serial, _ => null,
        };
        return kind is { } k && Mtp.IsValidInstanceId(device) ? (k, device) : null;
    }

    private object Restart()
    {
        lock (_jobGate) { if (_job is not null) throw new BridgeException("انتظر حتى تنتهي المهمة الجارية"); }
        _restart();
        return new { };
    }

    private object StopJob()
    {
        lock (_jobGate) { _job?.Cancel(); }
        return new { };
    }

    /// <summary>Opens a folder or page, but only one a job offered: the page cannot open arbitrary paths.</summary>
    private object Open(JsonElement args)
    {
        string kind = Str(args, "kind"), target = Str(args, "target");
        if (!_openable.ContainsKey(kind + "|" + target)) throw new BridgeException("غير مسموح");
        if (kind == "folder" || (kind == "url" && target.StartsWith("https://", StringComparison.Ordinal))) OpenUnelevated(target);
        else if (kind == "app" && File.Exists(target))
        {
            lock (_jobGate) { if (_job is not null) throw new BridgeException("انتظر حتى تنتهي المهمة الجارية"); }
            _openCopy(target);
        }
        else throw new BridgeException("غير مسموح");
        return new { };
    }

    /// <summary>Windows Security on its virus page, where the technician starts the Defender Offline scan himself.</summary>
    private static object OpenWindowsSecurity()
    {
        OpenUnelevated("windowsdefender://threat");
        return new { };
    }

    /// <summary>The vault's import folder: a fixed place under the station, created on demand.</summary>
    private object OpenInbox()
    {
        string inbox = VaultStore.Inbox(_stationRoot);
        Directory.CreateDirectory(inbox);
        OpenUnelevated(inbox);
        return new { };
    }

    /// <summary>Devices auto-heal could not fix, with the maker from usb.ids; their catalog links become openable.</summary>
    private List<object> Needs()
    {
        var list = AutoHealer.Needs(_stationRoot);
        foreach (var n in list)
            if (n.Catalog.StartsWith(DriverCatalog.Base, StringComparison.Ordinal)) _openable["url|" + n.Catalog] = 0;
        return list.Select(n => (object)new
        {
            n.Id, n.Name, n.Mode, n.State, n.At,
            hw = n.Hw.Take(6).ToList(),
            maker = Alyman.Core.Devices.UsbIds.Default.Describe(n.Hw.Count > 0 ? n.Hw[0] : n.Id),
            catalog = n.Catalog.StartsWith(DriverCatalog.Base, StringComparison.Ordinal) ? n.Catalog : null,
        }).ToList();
    }

    /// <summary>Opens the log folder: a fixed place the app chose itself, never a path from the page.</summary>
    private static object OpenLogs()
    {
        if (AppLog.Folder is not { } dir || !Directory.Exists(dir)) throw new BridgeException("لا يوجد مجلد سجل");
        OpenUnelevated(dir);
        return new { };
    }

    private static string Trim(string s) => s.Length <= 200 ? s : s[..200] + "…";

    /// <summary>
    /// Opens a folder, file or web page through explorer.exe: explorer hands it to the user's own shell,
    /// so the browser does not run as administrator like this app does.
    /// </summary>
    private static void OpenUnelevated(string target)
    {
        string explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
        Process.Start(new ProcessStartInfo(explorer) { ArgumentList = { target }, UseShellExecute = false })?.Dispose();
    }

    private sealed class PushLog(int id, Action<string> push, JobPanel panel, IJobLog? also) : IStepLog
    {
        public void Steps(IReadOnlyList<JobStep> steps)
        {
            panel.Show(id, steps);
            push(JsonSerializer.Serialize(new { ev = "jobsteps", data = new { id, steps } }, Json));
        }

        public void Write(LogKind kind, string text)
        {
            also?.Write(kind, text);
            int n = panel.Add(id, kind, text);
            push(JsonSerializer.Serialize(new { ev = "job", data = new { id, n, kind, text } }, Json));
        }
    }

    /// <summary>
    /// The running job (or the last one) as its panel shows it, kept by the program: a page that opens in the middle
    /// of a job, or after one that ran beside the clock, shows it from its first line.
    /// </summary>
    private sealed class JobPanel
    {
        private const int MaxLines = 600;
        private readonly object _gate = new();
        private readonly List<(int N, LogKind Kind, string Text)> _lines = [];
        private int _id, _n;
        private string _title = string.Empty;
        private IReadOnlyList<JobStep> _steps = [];
        private JobResult? _result;
        private bool _shown = true;
        private DateTime _ended;

        public void Start(int id, string title)
        {
            lock (_gate) { _id = id; _title = title; _lines.Clear(); _steps = []; _n = 0; _result = null; _shown = false; }
        }

        public void Show(int id, IReadOnlyList<JobStep> steps)
        {
            lock (_gate) { if (id == _id) _steps = steps; }
        }

        public int Add(int id, LogKind kind, string text)
        {
            lock (_gate)
            {
                if (id != _id) return 0;
                _lines.Add((++_n, kind, text));
                if (_lines.Count > MaxLines) _lines.RemoveRange(0, _lines.Count - MaxLines);
                return _n;
            }
        }

        public void End(int id, JobResult result)
        {
            lock (_gate) { if (id == _id) { _result = result; _ended = DateTime.UtcNow; } }
        }

        /// <summary>Null when nothing runs and the last job was seen already or is an hour old.</summary>
        public object? ForPage()
        {
            lock (_gate)
            {
                bool running = _id > 0 && _result is null;
                if (!running && (_shown || DateTime.UtcNow - _ended > TimeSpan.FromHours(1))) return null;
                if (!running) _shown = true;
                return new
                {
                    id = _id, title = _title, running, ok = _result?.Ok, restartNeeded = _result?.RestartNeeded, links = _result?.Links, steps = _steps,
                    lines = _lines.Select(l => new { n = l.N, kind = l.Kind, text = l.Text }).ToList(),
                };
            }
        }
    }

    /// <summary>The technician's tools, the families to choose from, and whether ALYMAN is quiet now.</summary>
    internal object ToolsJson() => new
    {
        tools = ShopToolStore.Read(_stationRoot).Tools.Select(t => new { t.Id, t.Name, t.Path, t.Families, present = File.Exists(t.Path) }).ToList(),
        families = ShopTools.Families.Select(f => new { key = f.Key, word = f.Word }).ToList(),
        quiet = ToolLauncher.IsQuiet,
        running = ToolLauncher.Names,
    };

    private static readonly string WindowsFolder = Environment.GetFolderPath(Environment.SpecialFolder.Windows);

    /// <summary>The programs of the desktop that are not on the list yet (see <see cref="DesktopPrograms"/>).</summary>
    private object FoundTools() => new
    {
        programs = ShopTools.Offer(DesktopPrograms.Read(), ShopToolStore.Read(_stationRoot), Environment.ProcessPath, WindowsFolder).Select(p => new { p.Name, p.Path }).ToList(),
    };

    /// <summary>What was chosen in Windows' file picker: a program, or a shortcut to one. The picker follows most shortcuts itself.</summary>
    private static object Picked(string file)
    {
        string? exe = file.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) ? DesktopPrograms.Target(file) : file;
        return ShopTools.MayAdd(exe, WindowsFolder) && File.Exists(exe)
            ? new { path = exe!, name = ShopToolStore.NameOf(exe!) }
            : throw new BridgeException("هاد مش برنامج أداة. اختار ملف exe تبع الأداة أو اختصارها");
    }

    private object Saved(ShopToolFile _) => ToolsJson();

    private static object Empty(object _) => new { };

    /// <summary>For the first page: what is without a driver now, and how the last «عرّف كل شي» went.</summary>
    private object AllLook()
    {
        using var activity = Doing.Begin("نظرة على التعاريف");
        var (todo, ready, all) = AllDrivers.Look();
        return new
        {
            todo = todo.Select(t => new { name = t.Name, phone = t.Phone }).ToList(), ready, all,
            last = AppSettings.Read(_stationRoot).All is { } l ? new { l.At, restart = l.Restart && l.At > DateTime.Now - TimeSpan.FromMilliseconds(Environment.TickCount64), l.Online, l.Left, words = OneButton.Say(l) } : null,
        };
    }

    private PolicyWatch ThePolicy() => Policy ?? throw new BridgeException("مو جاهز بعد");

    /// <summary>Where this Windows stands with Microsoft's driver policy, and every driver judged by it (read-only).</summary>
    private async Task<object> PolicyJsonAsync(CancellationToken ct)
    {
        var r = await DriverPolicyStore.ReportAsync(_stationRoot, ct).ConfigureAwait(false);
        ThePolicy().Show(r);
        var win = await Task.Run(WindowsReadiness.Read, ct).ConfigureAwait(false);
        var (title, words) = Alyman.Core.Drivers.DriverPolicy.Say(r.Look.Mode, r.Look.Began, r.Memory, DateTime.UtcNow);
        _openable["url|" + Alyman.Core.Drivers.DriverPolicy.Page] = 0;
        return new
        {
            windows = FlashReadiness.Name(win), mode = r.Look.Mode.ToString(), title, words, page = Alyman.Core.Drivers.DriverPolicy.Page,
            list = new { r.Look.List.Version, r.Look.List.Day, own = r.Look.List.OfThisWindows },
            open = r.Drivers.Count(d => d.Open),
            drivers = r.Drivers.Select(d => new
            {
                d.Published, d.Provider, d.Version, cls = d.ClassName, d.Phone, d.Loose, d.Files, d.Signer, d.Name, d.Risk, d.Recorded,
                fate = d.Fate.ToString(), word = Alyman.Core.Drivers.DriverPolicy.Word(d.Fate, r.Look.Mode), d.Replacement, d.Covered,
                missing = d.Missing.Take(12).Select(i => Alyman.Core.Devices.PhoneModes.Identify(i)?.Label ?? i).Distinct().Take(6).ToList(), missingCount = d.Missing.Count,
            }).ToList(),
        };
    }

    /// <summary>«برامج المحل»: every program of the catalogue as it stands here, and what the shop had that ALYMAN cannot fetch.</summary>
    private object ProgramsJson()
    {
        using var activity = Doing.Begin("قراءة البرامج المنصّبة");
        var l = ProgramStore.Look(_stationRoot);
        foreach (var r in l.Rows) _openable["url|" + r.Program.Page] = 0;
        foreach (var o in l.Others.Where(o => o.Site.Length > 0)) _openable["url|" + o.Site] = 0;
        return new
        {
            rows = l.Rows.Select(r => new { r.Program.Id, r.Program.Name, r.Program.Use, group = r.Program.Group.ToString(), r.Program.Page, r.Program.Usual, state = r.State.ToString(), r.Version, r.Had, r.Chosen }).ToList(),
            others = l.Others.Select(o => new { o.Name, o.Version, o.Site, host = o.Site.Length > 0 ? new Uri(o.Site).IdnHost : string.Empty, o.ShopTool }).ToList(),
            gone = l.Gone.Select(t => new { t.Name, t.Path }).ToList(),
        };
    }

    private object ProgramsNotice()
    {
        // in a kit that is not set up yet, setting it up comes first and says itself what is missing
        if (ShopKitStore.NeedsRestore(_stationRoot, ShopKitStore.Read(_stationRoot))) return new { words = string.Empty };
        var l = ProgramStore.Look(_stationRoot);
        return new { words = ShopPrograms.Notice(l.Rows, l.Others) };
    }

    private object Launched(ShopTool tool)
    {
        JobBookStore.Note(_stationRoot, null, "فتح " + tool.Name);
        return ToolsJson();
    }

    /// <summary>A day as the page sends it (yyyy-MM-dd), local time; the default when missing or odd.</summary>
    private static DateTime Day(JsonElement args, string name, DateTime fallback) =>
        DateTime.TryParseExact(Str(args, name), "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var d) ? d : fallback;

    private object JobsJson(JsonElement args)
    {
        var to = Day(args, "to", DateTime.Today).AddDays(1);
        var from = Day(args, "from", DateTime.Today.AddDays(-6));
        var visits = Alyman.Core.Reports.JobBook.Between(JobBookStore.Read(_stationRoot), from, to);
        return new
        {
            visits = visits.Select(v => new { v.Id, v.Start, v.Last, device = Alyman.Core.Reports.JobBook.Device(v), v.Model, v.Brand, v.Modes, v.Done, v.Open, v.Customer, v.Work, v.Price }).ToList(),
            count = visits.Count,
            notice = JobBookStore.Notice,
        };
    }

    /// <summary>The printable page of the chosen days, opened in the browser. A copy without names gets its own file.</summary>
    private object JobsReport(JsonElement args)
    {
        var to = Day(args, "to", DateTime.Today);
        var from = Day(args, "from", DateTime.Today.AddDays(-6));
        if (from > to) throw new BridgeException("تاريخ «من» لازم يكون قبل «لـ»");
        bool hide = args.TryGetProperty("hideNames", out var h) && h.ValueKind == JsonValueKind.True;
        var visits = JobBook.Between(JobBookStore.Read(_stationRoot), from, to.AddDays(1));
        string dir = HelpReport.Folder(_stationRoot);
        Directory.CreateDirectory(dir);
        string name = WeeklyReport.FileName(from, to);
        string file = Path.Combine(dir, hide ? Path.GetFileNameWithoutExtension(name) + "-no-names.html" : name);
        File.WriteAllText(file, WeeklyReport.Html(visits, from, to, ShopInfo.Default, DateTime.Now, hide), new System.Text.UTF8Encoding(true));
        OpenUnelevated(file);
        return new { file = Path.GetFileName(file), count = visits.Count };
    }

    private object ExportJobs(JsonElement args)
    {
        var to = Day(args, "to", DateTime.Today).AddDays(1);
        var from = Day(args, "from", DateTime.Today.AddDays(-6));
        var visits = Alyman.Core.Reports.JobBook.Between(JobBookStore.Read(_stationRoot), from, to);
        string dir = HelpReport.Folder(_stationRoot);
        Directory.CreateDirectory(dir);
        string file = Path.Combine(dir, "zabaen-" + from.ToString("yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture) + "-" + to.AddDays(-1).ToString("yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture) + ".csv");
        File.WriteAllText(file, Alyman.Core.Reports.JobBook.Csv(visits), new System.Text.UTF8Encoding(true));
        _openable["folder|" + dir] = 0;
        OpenUnelevated(dir);
        return new { file = Path.GetFileName(file), count = visits.Count };
    }

    private static List<string> Strs(JsonElement args, string name) =>
        args.ValueKind == JsonValueKind.Object && args.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array
            ? v.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).Take(16).ToList() : [];

    private static string Str(JsonElement args, string name) =>
        args.ValueKind == JsonValueKind.Object && args.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : string.Empty;

    private static string Serial(JsonElement args)
    {
        if (args.ValueKind == JsonValueKind.Object && args.TryGetProperty("serial", out var s) && s.ValueKind == JsonValueKind.String)
        {
            string v = s.GetString()!;
            // a serial is short and plain; anything else is refused before it reaches adb
            if (v.Length is > 0 and <= 64 && v.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_' or '.' or ':'))
                return v;
        }
        throw new BridgeException("رقم الجهاز غير صالح");
    }

    private static string Fail(int id, string error) => JsonSerializer.Serialize(new { id, ok = false, error }, Json);
}

internal class BridgeException(string message) : Exception(message);

/// <summary>Another job runs: this one may be asked for again later.</summary>
internal sealed class JobRunsException() : BridgeException("هناك مهمة قيد التنفيذ، انتظر حتى تنتهي");

using System.Globalization;
using System.Text.Json;
using Alyman.Core.Devices;
using Alyman.Core.Pc;
using Alyman.Core.Phone;
using Alyman.Core.Reports;
using Alyman.Windows;

namespace Alyman.App;

/// <summary>What the engine needs from the window.</summary>
/// <param name="Push">Sends an event to the page; dropped when no page is open (it gets the last state when it opens).</param>
/// <param name="PageOpen">The window is on the screen (not hidden beside the clock).</param>
/// <param name="InFront">ALYMAN is the window the technician is working in.</param>
/// <param name="Notify">A Windows notification: title, text, and whether all is well.</param>
/// <param name="StartJob">Starts a job; false when another one runs.</param>
/// <param name="Busy">A job runs now.</param>
/// <param name="Turn">Called at the end of each of the engine's turns, a minute apart at most.</param>
internal sealed record EngineHost(Action<string> Push, Func<bool> PageOpen, Func<bool> InFront, Action<string, string, bool> Notify,
    Func<PilotJob, bool> StartJob, Func<bool> Busy, Action Turn);

/// <summary>
/// Everything ALYMAN does by itself, on one thread of its own that always gives way to the rest of the PC. It sleeps
/// until Windows says a device came, left or changed, looks once when that has settled, and goes back to sleep: no
/// WMI, no polling, no browser. The page only shows what the engine last saw.
/// </summary>
internal sealed class Engine : IDisposable
{
    /// <summary>A phone that plugs in makes a burst of signals (each interface, each driver): one look once they settle…</summary>
    private static readonly TimeSpan Settle = TimeSpan.FromMilliseconds(1200);
    /// <summary>…but never later than this, when they do not stop.</summary>
    private static readonly TimeSpan SettleMax = TimeSpan.FromSeconds(4);
    /// <summary>One look now and then even without a signal, in case one was missed. It costs a few milliseconds.</summary>
    private static readonly TimeSpan Safety = TimeSpan.FromSeconds(60);
    /// <summary>The weekly look at the phone modes' drivers starts well after the program did.</summary>
    private static readonly TimeSpan PrepareAfterStart = TimeSpan.FromMinutes(3);

    private readonly string _station;
    private readonly EngineHost _host;
    private readonly AutoPilot _pilot = new();
    private readonly LinkWatch _links = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly AutoResetEvent _wake = new(false);
    private readonly object _gate = new();
    private readonly Dictionary<string, string> _last = new(StringComparer.Ordinal);
    private Thread? _thread;
    private DateTime? _firstSignal, _due;
    private bool _force, _unfinished, _flashMode;
    private string _lastUsb = string.Empty;
    private IReadOnlyList<UsbDevice>? _before;
    private HashSet<string>? _seenPhones;
    private int _usbLines;
    private DateTime _usbDay = DateTime.Today;

    public Engine(string station, EngineHost host)
    {
        _station = station;
        _host = host;
        var s = AppSettings.Read(station);
        _pilot.SetEnabled(s.AutoHeal != false);
        PlanPreparation(s);
        ToolLauncher.Changed += Wake;
    }

    private void PlanPreparation(AppSettings s)
    {
        // a version that knows more modes looks at once, not at the end of the week
        if (s.PreparedModes == ModeDrivers.All.Count() && s.PreparedAt is { } at && DateTime.UtcNow - at < AutoPilot.PrepareEvery && at <= DateTime.UtcNow) return;
        _pilot.PrepareAt(DateTime.UtcNow + PrepareAfterStart);
    }

    public void Start()
    {
        if (_thread is not null) return;
        lock (_gate) _due = DateTime.UtcNow;
        _thread = new Thread(Loop) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "engine" };
        _thread.Start();
    }

    /// <summary>Windows said a device came, left or changed. Cheap: called for every such signal.</summary>
    public void Signal()
    {
        lock (_gate)
        {
            var now = DateTime.UtcNow;
            _firstSignal ??= now;
            var settled = now + Settle;
            var latest = _firstSignal.Value + SettleMax;
            _due = settled < latest ? settled : latest;
        }
        Wake();
    }

    /// <summary>A phone in a flash mode (Download, EDL, BROM…) is plugged in: somebody may be writing to it, with whatever tool.</summary>
    public bool FlashMode => Volatile.Read(ref _flashMode);

    /// <summary>Look now and send everything again, changed or not.</summary>
    public void Refresh()
    {
        lock (_gate) { _force = true; _due = DateTime.UtcNow; }
        Wake();
    }

    /// <summary>ALYMAN came to the front: what was not read in the background (a phone's model, its cable) is read now.</summary>
    public void CameToFront()
    {
        if (Volatile.Read(ref _unfinished)) Refresh();
    }

    /// <summary>A job ended, a tool closed…: the pilot may have something to start.</summary>
    public void Wake()
    {
        try { _wake.Set(); } catch (ObjectDisposedException) { }
    }

    public void SetAutoHeal(bool on)
    {
        var s = AppSettings.Change(_station, x => x with { AutoHeal = on });
        lock (_pilot)
        {
            _pilot.SetEnabled(on);
            if (on) PlanPreparation(s);
        }
        Wake();
    }

    /// <summary>The page opened: it gets the last state of everything, in the order it would have arrived.</summary>
    public void Replay()
    {
        List<string> all;
        lock (_last) all = Order.Select(k => _last.GetValueOrDefault(k)).OfType<string>().ToList();
        foreach (var json in all) _host.Push(json);
    }

    private static readonly string[] Order = ["usb", "ident", "link", "guard", "cards"];

    private void Send(string ev, object data)
    {
        string json = JsonSerializer.Serialize(new { ev, data }, Bridge.Json);
        lock (_last) _last[ev] = json;
        _host.Push(json);
    }

    private void Loop()
    {
        WaitHandle[] on = [_stop.Token.WaitHandle, _wake];
        var lastLook = DateTime.MinValue;
        while (!_stop.IsCancellationRequested)
        {
            var now = DateTime.UtcNow;
            bool look, force = false;
            // a repair that is due now looks once more first: Windows may have finished its own install a moment ago
            lock (_pilot) look = _pilot.Wake() is { } p && p <= now && !_host.Busy();
            lock (_gate)
            {
                look |= _due is { } d && d <= now || now - lastLook >= Safety;
                if (look) { _due = null; _firstSignal = null; force = _force; _force = false; }
            }
#pragma warning disable CA1031 // one bad look is written down, never the end of the program; the next signal looks again
            try
            {
                if (look) { lastLook = now; Look(force); }
                StartWaitingJob();
                _host.Turn();
            }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested) { return; }
            catch (Exception e)
            {
                AppLog.Error("مراقبة USB", e);
                Volatile.Write(ref _unfinished, true);       // read again when the window comes to the front
            }
#pragma warning restore CA1031

            TimeSpan wait;
            lock (_gate) wait = (_due ?? lastLook + Safety) - DateTime.UtcNow;
            DateTime? pilot;
            lock (_pilot) pilot = _pilot.Wake();
            // while a job runs the pilot waits for its end (which wakes this thread), not for the clock
            if (pilot is { } next && !_host.Busy() && !ToolLauncher.IsQuiet && next - DateTime.UtcNow < wait) wait = next - DateTime.UtcNow;
            WaitHandle.WaitAny(on, (int)Math.Clamp(wait.TotalMilliseconds + 20, 50, Safety.TotalMilliseconds));
        }
    }

    private void StartWaitingJob()
    {
        while (!_stop.IsCancellationRequested)
        {
            PilotJob? job;
            lock (_pilot) job = _pilot.Next(DateTime.UtcNow, _host.Busy(), ToolLauncher.IsQuiet);
            if (job is null) return;
            if (job.Task == "modes.prepare")
            {
                AppSettings.Change(_station, x => x with { PreparedAt = DateTime.UtcNow, PreparedModes = ModeDrivers.All.Count() });
                using var _ = Doing.Begin("فحص تعاريف الأوضاع");
                if (ModeDriverStore.Status().All(m => m.Ready)) continue;      // everything is there: nothing to show
            }
            if (_host.StartJob(job)) continue;                                  // one runs now (then Next gives nothing), or it was refused for good
            lock (_pilot) _pilot.PutBack(job, DateTime.UtcNow);
            return;
        }
    }

    /// <summary>One look at the USB devices; only when something changed (or <paramref name="force"/>) is anything else read.</summary>
    private void Look(bool force)
    {
        using var _ = Doing.Begin("قراءة أجهزة USB");
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var list = UsbScanner.Scan();
        long tScan = watch.ElapsedMilliseconds;
        var now = DateTime.UtcNow;
        var phones = list.Where(d => d.Phone is not null).ToList();
        _links.Observe(now, phones.Select(d => d.InstanceId));
        Volatile.Write(ref _flashMode, phones.Any(p => p.Phone is { Service: true }));
        bool quiet = ToolLauncher.IsQuiet;
        lock (_pilot)
            _pilot.See(now, list.Select(d => new PilotDevice(d.InstanceId, d.ErrorCode, d.Model.Length > 0 ? d.Model : d.Phone?.Label ?? d.Name, d.Phone is { Brand: not "UsbDk" })).ToList(), quiet);
        string json = JsonSerializer.Serialize(new { ev = "usb", data = list }, Bridge.Json);
        if (json == _lastUsb && !force) return;
        _lastUsb = json;
        lock (_last) _last["usb"] = json;
        _host.Push(json);
        WriteChanges(list);

        // while Windows is still installing the phone's drivers, its hub and driver properties are left alone:
        // reading them in the middle of an install only slows it down
        if (phones.Count > 0) DeviceProps.WaitInstalls(TimeSpan.FromSeconds(10));
        _stop.Token.ThrowIfCancellationRequested();
        UsbLinkReader.Keep(phones.Select(p => p.InstanceId));
        // a phone maker's keyboard, mouse, monitor hub or camera is no phone: when any part of a device is a
        // peripheral (or the device is a hub), none of its parts gets a cable verdict
        var notPhones = UsbLinkReader.NotPhones(phones.Select(p => p.InstanceId));
        bool open = _host.PageOpen();
        var links = new List<(string InstanceId, LinkVerdict Verdict)>();
        // the cable check asks the USB hub itself: only for a page that shows it
        if (open)
            foreach (var p in phones)
            {
                if (!p.DriverOk || UsbLinkAdvice.PhoneKey(p.InstanceId) is not { } key || notPhones.Contains(key)) continue;
                links.Add((p.InstanceId, UsbLinkAdvice.Judge(UsbLinkReader.Read(p.InstanceId, ask: !quiet), UsbLinkAdvice.ExpectsHighSpeed(p.Phone), _links.Drops(key, now))));
            }
        var swapped = GuardStore.Observe(_station, list);
        lock (_pilot)
            _pilot.Swapped(DateTime.UtcNow, swapped.Select(r => new PilotSwap(r.Entry.Key, r.InstanceId, r.Entry.Label, r.State == "replaced",
                AutoHeal.AutoMayRestore(UsbScanner.PhoneOf(r.InstanceId)?.Service == true, r.Working))).ToList(), quiet);
        long tLinks = watch.ElapsedMilliseconds;

        // who each phone is (model), read without unlocking it: the USB name, Samsung Download mode, or fastboot.
        // The phone itself is asked only while ALYMAN is in front (see PhoneIdentityReader.ReadAsync)
        bool probe = _host.InFront() && !quiet;
        var idents = PhoneIdentityReader.ReadAsync(_station, phones, probe, _stop.Token).GetAwaiter().GetResult();
        long tIdent = watch.ElapsedMilliseconds;
        Volatile.Write(ref _unfinished, phones.Count > 0 && (!open || !probe && idents.Values.Any(i => i.Model.Length == 0)));

        // «سجل الزبائن»: each phone's visit follows the list (model, brand and modes only, nothing personal)
        var seen = phones.Where(p => p.Phone is { Brand: not "UsbDk" })
            .GroupBy(Whole, StringComparer.OrdinalIgnoreCase)
            .Where(g => !notPhones.Contains(g.Key))
            .Select(g =>
            {
                var mode = g.First().Phone!;
                return new SeenPhone(g.Key, mode.Brand, mode.Mode.Length > 0 ? mode.Mode : mode.Label, ModelOf(g, idents));
            }).ToList();
        JobBookStore.Change(_station, f => JobBook.Observe(f, DateTime.Now, seen));

        Announce(list, phones, notPhones, idents, open);
        Send("ident", idents.Select(kv => new { instanceId = kv.Key, kv.Value.Model, kv.Value.Extra, kv.Value.Source, kv.Value.Note }).ToList());
        Send("link", new
        {
            links = links.Select(l => new { l.InstanceId, l.Verdict.Level, l.Verdict.Chip, l.Verdict.Advice }).ToList(),
            failed = list.Count(d => UsbLinkAdvice.IsFailedLink(d.InstanceId)),
        });
        Send("guard", swapped.Select(Bridge.GuardJson).ToList());
        Send("cards", Cards(list, phones, notPhones, links, swapped, idents));

        // slow looks are written down with where the time went, so a help report shows it
        if (watch.ElapsedMilliseconds > 4000)
            AppLog.Warn("فحص USB بطيء: " + watch.ElapsedMilliseconds + " ms (القائمة " + tScan + "، انتظار ويندوز والكابل والحارس " + (tLinks - tScan) + "، الموديل " + (tIdent - tLinks)
                        + "، الباقي " + (watch.ElapsedMilliseconds - tIdent) + ")");
    }

    /// <summary>
    /// What came and what left, in the log: a loose cable or a dying hub that drops devices again and again freezes a
    /// PC by itself, and this shows it. Names and VID/PID only; at most 300 lines a day.
    /// </summary>
    private void WriteChanges(IReadOnlyList<UsbDevice> list)
    {
        var before = _before;
        _before = list;
        if (before is null) return;
        if (_usbDay != DateTime.Today) { _usbDay = DateTime.Today; _usbLines = 0; }
        if (_usbLines >= 300) return;
        var old = before.Select(d => d.InstanceId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var now = list.Select(d => d.InstanceId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        static string Say(IEnumerable<UsbDevice> ds) => string.Join("، ", ds.Take(6).Select(d =>
        {
            string[] id = d.InstanceId.Split('\\');
            // a phone may carry its owner's name: its kind is written instead
            return (d.Phone?.Label ?? (d.Name.Length > 0 ? d.Name : "جهاز")) + " [" + (id.Length > 1 ? id[1] : string.Empty) + "]" + (d.ErrorCode != 0 ? " رمز " + d.ErrorCode.ToString(CultureInfo.InvariantCulture) : string.Empty);
        }));
        var came = list.Where(d => !old.Contains(d.InstanceId)).ToList();
        var left = before.Where(d => !now.Contains(d.InstanceId)).ToList();
        if (came.Count > 0) { _usbLines++; AppLog.Info("USB انوصل: " + Say(came)); }
        if (left.Count > 0) { _usbLines++; AppLog.Info("USB انفصل: " + Say(left)); }
    }

    private static string Whole(UsbDevice d) => UsbLinkAdvice.PhoneKey(d.InstanceId) ?? d.InstanceId;

    private static string ModelOf(IEnumerable<UsbDevice> rows, Dictionary<string, PhoneIdentity> idents) =>
        rows.Select(r => idents.GetValueOrDefault(r.InstanceId)?.Model).FirstOrDefault(m => !string.IsNullOrEmpty(m)) ?? string.Empty;

    private static List<PhonePart> PartsOf(IEnumerable<UsbDevice> rows, IReadOnlyList<string> working) => rows.Select(r => new PhonePart(r.InstanceId, r.Name, r.ErrorCode,
        r.ErrorCode != 0 && DeviceProblem.Triage(r.InstanceId, r.Name, [], working) is not null)).ToList();

    /// <summary>
    /// One card per plugged phone (all its USB parts together): a light, one sentence and one button, from the fixed
    /// rules of <see cref="NextSteps"/>.
    /// </summary>
    private static List<object> Cards(IReadOnlyList<UsbDevice> all, List<UsbDevice> phones, HashSet<string> notPhones,
        List<(string InstanceId, LinkVerdict Verdict)> links, IReadOnlyList<GuardRow> swapped, Dictionary<string, PhoneIdentity> idents)
    {
        var working = all.Where(d => d.DriverOk).Select(d => d.InstanceId).ToList();
        var cards = new List<object>();
        foreach (var g in phones.Where(p => p.Phone is { Brand: not "UsbDk" }).GroupBy(Whole, StringComparer.OrdinalIgnoreCase))
        {
            if (notPhones.Contains(g.Key)) continue;
            var rows = g.ToList();
            var mode = rows[0].Phone!;
            string model = ModelOf(rows, idents) is { Length: > 0 } known ? known : rows.Select(r => r.Model).FirstOrDefault(m => m.Length > 0) ?? string.Empty;
            var parts = PartsOf(rows, working);
            var link = links.FirstOrDefault(l => rows.Any(r => r.InstanceId.Equals(l.InstanceId, StringComparison.OrdinalIgnoreCase))).Verdict;
            var guard = swapped.FirstOrDefault(x => x.State == "replaced" && rows.Any(r => r.InstanceId.Equals(x.InstanceId, StringComparison.OrdinalIgnoreCase)));
            bool adb = rows.Any(r => r.DriverOk && r.Name.Contains("ADB", StringComparison.OrdinalIgnoreCase));
            var sit = new PhoneSituation(g.Key, model.Length > 0 ? model : mode.Label, mode, parts,
                link?.Level ?? string.Empty, link?.Chip ?? string.Empty, link?.Advice ?? string.Empty, guard?.Entry.Key ?? string.Empty, adb);
            var step = NextSteps.Decide(sit);
            cards.Add(new
            {
                key = g.Key, title = sit.Title, mode = mode.Label, family = mode.Family.ToString(), model, level = step.Level.ToString(),
                step.Rule, step.Sentence, step.Action, step.Arg, step.Label, step.HelpTitle, step.Help, ids = rows.Select(r => r.InstanceId).ToList(),
            });
        }
        return cards;
    }

    /// <summary>
    /// In the background, a phone that arrives (or switches mode) is told beside the clock: who it is and whether its
    /// driver works. A Windows notification only: it never takes the focus from the tool in front.
    /// </summary>
    private void Announce(IReadOnlyList<UsbDevice> all, List<UsbDevice> phones, HashSet<string> notPhones, Dictionary<string, PhoneIdentity> idents, bool open)
    {
        var now = phones
            .Where(p => p.Phone is { Brand: not "UsbDk" } && !notPhones.Contains(Whole(p)))     // UsbDk: Chimera holding a phone, not a new one
            .GroupBy(p => Whole(p) + "|" + p.Phone!.Label, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
        var before = _seenPhones;
        _seenPhones = now.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (before is null || open) return;          // the first look at start is no arrival; an open page shows it itself
        var fresh = now.Where(kv => !before.Contains(kv.Key)).Select(kv => kv.Value).ToList();
        if (fresh.Count == 0) return;
        var wholesBefore = before.Select(k => k[..k.LastIndexOf('|')]).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var working = all.Where(d => d.DriverOk).Select(d => d.InstanceId).ToList();
        PhonePart? Fault(List<UsbDevice> rows) => NextSteps.Fault(PartsOf(rows, working));
        bool allOk = fresh.All(rows => Fault(rows) is null);
        var lines = fresh.Take(3).Select(rows =>
        {
            string model = ModelOf(rows, idents);
            return (model.Length > 0 ? model + " · " : string.Empty) + rows[0].Phone!.Label + Fault(rows) switch
            {
                null => "  ✔ التعريف شغّال",
                { Code: 1 or 28 } => "  ✖ ناقصه تعريف",
                { } bad => "  ✖ فيه مشكلة (رمز " + bad.Code.ToString(CultureInfo.InvariantCulture) + ")",
            };
        });
        string title = fresh.Count > 1 ? "انوصل " + fresh.Count.ToString(CultureInfo.InvariantCulture) + " أجهزة"
            : wholesBefore.Contains(Whole(fresh[0][0])) ? "الجوال بدّل وضعه" : "انوصل جوال";
        _host.Notify(title, string.Join("\n", lines) + (allOk ? string.Empty : "\nكبسة هون لتفتح ALYMAN"), allOk);
    }

    public void Dispose()
    {
        ToolLauncher.Changed -= Wake;
        _stop.Cancel();
        // a look can be waiting for Windows' own driver install: it is a background thread, never waited for long
        if (_thread is null || _thread.Join(1500)) { _wake.Dispose(); _stop.Dispose(); }
    }
}

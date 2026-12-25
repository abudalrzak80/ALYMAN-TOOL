namespace Alyman.Core.Pc;

/// <summary>A USB device as the live list has it now.</summary>
/// <param name="Title">What to call it in the job's title: its model, else its mode, else its name.</param>
/// <param name="Phone">A phone (any brand) or a phone in a flash mode, not another part of the PC.</param>
public sealed record PilotDevice(string Id, int Code, string Title, bool Phone = false);

/// <summary>A phone whose kept driver Windows replaced (see the driver guard).</summary>
/// <param name="MayRestore">Putting the driver back cannot cut off a flashing tool (see AutoHeal.AutoMayRestore).</param>
public sealed record PilotSwap(string Key, string InstanceId, string Label, bool Replaced, bool MayRestore);

/// <summary>A job to start now, by the bridge's own task names.</summary>
public sealed record PilotJob(string Task, string Arg, string Title);

/// <summary>
/// What ALYMAN does by itself, decided in one place with an explicit clock: give a phone that arrives without a
/// driver one, put a swapped driver back, and once a week prepare the phone modes. It lived in the page's script,
/// which kept a whole browser alive in the background just for this; now the background needs no page at all.
/// Nothing runs while a flashing tool opened from ALYMAN runs (quiet), and only one job runs at a time.
/// </summary>
public sealed partial class AutoPilot
{
    /// <summary>
    /// A phone that was just plugged shows "no driver" for a few seconds while Windows installs one by itself: the
    /// repair waits this long, looks again, and starts only when the mark is still there.
    /// </summary>
    public static readonly TimeSpan Settle = TimeSpan.FromSeconds(10);

    /// <summary>The same device is not tried again within this time: no loops.</summary>
    public static readonly TimeSpan Again = TimeSpan.FromMinutes(10);

    /// <summary>
    /// What is missing then comes with a flash tool, not from the network: once a week is enough. A phone that needs one
    /// of them is repaired on arrival anyway.
    /// </summary>
    public static readonly TimeSpan PrepareEvery = TimeSpan.FromDays(7);

    /// <summary>A device can show up a moment before Windows sees that it has no driver: still the same arrival.</summary>
    public static readonly TimeSpan Arriving = TimeSpan.FromSeconds(60);

    /// <summary>Driver problems; never 22 (disabled by hand) or 43 (hardware).</summary>
    private static readonly HashSet<int> Codes = [1, 10, 18, 28, 31, 32, 37, 39, 48, 52];

    private readonly Dictionary<string, DateTime> _tried = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DateTime> _swapTold = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DateTime> _since = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _staged = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<(PilotDevice Device, DateTime Due)> _heal = [];
    private readonly List<PilotSwap> _guard = [];
    private Dictionary<string, PilotDevice>? _now;
    private DateTime? _prepareDue;

    /// <summary>«تعريف تلقائي»: off means nothing at all is done by itself.</summary>
    public bool Enabled { get; private set; } = true;

    public void SetEnabled(bool on)
    {
        Enabled = on;
        if (on) return;
        _heal.Clear();
        _guard.Clear();
        _prepareDue = null;
    }

    /// <summary>
    /// The live list changed. What was there at the first look is no arrival, except a phone with no driver at all: it
    /// was plugged in before ALYMAN was opened, and it waits for the same thing.
    /// </summary>
    public void See(DateTime now, IReadOnlyList<PilotDevice> devices, bool quiet)
    {
        ArgumentNullException.ThrowIfNull(devices);
        var before = _now;
        _now = new Dictionary<string, PilotDevice>(StringComparer.OrdinalIgnoreCase);
        foreach (var d in devices)
        {
            _now[d.Id] = d;
            if (before is null || !before.ContainsKey(d.Id)) _since[d.Id] = now;
        }
        foreach (var gone in _since.Keys.Where(id => !_now.ContainsKey(id)).ToList()) _since.Remove(gone);
        if (!Enabled || quiet) return;
        foreach (var d in devices)
        {
            if (!Codes.Contains(d.Code)) continue;
            if (before is null)
            {
                if (!d.Phone || d.Code is not (1 or 28)) continue;
            }
            else if (before.TryGetValue(d.Id, out var was) && (Codes.Contains(was.Code) || now - _since[d.Id] > Arriving)) continue;
            if (_tried.TryGetValue(d.Id, out var last) && now - last < Again) continue;
            _tried[d.Id] = now;
            _heal.RemoveAll(h => h.Device.Id.Equals(d.Id, StringComparison.OrdinalIgnoreCase));
            _heal.Add((d, now + Settle));
        }
        foreach (var old in _tried.Where(t => now - t.Value >= Again).Select(t => t.Key).ToList()) _tried.Remove(old);
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"^USB\\VID_[0-9A-F]{4}&PID_[0-9A-F]{4}(&MI_[0-9A-F]{2})?(?=\\)", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant)]
    private static partial System.Text.RegularExpressions.Regex Hardware();

    /// <summary>The guard saw swapped drivers. The ones that may go back by themselves are queued, once per 10 minutes each.</summary>
    public void Swapped(DateTime now, IReadOnlyList<PilotSwap> swaps, bool quiet)
    {
        ArgumentNullException.ThrowIfNull(swaps);
        if (!Enabled || quiet) return;
        foreach (var s in swaps)
        {
            if (!s.Replaced || !s.MayRestore) continue;
            if (_swapTold.TryGetValue(s.InstanceId, out var last) && now - last < Again) continue;
            _swapTold[s.InstanceId] = now;
            // the guard knows the exact driver: it goes before the general repair of the same device
            _heal.RemoveAll(h => h.Device.Id.Equals(s.InstanceId, StringComparison.OrdinalIgnoreCase));
            if (!_guard.Any(g => g.Key.Equals(s.Key, StringComparison.OrdinalIgnoreCase))) _guard.Add(s);
        }
    }

    /// <summary>The weekly preparation of the phone modes is wanted from then on.</summary>
    public void PrepareAt(DateTime due) => _prepareDue = Enabled ? due : null;

    /// <summary>
    /// The next job to start now, taken off the queue; null when there is none, when one runs (<paramref name="busy"/>)
    /// or when a flashing tool runs. Swapped drivers first, then arrivals whose mark is still there, then the weekly one.
    /// </summary>
    public PilotJob? Next(DateTime now, bool busy, bool quiet)
    {
        if (!Enabled || busy) return null;
        if (quiet)
        {
            // what arrived before the tool was opened is the tool's business now
            _heal.Clear();
            _guard.Clear();
            return null;
        }
        while (_guard.Count > 0)
        {
            var g = _guard[0];
            _guard.RemoveAt(0);
            if (_now is not null && !_now.ContainsKey(g.InstanceId)) continue;      // it left meanwhile
            return new PilotJob("guard.restore", g.Key, "الحارس: إرجاع تعريف " + g.Label);
        }
        for (int i = 0; i < _heal.Count;)
        {
            var (seen, due) = _heal[i];
            if (due > now) { i++; continue; }
            _heal.RemoveAt(i);
            if (_now is null || !_now.TryGetValue(seen.Id, out var d))
            {
                // a flash mode lasts seconds: it left before a driver could be given to it. Windows gets that driver now,
                // so the next time the phone shows up like this it works from the first second (once for each kind)
                if (seen.Phone && seen.Code is 1 or 28 && Hardware().Match(seen.Id) is { Success: true } hw && _staged.Add(hw.Value))
                    return new PilotJob("modes.stage", hw.Value.ToUpperInvariant(), "تجهيز تعريف " + (seen.Title.Length > 0 ? seen.Title : hw.Value) + " للتوصيلة الجاية");
                continue;
            }
            if (!Codes.Contains(d.Code)) continue;            // Windows fixed it by itself
            return new PilotJob("pc.autoheal", d.Id, "إصلاح تلقائي: " + (d.Title.Length > 0 ? d.Title : d.Id));
        }
        if (_prepareDue is { } p && p <= now && _heal.Count == 0)
        {
            _prepareDue = null;
            return new PilotJob("modes.prepare", string.Empty, "تجهيز تلقائي لتعاريف أوضاع الجوال");
        }
        return null;
    }

    /// <summary>The job was refused (another one won the race): it goes back to the front.</summary>
    public void PutBack(PilotJob job, DateTime now)
    {
        ArgumentNullException.ThrowIfNull(job);
        if (!Enabled) return;
        if (job.Task == "pc.autoheal")
        {
            if (_now is not null && _now.TryGetValue(job.Arg, out var d)) _heal.Insert(0, (d, now + TimeSpan.FromSeconds(5)));
        }
        else if (job.Task == "modes.stage")
        {
            _staged.Remove(job.Arg);
            _heal.Add((new PilotDevice(job.Arg + "\\", 28, string.Empty, Phone: true), now + TimeSpan.FromSeconds(5)));
        }
        else if (job.Task == "modes.prepare") _prepareDue = now + TimeSpan.FromMinutes(1);
        else if (job.Task == "guard.restore") _swapTold.Clear();       // seen again at the next change of the list
    }

    /// <summary>When to call <see cref="Next"/> again if nothing changes before; null: only when something does.</summary>
    public DateTime? Wake()
    {
        if (!Enabled) return null;
        // the weekly job waits for the arrivals, so its own time does not count before they are done
        return _heal.Count > 0 ? _heal.Min(h => h.Due) : _prepareDue;
    }
}

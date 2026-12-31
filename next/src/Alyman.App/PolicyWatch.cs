using System.Diagnostics.Eventing.Reader;
using System.Text.Json;
using Alyman.Core.Drivers;
using Alyman.Windows;

namespace Alyman.App;

/// <summary>
/// Keeps an eye on Microsoft's driver policy and tells the technician before a flashing driver stops, or the moment
/// Windows stops one. Only on a Windows the policy comes to. It reads and tells; it never touches the policy.
/// Like the weekly copy it has no clock of its own: the engine calls <see cref="Pass"/> at each of its turns.
/// </summary>
internal sealed class PolicyWatch : IDisposable
{
    private static readonly TimeSpan AfterStart = TimeSpan.FromMinutes(3);
    private static readonly TimeSpan LookAgain = TimeSpan.FromHours(6);
    /// <summary>Between two things to tell: a balloon is on the screen for some seconds.</summary>
    private static readonly TimeSpan Between = TimeSpan.FromMinutes(1);

    private readonly string _station;
    private readonly Func<bool> _held;
    private readonly Action<string, string, bool> _notify;
    private readonly Action<string> _push;
    private readonly bool _here;
    private readonly CancellationTokenSource _stop = new();
    private readonly EventLogWatcher? _log;
    private DateTime _next;
    private bool _written, _stopped;
    private Task? _run;
    private PolicyReport? _last;

    /// <param name="held">Something is at work: the look waits, but for a driver Windows stopped at this moment.</param>
    /// <param name="wake">Asks the engine for a turn now.</param>
    /// <param name="afterStart">How long the program has run before the first look; three minutes unless a test says otherwise.</param>
    public PolicyWatch(string station, Func<bool> held, Action<string, string, bool> notify, Action<string> push, Action wake, TimeSpan? afterStart = null)
    {
        _station = station; _held = held; _notify = notify; _push = push;
        _next = DateTime.UtcNow + (afterStart ?? AfterStart);
        _here = DriverPolicyStore.Build() >= DriverPolicy.FirstBuild;
        if (!_here) return;
        try
        {
            _log = new EventLogWatcher(new EventLogQuery(DriverPolicy.LogName, PathType.LogName, DriverPolicyStore.Query));
            _log.EventRecordWritten += (_, e) => { if (Heard(e)) wake(); };
            _log.Enabled = true;
        }
        catch (Exception e) when (e is EventLogException or UnauthorizedAccessException or InvalidOperationException)
        {
            AppLog.Warn("إنذار سياسة ويندوز: ما قدرت اسمع سجل ويندوز، بضل افحصه كل كم ساعة: " + e.Message);
            _log?.Dispose();
            _log = null;
        }
    }

    /// <summary>Windows wrote something down. True when it is worth a look. Runs on a thread of the pool, where nothing may escape: it would end the program.</summary>
    private bool Heard(EventRecordWrittenEventArgs e)
    {
        if (_stop.IsCancellationRequested) return false;
        try
        {
            using var record = e.EventRecord;
            if (record is null || DriverPolicy.Event(record.ToXml()) is not { } written) return false;
            if (written.Stopped) Volatile.Write(ref _stopped, true);
        }
#pragma warning disable CA1031 // the log was emptied or went on meanwhile: the look reads what is there
        catch (Exception x) { AppLog.Info("إنذار سياسة ويندوز: سطر من سجل ويندوز ما انقرا، بقرا السجل من جديد: " + x.Message); }
#pragma warning restore CA1031
        Volatile.Write(ref _written, true);
        return true;
    }

    private bool Running => Volatile.Read(ref _run) is { IsCompleted: false };

    /// <summary>One turn, on the engine's thread. Cheap when nothing is due.</summary>
    public void Pass()
    {
        if (!_here || _stop.IsCancellationRequested || Running) return;
        var now = DateTime.UtcNow;
        // a driver that was stopped just now is why the tool in front of the technician does not work: that cannot wait
        if (!Volatile.Read(ref _stopped) && ((!Volatile.Read(ref _written) && now < _next) || _held())) return;
        Volatile.Write(ref _stopped, false);
        Volatile.Write(ref _written, false);
        _next = now + LookAgain;
        Volatile.Write(ref _run, Task.Run(LookAsync));
    }

    /// <summary>Drivers were added or removed: look again soon, not in six hours.</summary>
    public void Changed()
    {
        if (_here && Volatile.Read(ref _last) is not null) _next = DateTime.UtcNow;
    }

    private async Task LookAsync()
    {
        try
        {
            var r = await DriverPolicyStore.ReportAsync(_station, _stop.Token).ConfigureAwait(false);
            if (DriverPolicy.Alarm(r.Memory, r.Look.Mode, r.Look.Began, r.Drivers, DateTime.UtcNow) is { } alarm)
            {
                DriverPolicyStore.Keep(_station, alarm.After);
                r = r with { Memory = alarm.After };
                AppLog.Warn("إنذار سياسة ويندوز: " + alarm.Title + ": " + alarm.Text);
                _notify(alarm.Title, alarm.Text, false);
                _next = DateTime.UtcNow + Between;
            }
            Show(r);
        }
        catch (OperationCanceledException) { }
#pragma warning disable CA1031 // written down and tried again later; never the end of the program
        catch (Exception e) { AppLog.Error("إنذار سياسة ويندوز", e); }
#pragma warning restore CA1031
    }

    /// <summary>A look somebody took (this one, or the page): what it says is what the first page shows.</summary>
    public void Show(PolicyReport report)
    {
        Volatile.Write(ref _last, report);
        if (!_stop.IsCancellationRequested) _push(JsonSerializer.Serialize(new { ev = "policy", data = State() }, Bridge.Json));
    }

    /// <summary>For the first page: only something that has to be done now, or soon.</summary>
    public object State()
    {
        if (Volatile.Read(ref _last) is not { } r) return new { words = string.Empty, about = Array.Empty<string>() };
        return new { words = DriverPolicy.Notice(r.Look.Mode, r.Look.Began, r.Memory, r.Drivers, DateTime.UtcNow), about = DriverPolicy.NoticeAbout(r.Look.Mode, r.Drivers) };
    }

    public void Dispose()
    {
        _stop.Cancel();
        _log?.Dispose();
        try { Volatile.Read(ref _run)?.Wait(1500); } catch (AggregateException) { }
    }
}

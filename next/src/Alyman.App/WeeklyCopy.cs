using System.Text.Json;
using Alyman.Core;
using Alyman.Core.Pc;
using Alyman.Windows;

namespace Alyman.App;

/// <summary>
/// Makes the weekly copy of the shop by itself. It never stands in the way: it does not start while a job, a flashing
/// tool or a phone in a flash mode is there, stops within a second when one comes, and goes on later from where it was.
/// It has no clock of its own: the engine calls <see cref="Pass"/> at each of its turns (a minute apart at most).
/// </summary>
/// <param name="held">Something is at work that must not be disturbed.</param>
/// <param name="ended">A run ended or gave way.</param>
/// <param name="afterStart">How long the program has run before the first one; four minutes unless a test says otherwise.</param>
internal sealed class WeeklyCopy(string station, Func<bool> held, Action<string, string, bool> notify, Action<string> push, Action ended, TimeSpan? afterStart = null) : IDisposable
{
    private static readonly TimeSpan AfterStart = TimeSpan.FromMinutes(4);
    private static readonly TimeSpan AfterGivingWay = TimeSpan.FromMinutes(5);
    /// <summary>How often a disk that is not there is looked for when Windows says nothing of a new one.</summary>
    private static readonly TimeSpan LookAgain = TimeSpan.FromMinutes(10);

    private readonly CancellationTokenSource _stop = new();
    private readonly DateTime _start = DateTime.UtcNow + (afterStart ?? AfterStart);
    private DateTime _next = DateTime.MinValue;
    private string _drives = string.Empty;
    private Task? _run;

    public bool Running => Volatile.Read(ref _run) is { IsCompleted: false };

    /// <summary>One turn, on the engine's thread. Cheap when nothing is due.</summary>
    public void Pass()
    {
        if (_stop.IsCancellationRequested || Running) return;
        var now = DateTime.UtcNow;
        string drives = string.Concat(Environment.GetLogicalDrives());
        bool changed = drives != _drives;                    // the disk may just have been plugged in
        _drives = drives;
        if (now < _start || now < _next && !changed) return;
        _next = now + LookAgain;
        if (ShopBackupStore.Choice(station) is not { On: true } c) return;
        bool due = ShopBackup.IsDue(c, now);
        if (!due && c.Problem.Length == 0) return;
        bool there = ShopBackupStore.Find(c) is not null;
        if (due && there)
        {
            if (held()) { _next = now + TimeSpan.FromMinutes(1); return; }
            Volatile.Write(ref _run, Task.Run(RunAsync));
            return;
        }
        Remind(c, now, there);
    }

    /// <summary>A disk was chosen or the copy switched on: nothing of the last look counts any more.</summary>
    public void Changed()
    {
        _next = DateTime.UtcNow;
        Say();
    }

    private void Remind(BackupChoice c, DateTime now, bool there)
    {
        if (ShopBackup.Reminder(c, now, there) is not { } words) return;
        ShopBackupStore.Change(station, c.Id, w => w with { Told = now });
        notify("نسخة المحل الأسبوعية", words, false);
        Say();
    }

    private async Task RunAsync()
    {
        bool whole = false;
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
            await using var watch = new System.Threading.Timer(_ => { if (held()) cts.Cancel(); }, null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));      // disposed first, after its last call
            Say();
            ProgramStore.Note(station);          // the list of programs goes along
            var r = await ShopBackupStore.RunAsync(station, new Lines(), cts.Token, behind: true).ConfigureAwait(false);
            var s = ShopBackupStore.State(station);
            if (s.Level == BackupLevel.Good && r.Ok) { whole = true; notify("نسخة المحل الأسبوعية ✔", s.Words, true); }
            else if (ShopBackupStore.Choice(station) is { } c) Remind(c, DateTime.UtcNow, there: true);
        }
        catch (OperationCanceledException)
        {
            _next = DateTime.UtcNow + AfterGivingWay;
            AppLog.Info("نسخة المحل: وقفت لأن في شغل تاني، وبتكمّل بعد شوي من وين ما وصلت");
        }
#pragma warning disable CA1031 // written down and tried again later; never the end of the program
        catch (Exception e) { AppLog.Error("نسخة المحل الأسبوعية", e); }
#pragma warning restore CA1031
        if (whole) AppLog.Info("نسخة المحل: خلصت");
        _ = Task.Run(async () => { await (Volatile.Read(ref _run) ?? Task.CompletedTask).ConfigureAwait(false); Say(); ended(); });       // once Running says so
    }

    public object State()
    {
        var s = ShopBackupStore.State(station);
        return new { s.Level, s.Title, s.Words, s.About, Running };
    }

    private void Say()
    {
        if (!_stop.IsCancellationRequested) push(JsonSerializer.Serialize(new { ev = "backup", data = State() }, Bridge.Json));
    }

    public void Dispose()
    {
        _stop.Cancel();
        // what it was writing has another name until it is whole: it may be cut off anywhere
        try { Volatile.Read(ref _run)?.Wait(1500); } catch (AggregateException) { }
    }

    /// <summary>Its lines go to the program's log: nobody is looking at a panel.</summary>
    private sealed class Lines : IJobLog
    {
        public void Write(LogKind kind, string text)
        {
            // not the names of single files either: the technician may have named one after a customer
            if (kind == LogKind.Progress || text.StartsWith("  ", StringComparison.Ordinal)) return;
            if (kind is LogKind.Bad or LogKind.Warn) AppLog.Warn("نسخة المحل: " + text.Trim());
            else AppLog.Info("نسخة المحل: " + text.Trim());
        }
    }
}

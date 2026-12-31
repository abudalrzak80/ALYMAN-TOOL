using Alyman.Core.Updates;
using Alyman.Windows;

namespace Alyman.App;

/// <summary>
/// Runs the silent update: a check 5 s after start, then every hour (sooner after one that got no answer, see
/// <see cref="UpdateSchedule"/>), when the window is opened, and on demand from the About page.
/// Keeps what the last check found so the page can show it. One check at a time.
/// </summary>
internal sealed class UpdateService : IDisposable
{
    private readonly Updater? _updater = AppUpdate.Create();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _state = new();
    private readonly Action<StagedUpdate> _staged;
    private DateTimeOffset? _lastCheck;
    private string _lastResult = "لم يُفحص بعد";
    private StagedUpdate? _ready;
    /// <summary>Looks in a row that got no answer.</summary>
    private int _failures;

    /// <param name="staged">Called once a new version is in place (from a worker thread).</param>
    public UpdateService(Action<StagedUpdate> staged) => _staged = staged;

    public void Dispose()
    {
        _updater?.Dispose();
        _gate.Dispose();
    }

    /// <summary>The new version that is in place and starts with the next start, or null.</summary>
    public StagedUpdate? Staged { get { lock (_state) return _ready; } }

    public bool Ready => Staged is not null;

    /// <summary>The version that waits for a restart, or null.</summary>
    public string? ReadyVersion => Staged?.Version;

    /// <summary>What the last check found, in one sentence.</summary>
    public string LastWords { get { lock (_state) return _updater is null ? "مطفي بهالنسخة (نسخة تجريبية)" : _lastResult; } }

    public object Status()
    {
        lock (_state)
        {
            return new
            {
                version = AppUpdate.Current.ToString(3),
                enabled = _updater is not null,
                lastCheck = _lastCheck,
                lastResult = _updater is null ? "التحديث التلقائي غير مفعّل: هذه نسخة تطوير وليست من صفحة Releases" : _lastResult,
                exe = AppUpdate.ExePath,
                ready = _ready?.Version,
                logs = AppLog.Folder,
            };
        }
    }

    /// <summary>The technician asks: always a fresh look.</summary>
    public async Task<object> CheckNowAsync(CancellationToken ct)
    {
        await CheckAsync(TimeSpan.Zero, ct).ConfigureAwait(false);
        return Status();
    }

    /// <summary>Is there nothing ready yet, and is the last look older than this?</summary>
    private bool Due(TimeSpan every)
    {
        lock (_state) return _ready is null && (every <= TimeSpan.Zero || UpdateSchedule.IsDue(_lastCheck, DateTimeOffset.Now, every));
    }

    private async Task CheckAsync(TimeSpan every, CancellationToken ct)
    {
        if (_updater is null || !Due(every)) return;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            // asked again after the wait behind another check: that one may just have looked (once is enough), or staged the
            // update, and staging it again would delete the trial marker of the new version (no rollback any more)
            if (!Due(every)) return;
            string result;
            bool answered = false;
            StagedUpdate? staged = null;
            try
            {
                staged = await _updater.CheckAndStageAsync(ct).ConfigureAwait(false);
                result = Words(_updater.LastOutcome, staged);
                answered = _updater.LastOutcome != UpdateOutcome.FeedUnavailable;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception e) when (e is HttpRequestException or IOException or UnauthorizedAccessException or OperationCanceledException)
            {
                // no network, server down, disk full, a timeout…: try again later, never bother the technician
                result = "تعذّر الوصول لخادم التحديث، سيُعاد المحاولة لاحقاً";
                AppLog.Warn("فحص التحديث: " + e.GetType().Name + ": " + e.Message);
            }
#pragma warning disable CA1031 // anything else is logged; the loop must keep going and the app must never fall
            catch (Exception e)
            {
                result = "حدث خطأ أثناء فحص التحديث، سُجّل في ملف السجل";
                AppLog.Error("فحص التحديث", e);
            }
#pragma warning restore CA1031
            lock (_state)
            {
                _lastCheck = DateTimeOffset.Now;
                _lastResult = result;
                _failures = answered ? 0 : _failures + 1;
                if (staged is not null) _ready = staged;
            }
            AppLog.Info("فحص التحديث: " + result);
            if (staged is not null) _staged(staged);
        }
        finally
        {
            try { _gate.Release(); } catch (ObjectDisposedException) { }   // the window closed during a check
        }
    }

    /// <summary>The background loop; ends when the app closes or a version is ready.</summary>
    public async Task RunAsync(CancellationToken ct)
    {
        if (_updater is null) { AppLog.Warn("التحديث التلقائي غير مفعّل في هذه النسخة"); return; }
        AppLog.Info("التحديث التلقائي مفعّل: " + AppUpdate.ExePath);
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(5), ct).ConfigureAwait(false);
            while (true)
            {
                TimeSpan every;
                lock (_state)
                {
                    if (_ready is not null) return;
                    every = UpdateSchedule.After(_failures);
                }
                if (Due(every)) await CheckAsync(every, ct).ConfigureAwait(false);
                else await Task.Delay(TimeSpan.FromMinutes(1), ct).ConfigureAwait(false);      // short: it stands still while the PC sleeps
            }
        }
        catch (OperationCanceledException) { }
    }

    /// <summary>The window was opened: somebody may be waiting for the new version, so an older look is made again now.</summary>
    public async Task OpenedAsync(CancellationToken ct)
    {
        try { await CheckAsync(UpdateSchedule.WhenOpened, ct).ConfigureAwait(false); }
        catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException) { }      // the program closes
    }

    private static string Words(UpdateOutcome o, StagedUpdate? s) => o switch
    {
        UpdateOutcome.UpToDate => "عندك آخر نسخة",
        UpdateOutcome.Staged => "نسخة " + s?.Version + " جاهزة، وتعمل عند إعادة التشغيل",
        UpdateOutcome.FeedUnavailable => "تعذّر الوصول لخادم التحديث، سيُعاد المحاولة لاحقاً",
        UpdateOutcome.BadSignature => "رُفض تحديث: التوقيع غير صحيح",
        UpdateOutcome.BadDownload => "رُفض تحديث: الملف المنزّل غير مطابق، سيُعاد المحاولة لاحقاً",
        UpdateOutcome.Blocked => "النسخة الجديدة لم تعمل على هذا الكمبيوتر، فبقيت النسخة الحالية",
        _ => "لم يُفحص بعد",
    };
}

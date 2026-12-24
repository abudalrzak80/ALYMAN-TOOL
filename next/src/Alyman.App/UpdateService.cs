using Alyman.Windows;

namespace Alyman.App;

/// <summary>
/// Runs the silent update: a check 5 s after start, then every 6 hours, and on demand from the About page.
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

    /// <param name="staged">Called once a new version is in place (from a worker thread).</param>
    public UpdateService(Action<StagedUpdate> staged) => _staged = staged;

    public void Dispose()
    {
        _updater?.Dispose();
        _gate.Dispose();
    }

    /// <summary>A new version is in place and starts with the next start.</summary>
    public bool Ready { get { lock (_state) return _ready is not null; } }

    /// <summary>The version that waits for a restart, or null.</summary>
    public string? ReadyVersion { get { lock (_state) return _ready?.Version; } }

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

    public async Task<object> CheckNowAsync(CancellationToken ct)
    {
        if (_updater is null) return Status();
        lock (_state) { if (_ready is not null) return Status(); }
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            // a check that waited here behind one that just staged the update must not stage it again:
            // that would delete the trial marker of the new version (no rollback any more)
            bool already;
            lock (_state) already = _ready is not null;
            if (already) return Status();
            string result;
            StagedUpdate? staged = null;
            try
            {
                staged = await _updater.CheckAndStageAsync(ct).ConfigureAwait(false);
                result = Words(_updater.LastOutcome, staged);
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
                if (staged is not null) _ready = staged;
            }
            AppLog.Info("فحص التحديث: " + result);
            if (staged is not null) _staged(staged);
            return Status();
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
                await CheckNowAsync(ct).ConfigureAwait(false);
                lock (_state) { if (_ready is not null) return; }
                await Task.Delay(TimeSpan.FromHours(6), ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { }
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

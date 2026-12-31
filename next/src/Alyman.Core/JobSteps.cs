namespace Alyman.Core;

public enum StepState { Waiting, Running, Done, Warn, Skipped }

/// <summary>One stage of a long job, as the technician sees it: a few words, not the whole log.</summary>
public sealed record JobStep(string Key, string Title, StepState State = StepState.Waiting, string Detail = "");

/// <summary>A job log that also shows the job's stages.</summary>
public interface IStepLog : IJobLog
{
    /// <summary>All the stages as they stand now.</summary>
    void Steps(IReadOnlyList<JobStep> steps);
}

/// <summary>Keeps the stages of one job and tells the log each time one changes. Safe to call from several threads.</summary>
public sealed class JobSteps
{
    private readonly object _gate = new();
    private readonly IStepLog? _to;
    private readonly List<JobStep> _steps;

    public JobSteps(IJobLog log, IEnumerable<JobStep> steps)
    {
        _to = log as IStepLog;
        _steps = [.. steps];
        _to?.Steps(Now);
    }

    public IReadOnlyList<JobStep> Now { get { lock (_gate) return [.. _steps]; } }

    public void Begin(string key, string detail = "") => Set(key, StepState.Running, detail);

    public void End(string key, StepState state, string detail) => Set(key, state, detail);

    /// <summary>The job ended before its last stage: nothing may look as if it still ran.</summary>
    public void Stop(string why)
    {
        lock (_gate)
        {
            if (!_steps.Any(s => s.State is StepState.Running or StepState.Waiting)) return;
            for (int i = 0; i < _steps.Count; i++)
                _steps[i] = _steps[i].State switch
                {
                    StepState.Running => _steps[i] with { State = StepState.Warn, Detail = why },
                    StepState.Waiting => _steps[i] with { State = StepState.Skipped },
                    _ => _steps[i],
                };
            _to?.Steps([.. _steps]);
        }
    }

    private void Set(string key, StepState state, string detail)
    {
        // told inside the gate: two threads may not hand over their lists in the wrong order
        lock (_gate)
        {
            int i = _steps.FindIndex(s => s.Key == key);
            if (i < 0) return;
            _steps[i] = _steps[i] with { State = state, Detail = detail };
            _to?.Steps([.. _steps]);
        }
    }
}

/// <summary>The log of something that runs beside the main work: kept back, so its lines do not stand between the others, until it is its turn.</summary>
public sealed class HeldLog(IJobLog to) : IJobLog
{
    private readonly object _gate = new();
    private List<(LogKind Kind, string Text)>? _held = [];

    public void Write(LogKind kind, string text)
    {
        lock (_gate)
        {
            if (_held is not null) { _held.Add((kind, text)); return; }
        }
        to.Write(kind, text);
    }

    /// <summary>Writes what was kept back; from now on every line goes straight on.</summary>
    public void Release()
    {
        lock (_gate)
        {
            foreach (var (kind, text) in _held ?? []) to.Write(kind, text);
            _held = null;
        }
    }
}

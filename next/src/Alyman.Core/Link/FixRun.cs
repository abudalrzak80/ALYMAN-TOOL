using System.Globalization;
using System.Text;

namespace Alyman.Core.Link;

/// <summary>What the technician answered to "Claude wants to repair this".</summary>
public enum Consent { Yes, No, NoAnswer }

/// <summary>
/// The repairs Claude asked for, one request at a time: first the question on this PC's screen, then each repair after
/// the other. A call never waits longer than it was told to: what still waits or runs is asked for again.
/// </summary>
/// <param name="ask">Shows the question and gives the answer (NoAnswer when nobody pressed anything).</param>
/// <param name="run">Runs one repair to its end, writing its lines to the log it gets.</param>
public sealed class FixRun(Func<IReadOnlyList<LinkFix>, Task<Consent>> ask, Func<LinkFix, IJobLog, Task<JobResult>> run)
{
    private enum Step { None, Asking, Running, Refused, NoAnswer, Ended }

    private sealed class Part(LinkFix fix)
    {
        public LinkFix Fix { get; } = fix;
        public List<(LogKind Kind, string Text)> Lines { get; } = [];
        public JobResult? Result { get; set; }
        public bool Started { get; set; }
    }

    private const int KeepLines = 200, ShowLines = 25;

    private readonly object _gate = new();
    private Step _step;
    private List<Part> _parts = [];
    private Task _work = Task.CompletedTask;

    /// <summary>A request waits for its answer or runs now.</summary>
    public bool Active { get { lock (_gate) return _step is Step.Asking or Step.Running; } }

    /// <summary>Starts with the question; false when an earlier request is not over yet.</summary>
    public bool Start(IReadOnlyList<LinkFix> fixes)
    {
        ArgumentNullException.ThrowIfNull(fixes);
        lock (_gate)
        {
            if (_step is Step.Asking or Step.Running) return false;
            _step = Step.Asking;
            _parts = fixes.Select(f => new Part(f)).ToList();
            _work = Task.Run(WorkAsync);
            return true;
        }
    }

    private void Move(Step to) { lock (_gate) _step = to; }

    private async Task WorkAsync()
    {
        List<Part> parts;
        lock (_gate) parts = _parts;
        var last = Step.Ended;
        try
        {
            Consent answer;
            try { answer = await ask(parts.Select(p => p.Fix).ToList()).ConfigureAwait(false); }
#pragma warning disable CA1031 // a question that could not be shown was not approved: nothing runs
            catch (Exception) { answer = Consent.NoAnswer; }
#pragma warning restore CA1031
            if (answer != Consent.Yes) { last = answer == Consent.No ? Step.Refused : Step.NoAnswer; return; }
            Move(Step.Running);
            foreach (var part in parts)
            {
                lock (_gate) part.Started = true;
                JobResult result;
                try { result = await run(part.Fix, new PartLog(this, part)).ConfigureAwait(false); }
#pragma warning disable CA1031 // one repair that breaks must not keep the next ones, or the answer, from coming
                catch (Exception e)
                {
                    Add(part, LogKind.Bad, "ما كمّل: " + e.Message);
                    result = JobResult.Done(false);
                }
#pragma warning restore CA1031
                lock (_gate) part.Result = result;
            }
        }
        finally { Move(last); }
    }

    private void Add(Part part, LogKind kind, string text)
    {
        lock (_gate)
        {
            // a progress line replaces the one before it, as on the page
            if (kind == LogKind.Progress && part.Lines.Count > 0 && part.Lines[^1].Kind == LogKind.Progress) part.Lines.RemoveAt(part.Lines.Count - 1);
            part.Lines.Add((kind, text));
            if (part.Lines.Count > KeepLines) part.Lines.RemoveAt(0);
        }
    }

    /// <summary>What became of it, after waiting for its end no longer than <paramref name="wait"/>.</summary>
    public async Task<LinkAnswer> StateAsync(TimeSpan wait, CancellationToken ct)
    {
        Task work;
        lock (_gate) work = _work;
        try { await work.WaitAsync(wait, ct).ConfigureAwait(false); }
        catch (TimeoutException) { }       // still waiting or running: said below
        lock (_gate)
        {
            return _step switch
            {
                Step.None => new("ما في إصلاح انطلب من هون"),
                Step.Asking => new("عم يستنّى الموافقة: شاشة الكمبيوتر عليها نافذة «Claude بده يصلّح»، ولازم صاحب المحل يكبس «موافق». بعدها استعمل alyman_job"),
                Step.Refused => new("انرفض الإصلاح من شاشة الكمبيوتر، وما انعمل شي", true),
                Step.NoAnswer => new("ما حدا وافق على شاشة الكمبيوتر، فما انعمل شي. لازم يكون في حدا قدّام الكمبيوتر", true),
                _ => new(Words(), _step == Step.Ended && _parts.TrueForAll(p => p.Result is { Ok: false })),
            };
        }
    }

    private string Words()
    {
        var sb = new StringBuilder();
        int done = _parts.Count(p => p.Result is not null);
        sb.Append(_step == Step.Running ? "عم يشتغل" : "خلص").Append(": ").Append(done.ToString(CultureInfo.InvariantCulture)).Append(" من ").Append(_parts.Count.ToString(CultureInfo.InvariantCulture)).Append('\n');
        int show = Math.Max(6, ShowLines * 2 / _parts.Count);
        foreach (var p in _parts)
        {
            sb.Append("== ").Append(p.Fix.Title).Append(": ").Append(p.Result is { } r ? (r.Ok ? "نجح" : "ما نجح") + (r.RestartNeeded ? "، وبده إعادة تشغيل الكمبيوتر" : string.Empty) : p.Started ? "عم يشتغل" : "لسا ما بلش").Append('\n');
            // the end tells the result; of the running one the progress line too
            var lines = p.Lines.Where(l => l.Kind != LogKind.Progress || p.Result is null).ToList();
            if (lines.Count > show) sb.Append("  …\n");
            foreach (var (kind, text) in lines.Skip(lines.Count - show))
                sb.Append("  ").Append(kind switch { LogKind.Ok => "✔ ", LogKind.Warn => "⚠ ", LogKind.Bad => "✖ ", _ => string.Empty }).Append(LinkReport.Line(text, 240)).Append('\n');
        }
        if (_step == Step.Running) sb.Append("لسا ما خلص: استعمل alyman_job");
        return sb.ToString().TrimEnd('\n');
    }

    private sealed class PartLog(FixRun owner, Part part) : IJobLog
    {
        public void Write(LogKind kind, string text) => owner.Add(part, kind, text);
    }
}

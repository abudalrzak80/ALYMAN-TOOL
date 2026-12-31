using System.Diagnostics;
using System.Net;

namespace Alyman.Core.Drivers;

/// <summary>
/// The pace of the searches in Microsoft's drivers library. It refuses them when too many come in a short time ("Too many
/// search requests. Please wait a few minutes"), with a page that looks like one without results: taken for an answer, it would
/// say "no driver" for a part that has one. Searches go out one after another with a pause between them, and one that was
/// refused is asked again later, all the others waiting with it.
/// </summary>
/// <param name="between">The time from one search to the next.</param>
/// <param name="patience">How long to wait after each refusal; after the last one the search has failed. A page that is no answer and no refusal gets only the first two.</param>
public sealed class LibraryPace(TimeSpan between, IReadOnlyList<TimeSpan> patience) : IDisposable
{
    private readonly SemaphoreSlim _turn = new(1);
    private readonly object _gate = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private TimeSpan _next;

    /// <summary>The library refused a search: everything now waits for a while.</summary>
    public event Action? Refused;

    /// <summary>Waits for this search's turn.</summary>
    private async Task TurnAsync(CancellationToken ct)
    {
        await _turn.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            while (true)
            {
                TimeSpan wait;
                lock (_gate)
                {
                    wait = _next - _clock.Elapsed;
                    if (wait <= TimeSpan.Zero) { _next = _clock.Elapsed + between; return; }
                }
                await Task.Delay(wait, ct).ConfigureAwait(false);
            }
        }
        finally { _turn.Release(); }
    }

    private void Hold(TimeSpan time)
    {
        lock (_gate) { if (_clock.Elapsed + time is var t && t > _next) _next = t; }
    }

    /// <summary>The library's answer to one search: a page with results, or the one that says there are none. Never a refusal.</summary>
    /// <exception cref="HttpRequestException">It kept refusing, or answered with a page that is neither.</exception>
    public async Task<string> AskAsync(Func<Task<string>> search, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(search);
        for (int i = 0; ; i++)
        {
            await TurnAsync(ct).ConfigureAwait(false);
            string html = await search().ConfigureAwait(false);
            if (DriverCatalog.IsAnswer(html)) return html;
            bool busy = DriverCatalog.IsBusy(html);
            if (i >= (busy ? patience.Count : Math.Min(2, patience.Count)))
                throw new HttpRequestException(busy ? "المكتبة مشغولة هلّق" : "المكتبة ردّت بصفحة غريبة", null, busy ? HttpStatusCode.TooManyRequests : HttpStatusCode.BadGateway);
            Hold(patience[i]);
            if (busy) Refused?.Invoke();
        }
    }

    public void Dispose() => _turn.Dispose();
}

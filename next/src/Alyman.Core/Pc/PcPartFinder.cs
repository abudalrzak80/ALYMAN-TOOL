using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Alyman.Core.Drivers;

namespace Alyman.Core.Pc;

/// <summary>One page of a search in the drivers library.</summary>
/// <param name="Total">How many rows the whole search has.</param>
public sealed record CatalogPage(IReadOnlyList<CatalogRow> Rows, int Total);

/// <summary>
/// Finds the driver Windows itself would choose for a part, in a library where a common chip has hundreds of rows, most of
/// them for one brand's computers or for another Windows. Each search and each update's page is asked for once: twenty
/// parts of one chip are one question.
/// </summary>
/// <param name="search">A search and the number of its page, from 0.</param>
/// <param name="detail">An update's own page; null when there is nothing on it.</param>
public sealed class PcPartFinder(int build, long maxBytes, Func<string, int, CancellationToken, Task<CatalogPage>> search,
    Func<string, CancellationToken, Task<CatalogDetail?>> detail)
{
    /// <summary>How deep one search is read: a graphics card's own driver can be behind sixty made for single brands.</summary>
    private const int MaxPages = 4;

    /// <summary>Update pages read for one part at most; far fewer when it only may have a newer one.</summary>
    private const int MaxLooks = 90, MaxLooksNewer = 24;

    /// <summary>Update pages asked for at once: they are read in order, but waiting for them one by one is slow.</summary>
    private const int Ahead = 4;

    private readonly ConcurrentDictionary<(string, int), Lazy<Task<CatalogPage>>> _searches = new();
    private readonly ConcurrentDictionary<string, Lazy<Task<CatalogDetail?>>> _details = new(StringComparer.OrdinalIgnoreCase);

    private Task<CatalogPage> Search(string query, int page, CancellationToken ct) => _searches.GetOrAdd((query, page), k => new(() => search(k.Item1, k.Item2, ct))).Value;
    private Task<CatalogDetail?> Detail(string id, CancellationToken ct) => _details.GetOrAdd(id, i => new(() => detail(i, ct))).Value;

    /// <summary>The search's rows in runs, each newest first; a search with more than one page is asked again for this Windows' own rows.</summary>
    private async IAsyncEnumerable<IReadOnlyList<CatalogRow>> Runs(string query, bool newer, [EnumeratorCancellation] CancellationToken ct)
    {
        var first = await Search(query, 0, ct).ConfigureAwait(false);
        if (first.Total > first.Rows.Count)
            foreach (var word in WindowsFit.Words(build).Take(newer ? 1 : 3))
                for (int page = 0; page < MaxPages; page++)
                {
                    var p = await Search(query + " " + word, page, ct).ConfigureAwait(false);
                    yield return DriverCatalog.ForPart(p.Rows, build, maxBytes);
                    if ((page + 1) * DriverCatalog.PageRows >= p.Total || p.Rows.Count == 0) break;
                }
        yield return DriverCatalog.ForPart(first.Rows, build, maxBytes);
    }

    /// <summary>The driver to offer for the part; null when the library has none that is for it and better than the one it has.</summary>
    public async Task<(CatalogRow Row, CatalogDetail Detail)?> FindAsync(PcPart part, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(part);
        var need = PcParts.Need(part);
        if (need == PartNeed.None) return null;
        bool newer = need == PartNeed.Newer;
        int looks = newer ? MaxLooksNewer : MaxLooks;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var query in PcParts.Queries(part))
            await foreach (var run in Runs(query, newer, ct).ConfigureAwait(false))
            {
                // published before the installed driver was made: it cannot be newer
                var rows = run.Where(r => !(newer && part.Date is { } has && r.Date is { } d && d < has.AddDays(-2)) && seen.Add(r.Id)).ToList();
                for (int i = 0; i < rows.Count; i++)
                {
                    if (looks-- <= 0) return null;
                    for (int k = i + 1; k < Math.Min(rows.Count, i + Ahead); k++) _ = Watch(Detail(rows[k].Id, ct));
                    if (await Detail(rows[i].Id, ct).ConfigureAwait(false) is not { } page) continue;
                    var verdict = PcParts.Judge(part, page);
                    if (verdict == PartVerdict.Offer) return (rows[i], page);
                    if (verdict == PartVerdict.NotNewer && newer) return null;        // the newest one for it is already there
                }
            }
        return null;
    }

    /// <summary>A page asked for ahead of time and then not needed must not end the program when it fails.</summary>
    private static async Task Watch(Task t)
    {
        try { await t.ConfigureAwait(false); }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException) { }
    }
}

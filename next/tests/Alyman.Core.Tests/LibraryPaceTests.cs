using System.Net;
using Alyman.Core.Drivers;

namespace Alyman.Core.Tests;

public sealed class LibraryPaceTests
{
    // the marks of the library's own pages, as it sent them
    private const string Busy = """<span id="ctl00_catalogBody_searchString">"USB\VID_35BC&amp;PID_0108"</span><div id="ctl00_catalogBody_searchThrottled" class="noResultsSpacing" role="status"><span>Too many search requests. Please wait a few minutes and try again.</span></div>""";
    private const string None = """<span id="ctl00_catalogBody_noResultText">We did not find any results for </span><span id="ctl00_catalogBody_searchString">"x"</span>""";
    private const string Some = """<span id="ctl00_catalogBody_searchDuration">1 - 25 of 601 (page 1 of 25) </span>""";

    private static LibraryPace Pace(int between = 1, params int[] patience) =>
        new(TimeSpan.FromMilliseconds(between), patience.Select(p => TimeSpan.FromMilliseconds(p)).ToList());

    [Fact]
    public void A_refused_search_is_not_an_empty_one()
    {
        Assert.True(DriverCatalog.IsBusy(Busy));
        Assert.False(DriverCatalog.IsAnswer(Busy));
        Assert.True(DriverCatalog.IsAnswer(None));
        Assert.True(DriverCatalog.IsAnswer(Some));
        Assert.False(DriverCatalog.IsBusy(None));
        Assert.False(DriverCatalog.IsAnswer("<html>The website has encountered a problem</html>"));
        foreach (var f in new[] { "catalog-mtk.html", "catalog-qcom.html", "catalog-realtek-net.html", "catalog-realtek-net-vibranium.html" })
            Assert.True(DriverCatalog.IsAnswer(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", f))), f);
    }

    [Fact]
    public async Task A_refused_search_is_asked_again()
    {
        using var pace = Pace(1, 5, 5, 5);
        int asked = 0;
        Assert.Equal(Some, await pace.AskAsync(() => Task.FromResult(++asked < 3 ? Busy : Some), CancellationToken.None));
        Assert.Equal(3, asked);
    }

    [Fact]
    public async Task One_that_stays_refused_is_a_failure_never_no_driver()
    {
        using var pace = Pace(1, 2, 2);
        int asked = 0;
        var e = await Assert.ThrowsAsync<HttpRequestException>(() => pace.AskAsync(() => { asked++; return Task.FromResult(Busy); }, CancellationToken.None));
        Assert.Equal(HttpStatusCode.TooManyRequests, e.StatusCode);      // with a status: not taken for "no internet"
        Assert.Equal(3, asked);
        Assert.Equal(HttpStatusCode.BadGateway, (await Assert.ThrowsAsync<HttpRequestException>(() => Pace().AskAsync(() => Task.FromResult("<html/>"), CancellationToken.None))).StatusCode);
    }

    [Fact]
    public async Task A_page_that_says_nothing_is_not_waited_for_as_long_as_a_refusal()
    {
        using var pace = Pace(1, 2, 2, 2, 2, 2);
        int asked = 0;
        await Assert.ThrowsAsync<HttpRequestException>(() => pace.AskAsync(() => { asked++; return Task.FromResult("<html/>"); }, CancellationToken.None));
        Assert.Equal(3, asked);
    }

    [Fact]
    public async Task Searches_go_out_one_after_another()
    {
        using var pace = Pace(40);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => pace.AskAsync(() => Task.FromResult(None), CancellationToken.None)));
        Assert.True(clock.ElapsedMilliseconds >= 180, clock.ElapsedMilliseconds + " ms");
    }

    [Fact]
    public async Task A_refusal_holds_the_others_back_too()
    {
        using var pace = Pace(1, 150);
        int told = 0;
        pace.Refused += () => told++;
        bool first = true;
        var clock = System.Diagnostics.Stopwatch.StartNew();      // before the refusal: however slow the machine is, the wait is in it
        var refused = pace.AskAsync(() => { var a = first ? Busy : Some; first = false; return Task.FromResult(a); }, CancellationToken.None);
        long asked = 0;
        await pace.AskAsync(() => { asked = clock.ElapsedMilliseconds; return Task.FromResult(Some); }, CancellationToken.None);
        Assert.True(asked >= 130, asked + " ms");
        Assert.Equal(1, told);
        Assert.Equal(Some, await refused);
    }

    [Fact]
    public async Task A_stop_ends_the_waiting()
    {
        using var pace = Pace(1, 60_000);
        using var cts = new CancellationTokenSource(50);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pace.AskAsync(() => Task.FromResult(Busy), cts.Token));
    }
}

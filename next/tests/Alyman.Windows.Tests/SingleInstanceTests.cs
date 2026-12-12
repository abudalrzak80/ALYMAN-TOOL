namespace Alyman.Windows.Tests;

public sealed class SingleInstanceTests
{
    private static string Unique() => @"Local\alyman-test-" + Guid.NewGuid().ToString("N");

    // a second copy runs in another process; another thread stands in for it here (a mutex belongs to a thread)
    private static bool TakenElsewhere(string name, TimeSpan wait) =>
        Task.Factory.StartNew(() =>
        {
            using var other = SingleInstance.TryTake(name, wait);
            return other is not null;
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default).Result;

    [Fact]
    public void Only_one_copy_runs_at_a_time()
    {
        string name = Unique();
        using (var first = SingleInstance.TryTake(name, TimeSpan.Zero))
        {
            Assert.NotNull(first);
            Assert.False(TakenElsewhere(name, TimeSpan.Zero));      // opened again by mistake: refused
        }
        Assert.True(TakenElsewhere(name, TimeSpan.Zero));           // once the first one closed, it opens
    }

    [Fact]
    public void A_restarted_copy_waits_for_the_old_one_to_close()
    {
        string name = Unique();
        var first = SingleInstance.TryTake(name, TimeSpan.Zero)!;
        var waiting = Task.Factory.StartNew(() =>
        {
            using var next = SingleInstance.TryTake(name, TimeSpan.FromSeconds(10));
            return next is not null;
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        Thread.Sleep(200);
        Assert.False(waiting.IsCompleted);
        first.Dispose();                                             // the old copy finished closing
        Assert.True(waiting.Wait(TimeSpan.FromSeconds(10)) && waiting.Result);
    }
}

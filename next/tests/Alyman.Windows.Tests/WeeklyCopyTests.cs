using System.Diagnostics;
using Alyman.App;
using Alyman.Core.Pc;
using Alyman.Windows;

namespace Alyman.Windows.Tests;

/// <summary>The copy that is made by itself: it must never be in the way of somebody who flashes a phone.</summary>
/// <remarks>
/// Alone, because it takes the time: the copy runs in Windows' background mode, where it gets the processor and the disk
/// only when nobody else wants them. Beside a test that reads every driver it is held up, which is right, and so it also
/// takes longer to notice that it has to stop.
/// </remarks>
[Collection("alone")]
public sealed class WeeklyCopyTests : IDisposable
{
    private readonly string _shop = Directory.CreateTempSubdirectory("alyman-byitself-").FullName;
    private readonly List<(string Text, bool Ok)> _told = [];
    private string? _copy;
    private volatile bool _held;

    public void Dispose()
    {
        Directory.Delete(_shop, recursive: true);
        if (_copy is not null) Directory.Delete(_copy, recursive: true);
    }

    private static async Task<bool> Until(Func<bool> ok, int seconds)
    {
        for (var c = Stopwatch.StartNew(); c.Elapsed.TotalSeconds < seconds; await Task.Delay(50)) if (ok()) return true;
        return ok();
    }

    [Fact]
    public async Task It_waits_for_the_technician_gives_way_at_once_and_goes_on_later()
    {
        // needs a second disk; the build machines have one
        if (ShopBackupStore.Targets(_shop).FirstOrDefault(t => !t.SameDisk && t.FreeBytes > 4L << 30) is not { } disk) return;
        Directory.CreateDirectory(Path.Combine(_shop, "Reports"));
        File.WriteAllText(Path.Combine(_shop, "Reports", "a.html"), "a");
        string big = Path.Combine(_shop, "Reports", "big.bin");
        using (var f = File.Create(big)) f.SetLength(3L << 30);
        Assert.Null(ShopBackupStore.Choose(_shop, disk.Root));
        _copy = ShopBackupStore.Find(ShopBackupStore.Choice(_shop)!);
        Assert.NotNull(_copy);

        _held = true;
        using var weekly = new WeeklyCopy(_shop, () => _held, (_, text, ok) => { lock (_told) _told.Add((text, ok)); }, _ => { }, () => { }, TimeSpan.Zero);
        weekly.Pass();
        Assert.False(weekly.Running);                       // a job, a flashing tool, or a phone in a flash mode

        _held = false;
        weekly.Changed();
        weekly.Pass();
        Assert.True(weekly.Running);
        Assert.True(await Until(() => Directory.EnumerateFiles(_copy, "*" + ShopBackup.PartSuffix, SearchOption.AllDirectories).Any(), 90), "it did not begin to write");

        _held = true;
        var clock = Stopwatch.StartNew();
        Assert.True(await Until(() => !weekly.Running, 10), "it did not stop");
        Assert.True(clock.Elapsed.TotalSeconds < 4, "it stopped after " + clock.Elapsed);
        Assert.Empty(_told);                                // giving way is no failure: nobody is bothered with it
        var c = ShopBackupStore.Choice(_shop)!;
        Assert.True(c.At is null && c.Problem.Length == 0);

        _held = false;
        weekly.Pass();
        Assert.False(weekly.Running);                       // not at once again
        File.Delete(big);
        weekly.Changed();
        weekly.Pass();
        Assert.True(await Until(() => !weekly.Running, 90), "it did not end");
        Assert.True(Assert.Single(_told).Ok);
        Assert.Equal(BackupLevel.Good, ShopBackupStore.State(_shop).Level);
        Assert.Equal("a", File.ReadAllText(Path.Combine(_copy, "Data", "Reports", "a.html")));
        Assert.Empty(Directory.EnumerateFiles(_copy, "*" + ShopBackup.PartSuffix, SearchOption.AllDirectories));

        weekly.Changed();
        weekly.Pass();
        Assert.False(weekly.Running);                       // done for this week
    }
}

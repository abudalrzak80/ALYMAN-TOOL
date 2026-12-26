using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;

namespace Alyman.Windows.Tests;

public class LinkPipeTests
{
    private static string NewName() => "alyman-test-" + Guid.NewGuid().ToString("N");

    private static async Task<string?> Ask(string name, string line)
    {
        await using var c = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
        await c.ConnectAsync(90_000);      // each client that waits holds a thread: twenty of them on a busy machine with two cores take a while
        await c.WriteAsync(Encoding.UTF8.GetBytes(line + "\n"));
        using var r = new StreamReader(c, new UTF8Encoding(false));
        return await r.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(90));
    }

    [Fact]
    public async Task One_question_one_answer_in_Arabic_and_long()
    {
        if (!OperatingSystem.IsWindows()) return;
        string name = NewName(), big = new('ض', 200_000);
        using var p = new LinkPipe(name, (q, _) => Task.FromResult<string?>(q + big));
        Assert.True(p.Start());
        Assert.Equal("سؤال" + big, await Ask(name, "سؤال"));
        Assert.Equal("تاني" + big, await Ask(name, "تاني"));
    }

    [Fact]
    public async Task Nothing_to_say_closes_the_connection()
    {
        if (!OperatingSystem.IsWindows()) return;
        string name = NewName();
        using var p = new LinkPipe(name, (_, _) => Task.FromResult<string?>(null));
        p.Start();
        Assert.Null(await Ask(name, "x"));
    }

    [Fact]
    public async Task More_ask_together_than_there_are_places()
    {
        if (!OperatingSystem.IsWindows()) return;
        string name = NewName();
        using var p = new LinkPipe(name, async (q, ct) => { await Task.Delay(300, ct); return q; });
        p.Start();
        var all = await Task.WhenAll(Enumerable.Range(0, 20).Select(i => Ask(name, "q" + i)));
        Assert.Equal(Enumerable.Range(0, 20).Select(i => "q" + i), all);
    }

    [Fact]
    public async Task A_client_that_leaves_ends_the_work_for_it()
    {
        if (!OperatingSystem.IsWindows()) return;
        string name = NewName();
        var started = new TaskCompletionSource();
        var stopped = new TaskCompletionSource();
        using var p = new LinkPipe(name, async (_, ct) =>
        {
            started.TrySetResult();
            try { await Task.Delay(Timeout.Infinite, ct); } catch (OperationCanceledException) { stopped.TrySetResult(); throw; }
            return "x";
        });
        p.Start();
        var c = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
        await c.ConnectAsync(90_000);
        await c.WriteAsync("q\n"u8.ToArray());
        await started.Task.WaitAsync(TimeSpan.FromSeconds(90));
        await c.DisposeAsync();
        await stopped.Task.WaitAsync(TimeSpan.FromSeconds(90));
    }

    [Fact]
    public async Task An_answer_that_throws_does_not_end_the_link()
    {
        if (!OperatingSystem.IsWindows()) return;
        string name = NewName();
        var seen = new ConcurrentQueue<string>();
        using var p = new LinkPipe(name, (q, _) => { seen.Enqueue(q); return q == "bad" ? throw new FormatException() : Task.FromResult<string?>("ok"); });
        p.Start();
        Assert.Null(await Ask(name, "bad"));
        Assert.Equal("ok", await Ask(name, "good"));
        Assert.Equal(["bad", "good"], seen);
    }

    [Fact]
    public async Task The_name_belongs_to_one_program_and_is_free_again_after_it()
    {
        if (!OperatingSystem.IsWindows()) return;
        string name = NewName();
        var first = new LinkPipe(name, (_, _) => Task.FromResult<string?>("1"));
        Assert.True(first.Start());
        using var second = new LinkPipe(name, (_, _) => Task.FromResult<string?>("2"));
        Assert.False(second.Start());
        Assert.Equal("1", await Ask(name, "x"));
        first.Dispose();
        bool free = false;
        for (int i = 0; i < 40 && !free; i++) { await Task.Delay(100); free = second.Start(); }
        Assert.True(free);
        Assert.Equal("2", await Ask(name, "x"));
    }

    [Fact]
    public void Only_this_user_and_administrators_and_nobody_from_the_network()
    {
        if (!OperatingSystem.IsWindows()) return;
        var rules = LinkPipe.Rules().GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<PipeAccessRule>().ToList();
        using var me = WindowsIdentity.GetCurrent();
        var allowed = rules.Where(r => r.AccessControlType == AccessControlType.Allow).Select(r => ((SecurityIdentifier)r.IdentityReference).Value).ToHashSet();
        Assert.Equal(new HashSet<string> { "S-1-5-18", "S-1-5-32-544", me.User!.Value }, allowed);
        Assert.Equal("S-1-5-2", ((SecurityIdentifier)Assert.Single(rules, r => r.AccessControlType == AccessControlType.Deny).IdentityReference).Value);
        var mine = rules.Single(r => ((SecurityIdentifier)r.IdentityReference).Value == me.User.Value);
        Assert.False(mine.PipeAccessRights.HasFlag(PipeAccessRights.ChangePermissions));
        Assert.False(mine.PipeAccessRights.HasFlag(PipeAccessRights.TakeOwnership));
    }
}

using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;

namespace Alyman.Windows;

/// <summary>
/// ALYMAN's end of the link with Claude: a named pipe of this PC. Not a network port: only programs of the same
/// Windows user can open it, nothing from another PC can, and a program without administrator rights gets no more
/// through it than the answers of the fixed tools behind it. One question and one answer for each connection. While
/// nobody asks, it is one call that Windows holds: no thread, no timer.
/// </summary>
/// <param name="name">The pipe's name.</param>
/// <param name="answer">Answers one line, or null for nothing to say.</param>
public sealed class LinkPipe(string name, Func<string, CancellationToken, Task<string?>> answer) : IDisposable
{
    public const string Name = "alyman-mcp";

    private const int Together = 8, MaxQuestion = 64 * 1024;
    private static readonly TimeSpan AskTime = TimeSpan.FromSeconds(5);

    private readonly CancellationTokenSource _stop = new();

    /// <summary>Why the last <see cref="Start"/> gave false.</summary>
    public string Why { get; private set; } = string.Empty;

    /// <summary>Opens the pipe. False when another program already has this name (its answers would be taken for ALYMAN's).</summary>
    public bool Start()
    {
        NamedPipeServerStream first;
        try { first = Open(PipeOptions.FirstPipeInstance); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Why = e.GetType().Name + ": " + e.Message;
            return false;
        }
        _ = Task.Run(() => LoopAsync(first));
        return true;
    }

    private NamedPipeServerStream Open(PipeOptions more = PipeOptions.None) =>
        NamedPipeServerStreamAcl.Create(name, PipeDirection.InOut, Together, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | more, 0, 0, Rules());

    /// <summary>
    /// ALYMAN runs as administrator and Claude does not, so the same user must be named: Windows' default would let
    /// only administrators in. Whoever comes over the network is refused, whoever they are.
    /// </summary>
    internal static PipeSecurity Rules()
    {
        var s = new PipeSecurity();
        s.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        s.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null), PipeAccessRights.FullControl, AccessControlType.Deny));
        s.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
        s.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
        using var me = WindowsIdentity.GetCurrent();
        // CreateNewInstance is the same bit as "append", which every ordinary program asks for when it opens a pipe to write
        if (me.User is { } user)
            s.AddAccessRule(new PipeAccessRule(user, PipeAccessRights.ReadWrite | PipeAccessRights.CreateNewInstance | PipeAccessRights.Synchronize, AccessControlType.Allow));
        return s;
    }

    private async Task LoopAsync(NamedPipeServerStream first)
    {
        NamedPipeServerStream? next = first;
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                next ??= Open();
                await next.WaitForConnectionAsync(_stop.Token).ConfigureAwait(false);
                var client = next;
                next = null;
                _ = Task.Run(() => ServeAsync(client));
            }
            catch (OperationCanceledException) { break; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ObjectDisposedException)
            {
                // all places are taken, or the one who knocked left at once: the next one is served in a moment
                if (next is not null) await next.DisposeAsync().ConfigureAwait(false);
                next = null;
                try { await Task.Delay(500, _stop.Token).ConfigureAwait(false); } catch (OperationCanceledException) { break; }
            }
        }
        if (next is not null) await next.DisposeAsync().ConfigureAwait(false);
    }

    private async Task ServeAsync(NamedPipeServerStream client)
    {
        await using var _ = client.ConfigureAwait(false);
        try
        {
            using var gone = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
            string? line;
            using (var late = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token))
            {
                late.CancelAfter(AskTime);
                line = await ReadLineAsync(client, late.Token).ConfigureAwait(false);
            }
            if (line is null) return;
            // a client that leaves (Claude's user pressed stop) ends the work for it
            var left = LeftAsync(client, gone);
            if (await answer(line, gone.Token).ConfigureAwait(false) is { } reply)
            {
                await client.WriteAsync(Encoding.UTF8.GetBytes(reply + "\n"), gone.Token).ConfigureAwait(false);
                await client.FlushAsync(gone.Token).ConfigureAwait(false);
                // closed only after the client has read it and left
                await left.WaitAsync(AskTime, _stop.Token).ConfigureAwait(false);
            }
            else await gone.CancelAsync().ConfigureAwait(false);
        }
        catch (Exception e) when (e is IOException or OperationCanceledException or TimeoutException or ObjectDisposedException or InvalidOperationException) { }
#pragma warning disable CA1031 // one bad connection is written down; the link goes on
        catch (Exception e) { AppLog.Error("الربط مع Claude", e); }
#pragma warning restore CA1031
    }

    private static async Task LeftAsync(NamedPipeServerStream client, CancellationTokenSource gone)
    {
        var one = new byte[1];
        try { while (await client.ReadAsync(one, gone.Token).ConfigureAwait(false) > 0) { } }
        catch (Exception e) when (e is IOException or OperationCanceledException or ObjectDisposedException or InvalidOperationException) { }
        try { await gone.CancelAsync().ConfigureAwait(false); } catch (ObjectDisposedException) { }
    }

    /// <summary>One line of UTF-8; null when the client leaves before it ends or sends more than any question needs.</summary>
    private static async Task<string?> ReadLineAsync(Stream s, CancellationToken ct)
    {
        var all = new MemoryStream();
        var part = new byte[4096];
        while (all.Length <= MaxQuestion)
        {
            int n = await s.ReadAsync(part, ct).ConfigureAwait(false);
            if (n == 0) return null;
            int end = Array.IndexOf(part, (byte)'\n', 0, n);
            all.Write(part, 0, end < 0 ? n : end);
            if (end >= 0) return Encoding.UTF8.GetString(all.GetBuffer(), 0, (int)all.Length).TrimEnd('\r');
        }
        return null;
    }

    public void Dispose()
    {
        _stop.Cancel();       // not disposed: a connection that is just ending may still look at it
    }
}

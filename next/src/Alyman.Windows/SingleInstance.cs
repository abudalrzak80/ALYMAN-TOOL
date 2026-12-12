namespace Alyman.Windows;

/// <summary>
/// One copy of the program per Windows session: two copies would both watch USB, heal drivers and install at
/// the same time. The first copy holds a named mutex until it closes; a second copy does not get it and stops.
/// Holds for every copy of the exe, wherever it lies (C:\ALYMAN, a USB kit, Downloads).
/// </summary>
public sealed class SingleInstance : IDisposable
{
    public const string Name = @"Local\ALYMAN-TOOL-one-copy";

    /// <summary>Argument given to the exe that is started by the program itself (after an update or a rollback).</summary>
    public const string RestartArg = "--restarted";

    /// <summary>How long a restarted copy waits for the old one to finish closing.</summary>
    public static readonly TimeSpan RestartWait = TimeSpan.FromSeconds(20);

    private readonly Mutex _mutex;

    private SingleInstance(Mutex mutex) => _mutex = mutex;

    /// <summary>The lock, or null when another copy holds it after <paramref name="wait"/>. Call on the thread that later disposes it.</summary>
    public static SingleInstance? TryTake(string name, TimeSpan wait)
    {
        var mutex = new Mutex(false, name);
        bool owned;
        try { owned = mutex.WaitOne(wait); }
        catch (AbandonedMutexException) { owned = true; }      // the last copy crashed: the lock is free and now ours
        if (owned) return new SingleInstance(mutex);
        mutex.Dispose();
        return null;
    }

    public void Dispose()
    {
        try { _mutex.ReleaseMutex(); } catch (ApplicationException) { }   // not held by this thread any more
        _mutex.Dispose();
    }
}

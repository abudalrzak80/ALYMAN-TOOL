using Alyman.Core;

namespace Alyman.Windows;

/// <summary>The file is there but another program holds it: nothing may be written over it now.</summary>
public sealed class ShopFileBusyException(string name) : IOException(name + ": الملف مفتوح ببرنامج تاني هلّق، ما انكتب عليه شي. جرّب بعد شوي");

/// <summary>Where the copies of the station's own files are.</summary>
public static class ShopFiles
{
    public static string Copies(string stationRoot) => Path.Combine(stationRoot, "Backups", "Data");
}

/// <summary>
/// One of the station's own files (customers' log, tools, driver guard, vault list, settings), read and written through
/// <see cref="SafeFile"/>: a damaged file is put aside and its newest good copy comes back, and a file that cannot be
/// opened is never taken for an empty one and written over. Copies live in Backups\Data at the station.
/// </summary>
/// <param name="name">Its Arabic name, for the log.</param>
/// <param name="path">Where it is, from the station's folder.</param>
/// <param name="isGood">Whether a text is this kind of file at all.</param>
public sealed class ShopFile<T>(string name, Func<string, string> path, Func<string, bool> isGood, Func<string?, T> parse, Func<T, string> serialize)
    where T : class
{
    private readonly object _gate = new();
    private string? _notice;

    /// <summary>What happened to the file in this run (restored from a copy, or put aside); null when nothing did.</summary>
    public string? Notice => Volatile.Read(ref _notice);

    private T? Look(string stationRoot)
    {
        var r = SafeFile.Read(path(stationRoot), ShopFiles.Copies(stationRoot), isGood, DateTime.Now);
        switch (r.State)
        {
            case SafeState.Locked: return null;
            case SafeState.Restored: Tell("كان معطوب (متل انقطاع الكهربا)، ورجّعت آخر نسخة سليمة منه. المعطوب محفوظ: " + r.Aside); break;
            case SafeState.Lost: Tell("كان معطوب وما في نسخة سليمة منه، فبلّشت واحد جديد. المعطوب محفوظ وما انحذف: " + r.Aside); break;
        }
        return parse(r.Text);
    }

    private void Tell(string text)
    {
        AppLog.Warn(name + ": " + text);
        Volatile.Write(ref _notice, name + " " + text);
    }

    /// <summary>To show it. A file that cannot be opened right now shows as empty.</summary>
    public T Read(string stationRoot)
    {
        lock (_gate) return Look(stationRoot) ?? parse(null);
    }

    /// <summary>To change it. Throws <see cref="ShopFileBusyException"/> when it cannot be opened: then nothing may be written.</summary>
    public T ReadToChange(string stationRoot)
    {
        lock (_gate) return Look(stationRoot) ?? throw new ShopFileBusyException(name);
    }

    public void Write(string stationRoot, T file)
    {
        lock (_gate) SafeFile.Write(path(stationRoot), ShopFiles.Copies(stationRoot), serialize(file), isGood, DateTime.Now);
    }

    /// <summary>Applies a change and saves it when something changed. Returns the file as it is now. Throws on a disk problem.</summary>
    public T Change(string stationRoot, Func<T, T> change)
    {
        ArgumentNullException.ThrowIfNull(change);
        lock (_gate)
        {
            var before = ReadToChange(stationRoot);
            var after = change(before);
            if (ReferenceEquals(after, before) || serialize(after) == serialize(before)) return before;
            Write(stationRoot, after);
            return after;
        }
    }
}

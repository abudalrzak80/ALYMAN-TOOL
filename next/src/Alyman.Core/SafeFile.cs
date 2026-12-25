using System.Globalization;
using System.Text;

namespace Alyman.Core;

/// <summary>How a kept file was found.</summary>
public enum SafeState
{
    /// <summary>Never written yet.</summary>
    Missing,
    Good,
    /// <summary>It was damaged; the newest good copy is back in its place.</summary>
    Restored,
    /// <summary>It was damaged and no good copy exists: it was moved aside, nothing was thrown away.</summary>
    Lost,
    /// <summary>It is there but cannot be opened now (another program holds it): it must not be written over.</summary>
    Locked,
}

/// <param name="Text">The good text, or null when there is none to use.</param>
/// <param name="Aside">Where the damaged file was put; null when there was none.</param>
public sealed record SafeText(SafeState State, string? Text, string? Aside = null);

/// <summary>
/// The shop's own small files (customers' log, tools, driver guard, vault list): never lost, whatever happens to the PC.
/// A write reaches the disk before it takes the old file's place, so a power cut leaves the old file or the new one and
/// never zeros. Copies are kept beside it (the last one, and one for each day). A damaged file is put aside, not written
/// over, and the newest good copy takes its place.
/// </summary>
public static class SafeFile
{
    /// <summary>Copies kept, one for each day the file changed.</summary>
    public const int KeepDays = 14;

    /// <summary>Damaged files kept aside.</summary>
    public const int KeepAside = 5;

    /// <summary>The "last" copy is renewed when it is older than this, so little is lost and little is written.</summary>
    public static readonly TimeSpan LastEvery = TimeSpan.FromMinutes(10);

    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    private static string Copy(string copies, string path, string tag) =>
        Path.Combine(copies, Path.GetFileNameWithoutExtension(path) + "-" + tag + Path.GetExtension(path));

    private static bool IsIo(Exception e) => e is IOException or UnauthorizedAccessException;

    /// <summary>The file's text; null when it is not there. Throws when it cannot be opened after a few tries.</summary>
    private static string? Text(string path)
    {
        for (int i = 0; ; i++)
        {
            try
            {
                using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var r = new StreamReader(f, Utf8, detectEncodingFromByteOrderMarks: true);
                return r.ReadToEnd();
            }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return null; }
            catch (Exception e) when (IsIo(e) && i < 4) { Thread.Sleep(60); }      // an antivirus or a backup looks at it for a moment
        }
    }

    private static bool Good(string? text, Func<string, bool> isGood) => !string.IsNullOrWhiteSpace(text) && isGood(text);

    /// <summary>The copies of a file, the best to restore first: the last one, then each day's, newest first.</summary>
    private static List<string> Copies(string path, string copies)
    {
        var list = new List<string>();
        string last = Copy(copies, path, "last");
        if (File.Exists(last)) list.Add(last);
        list.AddRange(Days(path, copies));
        return list;
    }

    private static List<string> Days(string path, string copies)
    {
        if (!Directory.Exists(copies)) return [];
        string stem = Path.GetFileNameWithoutExtension(path) + "-";
        return Directory.EnumerateFiles(copies, stem + "*" + Path.GetExtension(path))
            .Where(f => Path.GetFileNameWithoutExtension(f)[stem.Length..] is { Length: 8 } d && d.All(char.IsAsciiDigit))
            .OrderByDescending(f => Path.GetFileName(f), StringComparer.Ordinal).ToList();
    }

    /// <param name="copies">The folder of its copies.</param>
    /// <param name="isGood">Whether the text is really that file (a cut or zeroed file is not).</param>
    public static SafeText Read(string path, string copies, Func<string, bool> isGood, DateTime now)
    {
        ArgumentNullException.ThrowIfNull(isGood);
        string? text;
        try { text = Text(path); }
        catch (Exception e) when (IsIo(e)) { return new SafeText(SafeState.Locked, null); }
        if (text is null) return new SafeText(SafeState.Missing, null);
        if (Good(text, isGood)) return new SafeText(SafeState.Good, text);

        string aside;
        try
        {
            Directory.CreateDirectory(copies);
            aside = Copy(copies, path, "damaged-" + now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture));
            for (int n = 2; File.Exists(aside); n++) aside = Copy(copies, path, "damaged-" + now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + "-" + n.ToString(CultureInfo.InvariantCulture));
            File.Move(path, aside);
            Prune(Directory.EnumerateFiles(copies, Path.GetFileNameWithoutExtension(path) + "-damaged-*").OrderByDescending(f => f, StringComparer.Ordinal), KeepAside);
        }
        catch (Exception e) when (IsIo(e)) { return new SafeText(SafeState.Locked, null); }      // what cannot be kept aside is not written over

        foreach (var c in Copies(path, copies))
        {
            try
            {
                if (Text(c) is not { } old || !Good(old, isGood)) continue;
                Put(path, old);
                return new SafeText(SafeState.Restored, old, aside);
            }
            catch (Exception e) when (IsIo(e)) { }
        }
        return new SafeText(SafeState.Lost, null, aside);
    }

    /// <summary>
    /// Puts the new text in the file's place. Before it, once a day, a copy of the file as it was (when it is good);
    /// after it the "last" copy, when that one is older than <see cref="LastEvery"/>: so a copy exists from the first write on.
    /// </summary>
    public static void Write(string path, string copies, string text, Func<string, bool> isGood, DateTime now)
    {
        ArgumentNullException.ThrowIfNull(isGood);
        ArgumentNullException.ThrowIfNull(text);
        // a copy that failed never stops the work itself
        try { KeepDay(path, copies, isGood, now); }
        catch (Exception e) when (IsIo(e)) { }
        Put(path, text);
        try { KeepLast(path, copies, text, isGood, now); }
        catch (Exception e) when (IsIo(e)) { }
    }

    private static void KeepDay(string path, string copies, Func<string, bool> isGood, DateTime now)
    {
        string day = Copy(copies, path, now.ToString("yyyyMMdd", CultureInfo.InvariantCulture));
        if (File.Exists(day) || Text(path) is not { } text || !Good(text, isGood)) return;
        Put(day, text);
        Prune(Days(path, copies), KeepDays);
    }

    private static void KeepLast(string path, string copies, string text, Func<string, bool> isGood, DateTime now)
    {
        string last = Copy(copies, path, "last");
        if (File.Exists(last) && (now - File.GetLastWriteTime(last)).Duration() < LastEvery || !Good(text, isGood)) return;
        Put(last, text);
        File.SetLastWriteTime(last, now);
    }

    /// <summary>Written whole and flushed to the disk itself, then moved into place in one step: never half a file.</summary>
    public static void Put(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string tmp = path + ".tmp";
        using (var f = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 65536))
        {
            f.Write(Utf8.GetBytes(text));
            f.Flush(flushToDisk: true);
        }
        File.Move(tmp, path, overwrite: true);
    }

    private static void Prune(IEnumerable<string> newestFirst, int keep)
    {
        foreach (var f in newestFirst.Skip(keep).ToList())
            try { File.Delete(f); } catch (Exception e) when (IsIo(e)) { }
    }
}

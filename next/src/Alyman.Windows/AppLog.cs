using System.Globalization;
using System.Text;

namespace Alyman.Windows;

/// <summary>
/// A plain daily log on disk (logs\alyman-yyyy-MM-dd.log), so a crash at a customer's place leaves a trace.
/// Local only: nothing is sent anywhere. Old files are removed after <see cref="KeepDays"/> days and one day's
/// file stops growing at <see cref="MaxBytes"/>. Never throws: a log must not break the app.
/// </summary>
public sealed class FileLog
{
    public const int KeepDays = 14;
    public const long MaxBytes = 2 * 1024 * 1024;

    private readonly object _gate = new();
    private readonly Func<DateTime> _now;

    /// <param name="folder">Where the files go; created when missing.</param>
    /// <param name="now">The clock; tests pass a fixed one.</param>
    public FileLog(string folder, Func<DateTime>? now = null)
    {
        Folder = folder;
        _now = now ?? (() => DateTime.Now);
    }

    public string Folder { get; }

    /// <summary>The first folder that can be written to, or null when none can.</summary>
    public static FileLog? Open(Func<DateTime>? now, params string[] folders)
    {
        foreach (string f in folders)
        {
            try
            {
                Directory.CreateDirectory(f);
                string probe = Path.Combine(f, ".write-test");
                File.WriteAllText(probe, string.Empty);
                File.Delete(probe);
                var log = new FileLog(f, now);
                log.Prune();
                return log;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { }
        }
        return null;
    }

    public string FileFor(DateTime day) =>
        Path.Combine(Folder, "alyman-" + day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ".log");

    public void Info(string message) => Write("INF", message, null);

    public void Warn(string message) => Write("WRN", message, null);

    public void Error(string message, Exception? e = null) => Write("ERR", message, e);

    private void Write(string level, string message, Exception? e)
    {
        DateTime now = _now();
        var line = new StringBuilder()
            .Append(now.ToString("HH:mm:ss", CultureInfo.InvariantCulture)).Append(" [").Append(level).Append("] ")
            .Append(OneLine(message)).Append(Environment.NewLine);
        if (e is not null)
            foreach (string l in e.ToString().Split('\n'))
                line.Append("    ").Append(l.TrimEnd('\r')).Append(Environment.NewLine);
        lock (_gate)
        {
            try
            {
                string file = FileFor(now);
                var info = new FileInfo(file);
                if (info.Exists && info.Length >= MaxBytes) return;
                File.AppendAllText(file, line.ToString(), Encoding.UTF8);
            }
            catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>Deletes files older than <see cref="KeepDays"/> days.</summary>
    public void Prune()
    {
        DateTime cutoff = _now().Date.AddDays(-KeepDays);
        try
        {
            foreach (string f in Directory.EnumerateFiles(Folder, "alyman-*.log"))
            {
                string stamp = Path.GetFileNameWithoutExtension(f)["alyman-".Length..];
                if (DateTime.TryParseExact(stamp, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) && day < cutoff)
                    File.Delete(f);
            }
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>A message is one line: device text with line breaks cannot fake extra log lines.</summary>
    private static string OneLine(string s) => s.Replace("\r", " ", StringComparison.Ordinal).Replace("\n", " ⏎ ", StringComparison.Ordinal);
}

/// <summary>The app's log. Null-safe: before <see cref="Start"/> or when no folder is writable, calls do nothing.</summary>
public static class AppLog
{
    private static FileLog? _log;

    public static string? Folder => _log?.Folder;

    public static void Start(params string[] folders) => _log = FileLog.Open(null, folders);

    public static void Info(string message) => _log?.Info(message);

    public static void Warn(string message) => _log?.Warn(message);

    public static void Error(string message, Exception? e = null) => _log?.Error(message, e);
}

/// <summary>A job log that writes to the app's log file: for work the program does by itself, in the background.</summary>
public sealed class AppLogJob(string prefix) : Alyman.Core.IJobLog
{
    public void Write(Alyman.Core.LogKind kind, string text)
    {
        string line = prefix + text.Trim();
        if (kind is Alyman.Core.LogKind.Bad or Alyman.Core.LogKind.Warn) AppLog.Warn(line);
        else if (kind is not Alyman.Core.LogKind.Progress) AppLog.Info(line);
    }
}

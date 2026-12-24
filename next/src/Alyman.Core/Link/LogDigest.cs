using System.Globalization;
using System.Text;
using Alyman.Core.Pc;

namespace Alyman.Core.Link;

/// <summary>A warning or error of ALYMAN's log, with how often it came.</summary>
public sealed record LogNote(DateTime Last, bool Error, string Text, int Count);

/// <summary>Reads ALYMAN's own log lines ("HH:mm:ss [WRN] text"; what follows an error is indented).</summary>
public static class LogDigest
{
    private static bool Split(string line, out TimeSpan at, out string level, out string text)
    {
        at = default;
        level = text = string.Empty;
        if (line.Length < 15 || line[8] != ' ' || line[9] != '[' || line[13] != ']') return false;
        if (!TimeSpan.TryParseExact(line.AsSpan(0, 8), @"hh\:mm\:ss", CultureInfo.InvariantCulture, out at)) return false;
        level = line[10..13];
        text = line[14..].Trim();
        return true;
    }

    /// <summary>
    /// Warnings and errors since <paramref name="since"/>, the same one (apart from its numbers) told once, errors
    /// first, then the newest. The moments when the PC hung are counted elsewhere and left out.
    /// </summary>
    public static IReadOnlyList<LogNote> Notes(IEnumerable<(DateTime Day, string Line)> lines, DateTime since, int max)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var found = new Dictionary<string, LogNote>(StringComparer.Ordinal);
        foreach (var (day, line) in lines)
        {
            if (!Split(line, out var time, out string level, out string text) || level is not ("WRN" or "ERR") || StallMeter.IsStall(text)) continue;
            var at = day.Date + time;
            if (at < since) continue;
            string key = level + Shape(text);
            found[key] = found.TryGetValue(key, out var before)
                ? new LogNote(at > before.Last ? at : before.Last, before.Error, at >= before.Last ? text : before.Text, before.Count + 1)
                : new LogNote(at, level == "ERR", text, 1);
        }
        return found.Values.OrderByDescending(n => n.Error).ThenByDescending(n => n.Last).Take(max).ToList();
    }

    private static string Shape(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (char c in text)
        {
            if (!char.IsDigit(c)) sb.Append(c);
            else if (sb.Length == 0 || sb[^1] != '#') sb.Append('#');
        }
        return sb.ToString();
    }

    /// <summary>The last lines of a day, whole lines, no more than <paramref name="maxChars"/> together.</summary>
    public static string Tail(IReadOnlyList<string> lines, int count, bool problemsOnly, int maxChars = 12_000)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var pick = new List<string>();
        bool keep = false;
        foreach (string line in lines)
        {
            if (Split(line, out _, out string level, out _)) keep = !problemsOnly || level is "WRN" or "ERR";
            if (keep && line.Length > 0) pick.Add(line.Length > 400 ? line[..400] + "…" : line);
        }
        int from = Math.Max(0, pick.Count - count), size = 0, start = pick.Count;
        while (start > from && size + pick[start - 1].Length + 1 <= maxChars) size += pick[--start].Length + 1;
        return string.Join('\n', pick.Skip(start));
    }
}

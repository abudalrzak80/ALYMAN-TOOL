using System.Globalization;
using System.Text;

namespace Alyman.Core.Programs;

/// <summary>A place in a YAML text: a value, a list or a set of named places.</summary>
public sealed class YamlNode
{
    public string? Text { get; init; }
    public IReadOnlyList<YamlNode> Items { get; init; } = [];
    public IReadOnlyDictionary<string, YamlNode> Names { get; init; } = Empty;

    private static readonly Dictionary<string, YamlNode> Empty = [];

    /// <summary>The place with that name; an empty one when there is none, so that nobody has to ask twice.</summary>
    public YamlNode this[string name] => Names.TryGetValue(name, out var n) ? n : Nothing;

    public static YamlNode Nothing { get; } = new();
}

/// <summary>
/// Reads the part of YAML that Microsoft's program list is written in (one program writes all of it): block maps and
/// lists, plain and quoted values that may go on over several lines, and literal blocks. Anything else is refused as a
/// whole: a file that is only half understood must not decide what gets installed.
/// </summary>
public static class YamlLite
{
    private const int MaxDepth = 24, MaxText = 4 * 1024 * 1024;

    private sealed class Bad(string why) : Exception(why);

    private readonly record struct Line(int Indent, string Text);

    /// <summary>Null when it is not a text of this kind.</summary>
    public static YamlNode? Read(string? text)
    {
        if (text is null || text.Length > MaxText) return null;
        var lines = text.TrimStart('\uFEFF').ReplaceLineEndings("\n").Split('\n').Select(l => { int i = l.Length - l.TrimStart(' ').Length; return new Line(i, l[i..].TrimEnd()); }).ToList();
        try
        {
            var r = new Reader(lines);
            var node = r.Node(0, 0);
            return r.AtEnd ? node : null;
        }
        catch (Bad) { return null; }
    }

    private sealed class Reader(List<Line> lines)
    {
        private int _at;

        private static bool Skips(Line l) => l.Text.Length == 0 || l.Text[0] == '#' || l.Indent == 0 && l.Text is "---" or "...";

        private void Skip() { while (_at < lines.Count && Skips(lines[_at])) _at++; }

        public bool AtEnd { get { Skip(); return _at >= lines.Count; } }

        private static bool IsItem(string t) => t == "-" || t.StartsWith("- ", StringComparison.Ordinal);

        /// <summary>What begins at the next line, when that is at least that far to the right.</summary>
        public YamlNode Node(int least, int depth)
        {
            if (depth > MaxDepth) throw new Bad("depth");
            if (AtEnd || lines[_at].Indent < least) return YamlNode.Nothing;
            int here = lines[_at].Indent;
            return IsItem(lines[_at].Text) ? List(here, depth) : Map(here, depth);
        }

        private YamlNode List(int indent, int depth)
        {
            var items = new List<YamlNode>();
            while (!AtEnd && lines[_at].Indent == indent && IsItem(lines[_at].Text))
            {
                string rest = lines[_at].Text.Length > 1 ? lines[_at].Text[1..].TrimStart(' ') : string.Empty;
                if (rest.Length == 0) { _at++; items.Add(Node(indent + 1, depth + 1)); continue; }
                if (KeyOf(rest) is null) { items.Add(Value(rest, indent)); continue; }
                // "- Name: x": a map that begins on the line of the dash
                int inner = indent + lines[_at].Text.Length - rest.Length;
                lines[_at] = new Line(inner, rest);
                items.Add(Map(inner, depth + 1));
            }
            return new YamlNode { Items = items };
        }

        private YamlNode Map(int indent, int depth)
        {
            var names = new Dictionary<string, YamlNode>(StringComparer.Ordinal);
            while (!AtEnd && lines[_at].Indent == indent && !IsItem(lines[_at].Text))
            {
                if (KeyOf(lines[_at].Text) is not var (key, rest)) throw new Bad("no name");
                YamlNode value;
                if (rest.Length > 0) value = Value(rest, indent);
                else
                {
                    _at++;
                    // a list may stand as far to the left as the name it belongs to
                    value = !AtEnd && lines[_at].Indent == indent && IsItem(lines[_at].Text) ? List(indent, depth + 1) : Node(indent + 1, depth + 1);
                }
                if (!names.TryAdd(key, value)) throw new Bad("twice");
            }
            if (!AtEnd && lines[_at].Indent > indent) throw new Bad("indent");
            return new YamlNode { Names = names };
        }

        /// <summary>"Name: value" or "Name:"; null when the line is only a value.</summary>
        private static (string Key, string After)? KeyOf(string t)
        {
            if (t[0] is '"' or '\'')
            {
                int end = t.IndexOf(t[0], 1);
                if (end < 0 || end + 1 >= t.Length || t[end + 1] != ':' || end + 2 < t.Length && t[end + 2] != ' ') return null;
                return (t[1..end], t[(end + 2)..].TrimStart(' '));
            }
            int c = t.IndexOf(": ", StringComparison.Ordinal);
            if (c > 0) return (t[..c], t[(c + 2)..].TrimStart(' '));
            return t.EndsWith(':') && t.Length > 1 ? (t[..^1], string.Empty) : null;
        }

        /// <summary>A value that begins on this line; the lines it goes on over are taken too.</summary>
        private YamlNode Value(string first, int indent)
        {
            _at++;
            return new YamlNode
            {
                Text = first[0] switch
                {
                    '"' => Double(first, indent),
                    '\'' => Single(first, indent),
                    '|' or '>' => Block(first, indent),
                    '&' or '*' or '!' or '{' or '[' when first is not ("[]" or "{}") => throw new Bad("another kind"),
                    '[' or '{' => string.Empty,
                    _ => Plain(first, indent),
                },
            };
        }

        /// <summary>The next line of a value that goes on: one line break is a space, an empty line a real one.</summary>
        private bool More(int indent, StringBuilder sb, out string line)
        {
            int empty = 0;
            while (_at < lines.Count && lines[_at].Text.Length == 0) { empty++; _at++; }
            line = string.Empty;
            if (_at >= lines.Count || lines[_at].Indent <= indent) return false;
            line = lines[_at++].Text;
            if (empty == 0) sb.Append(' '); else sb.Append('\n', empty);
            return true;
        }

        private string Plain(string first, int indent)
        {
            var sb = new StringBuilder(Uncommented(first));
            while (More(indent, sb, out string line)) sb.Append(Uncommented(line));
            return sb.ToString().TrimEnd('\n', ' ');
        }

        /// <summary>A line of a value without quotes. A name in it means that the lines were not understood.</summary>
        private static string Uncommented(string t)
        {
            if (t.IndexOf(" #", StringComparison.Ordinal) is > 0 and var c) t = t[..c].TrimEnd();
            return t.Contains(": ", StringComparison.Ordinal) || t.EndsWith(':') ? throw new Bad("a name in a value") : t;
        }

        private string Single(string first, int indent)
        {
            var sb = new StringBuilder();
            string t = first[1..];
            while (true)
            {
                for (int i = 0; i < t.Length; i++)
                {
                    if (t[i] != '\'') { sb.Append(t[i]); continue; }
                    if (i + 1 < t.Length && t[i + 1] == '\'') { sb.Append('\''); i++; continue; }
                    return After(t, i + 1, sb);
                }
                if (!More(indent, sb, out t)) throw new Bad("open quote");
            }
        }

        private string Double(string first, int indent)
        {
            var sb = new StringBuilder();
            string t = first[1..];
            while (true)
            {
                bool joined = false;
                for (int i = 0; i < t.Length; i++)
                {
                    if (t[i] == '"') return After(t, i + 1, sb);
                    if (t[i] != '\\') { sb.Append(t[i]); continue; }
                    if (++i == t.Length) { joined = true; break; }      // the line goes on without a space
                    i = Escape(t, i, sb);
                }
                int mark = sb.Length;
                if (!More(indent, sb, out t)) throw new Bad("open quote");
                if (!joined) continue;
                sb.Length = mark;
                if (t.StartsWith('\\') && t.Length > 1 && t[1] == ' ') t = t[1..];
            }
        }

        private static string After(string t, int at, StringBuilder sb) =>
            t[at..].TrimStart() is "" or ['#', ..] ? sb.ToString() : throw new Bad("after the quote");

        private static int Escape(string t, int i, StringBuilder sb)
        {
            int hex = t[i] switch { 'x' => 2, 'u' => 4, 'U' => 8, _ => 0 };
            if (hex > 0)
            {
                if (i + hex >= t.Length || !int.TryParse(t.AsSpan(i + 1, hex), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out int code)) throw new Bad("escape");
                if (hex == 4) sb.Append((char)code);                    // half of a pair may stand alone here, its other half follows
                else if (Rune.TryCreate(code, out var rune)) sb.Append(rune.ToString());
                else throw new Bad("escape");
                return i + hex;
            }
            sb.Append(t[i] switch
            {
                'n' => '\n', 't' => '\t', 'r' => '\r', '0' => '\0', 'a' => '\a', 'b' => '\b', 'v' => '\v', 'f' => '\f', 'e' => '\u001B',
                'N' => '\u0085', '_' => '\u00A0', 'L' => '\u2028', 'P' => '\u2029', '"' or '\\' or '/' or ' ' or '\t' => t[i],
                _ => throw new Bad("escape"),
            });
            return i;
        }

        /// <summary>"|" keeps the lines as they are, ">" joins them. Nothing the program reads is written so: only its lines have to be taken.</summary>
        private string Block(string first, int indent)
        {
            var sb = new StringBuilder();
            while (_at < lines.Count && (lines[_at].Text.Length == 0 || lines[_at].Indent > indent)) sb.Append(lines[_at++].Text).Append(first[0] == '|' ? '\n' : ' ');
            return sb.ToString().TrimEnd('\n', ' ');
        }
    }
}

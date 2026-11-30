using System;
using System.Collections.Generic;
using System.Linq;

namespace WebCondenser.Internal;

internal sealed class CssComment
{
    public CssComment(string text, int line, int column, int endLine, int endColumn, bool insideRule)
    {
        Text = text;
        Line = line;
        Column = column;
        EndLine = endLine;
        EndColumn = endColumn;
        InsideRule = insideRule;
    }

    // The comment as written, from "/*" to "*/".
    public string Text { get; }

    public int Line { get; }

    public int Column { get; }

    public int EndLine { get; }

    public int EndColumn { get; }

    // True when it sat among a rule's declarations; false when it stood before a rule.
    public bool InsideRule { get; }
}

// Finds the comments of a stylesheet and puts them back into a rewritten copy of it.
internal static class CssComments
{
    public static List<CssComment> Find(string css)
    {
        var found = new List<CssComment>();
        int line = 0, lineStart = 0, depth = 0, i = 0;
        while (i < css.Length)
        {
            char c = css[i];
            if (c == '\n')
            {
                line++;
                lineStart = i + 1;
                i++;
            }
            else if (c == '"' || c == '\'')
            {
                i = Skip(css, i, SkipString(css, i), ref line, ref lineStart);
            }
            else if (c == '/' && i + 1 < css.Length && css[i + 1] == '*')
            {
                int close = css.IndexOf("*/", i + 2, StringComparison.Ordinal);
                int end = close < 0 ? css.Length : close + 2;
                int startLine = line, startColumn = i - lineStart;
                string text = css.Substring(i, end - i);
                i = Skip(css, i, end, ref line, ref lineStart);
                if (close >= 0)
                {
                    char next = NextDelimiter(css, i);
                    found.Add(new CssComment(text, startLine, startColumn, line, i - lineStart, depth > 0 && next != '{'));
                }
            }
            else if (IsUrl(css, i))
            {
                i = Skip(css, i, SkipParentheses(css, i + 3), ref line, ref lineStart);
            }
            else
            {
                depth += c == '{' ? 1 : c == '}' && depth > 0 ? -1 : 0;
                i++;
            }
        }

        return found;
    }

    // Puts the comments into the rewritten stylesheet, guided by a map from its lines to the original's; the map is kept in step.
    public static string Restore(string rewritten, IReadOnlyList<CssComment> comments, SourceMap map)
    {
        if (comments.Count == 0)
        {
            return rewritten;
        }

        var lines = rewritten.Replace("\r\n", "\n").Split('\n').ToList();

        // Where each rule of the original starts in the rewritten file, in the original's order.
        var rules = new List<int[]>();
        for (int l = 0; l < map.Lines.Count; l++)
        {
            foreach (Segment s in map.Lines[l].Where(s => s.Source >= 0))
            {
                rules.Add(new[] { s.SrcLine, s.SrcCol, l });
            }
        }

        rules.Sort((a, b) => a[0] != b[0] ? a[0].CompareTo(b[0]) : a[1].CompareTo(b[1]));

        // A banner at the very top is the one comment the rewrite keeps by itself.
        string head = string.Join("\n", lines.Take(rules.Count == 0 ? lines.Count : rules.Min(r => r[2])));

        var insertions = new List<KeyValuePair<int, string[]>>();
        foreach (CssComment comment in comments)
        {
            bool leading = rules.Count == 0 || !Before(rules[0][0], rules[0][1], comment.EndLine, comment.EndColumn);
            if (leading && head.IndexOf(comment.Text, StringComparison.Ordinal) >= 0)
            {
                continue;
            }

            int[]? owner = comment.InsideRule ? rules.LastOrDefault(r => Before(r[0], r[1], comment.Line, comment.Column)) : null;
            int[]? next = rules.FirstOrDefault(r => !Before(r[0], r[1], comment.EndLine, comment.EndColumn));
            int at;
            string indent;
            if (owner != null && OpeningLine(lines, owner[2]) is int opening)
            {
                at = opening + 1;
                indent = Indent(lines[opening]) + "  ";
            }
            else if (next != null && next[2] < lines.Count)
            {
                at = next[2];
                indent = Indent(lines[at]);
            }
            else
            {
                at = lines.Count;
                while (at > 0 && lines[at - 1].Trim().Length == 0)
                {
                    at--;
                }

                indent = string.Empty;
            }

            string[] text = comment.Text.Replace("\r\n", "\n").Split('\n');
            text[0] = indent + text[0];
            insertions.Add(new KeyValuePair<int, string[]>(at, text));
        }

        // From the end, so the line numbers found above stay right.
        foreach (KeyValuePair<int, string[]> insertion in insertions.Select((x, order) => new { x, order }).OrderByDescending(p => p.x.Key).ThenByDescending(p => p.order).Select(p => p.x))
        {
            lines.InsertRange(insertion.Key, insertion.Value);
            map.InsertEmptyLines(insertion.Key, insertion.Value.Length);
        }

        return string.Join("\n", lines);
    }

    private static bool Before(int line, int column, int otherLine, int otherColumn) =>
        line < otherLine || (line == otherLine && column < otherColumn);

    // The line at or after a rule's start that opens its block.
    private static int? OpeningLine(List<string> lines, int from)
    {
        for (int l = from; l < lines.Count && l < from + 50; l++)
        {
            string text = lines[l].TrimEnd();
            if (text.EndsWith("{", StringComparison.Ordinal))
            {
                return l;
            }

            if (text.EndsWith("}", StringComparison.Ordinal))
            {
                break;
            }
        }

        return null;
    }

    private static string Indent(string line) => line.Substring(0, line.Length - line.TrimStart(' ', '\t').Length);

    // What follows next outside strings, comments and parentheses: '{', ';' or '}'; '\0' at the end.
    private static char NextDelimiter(string css, int i)
    {
        while (i < css.Length)
        {
            char c = css[i];
            if (c == '"' || c == '\'')
            {
                i = SkipString(css, i);
            }
            else if (c == '/' && i + 1 < css.Length && css[i + 1] == '*')
            {
                int close = css.IndexOf("*/", i + 2, StringComparison.Ordinal);
                i = close < 0 ? css.Length : close + 2;
            }
            else if (c == '(')
            {
                i = SkipParentheses(css, i);
            }
            else if (c == '{' || c == ';' || c == '}')
            {
                return c;
            }
            else
            {
                i++;
            }
        }

        return '\0';
    }

    private static bool IsUrl(string css, int i) =>
        i + 3 < css.Length && css[i + 3] == '(' && string.Compare(css, i, "url", 0, 3, StringComparison.OrdinalIgnoreCase) == 0
        && (i == 0 || !(char.IsLetterOrDigit(css[i - 1]) || css[i - 1] == '-' || css[i - 1] == '_'));

    // Index just past the string starting at css[start].
    private static int SkipString(string css, int start)
    {
        char quote = css[start];
        for (int i = start + 1; i < css.Length; i++)
        {
            if (css[i] == '\\')
            {
                i++;
            }
            else if (css[i] == quote)
            {
                return i + 1;
            }
        }

        return css.Length;
    }

    // Index just past the parenthesis matching css[open].
    private static int SkipParentheses(string css, int open)
    {
        int depth = 0;
        for (int i = open; i < css.Length; i++)
        {
            char c = css[i];
            if (c == '"' || c == '\'')
            {
                i = SkipString(css, i) - 1;
            }
            else if (c == '(')
            {
                depth++;
            }
            else if (c == ')' && --depth == 0)
            {
                return i + 1;
            }
        }

        return css.Length;
    }

    // Moves to 'end', counting the line breaks on the way.
    private static int Skip(string css, int from, int end, ref int line, ref int lineStart)
    {
        for (int i = from; i < end && i < css.Length; i++)
        {
            if (css[i] == '\n')
            {
                line++;
                lineStart = i + 1;
            }
        }

        return end;
    }
}

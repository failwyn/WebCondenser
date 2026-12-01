using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

namespace WebCondenser.Internal;

// Minimatch-style patterns: *, **, ?, [abc], {a,b}. Wildcards do not match a leading dot.
internal sealed class Glob
{
    private readonly Regex _regex;

    public Glob(string pattern)
    {
        var sb = new StringBuilder("^");
        Append(sb, pattern.Replace('\\', '/'), atSegmentStart: true);
        sb.Append('$');
        RegexOptions options = RegexOptions.CultureInvariant;
        if (PathUtil.IsWindows)
        {
            options |= RegexOptions.IgnoreCase;
        }

        _regex = new Regex(sb.ToString(), options);
    }

    // Null for a pattern that cannot be read, such as a range written backwards.
    public static Glob? TryCreate(string pattern)
    {
        try
        {
            return new Glob(pattern);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    public bool IsMatch(string relativePath) => _regex.IsMatch(relativePath.Replace('\\', '/'));

    private static void Append(StringBuilder sb, string p, bool atSegmentStart)
    {
        const string NoDot = @"(?!\.)";
        int i = 0;
        while (i < p.Length)
        {
            char c = p[i];
            switch (c)
            {
                case '/':
                    sb.Append('/');
                    atSegmentStart = true;
                    i++;
                    continue;

                case '*':
                    bool globstar = i + 1 < p.Length && p[i + 1] == '*' && atSegmentStart &&
                                    (i + 2 == p.Length || p[i + 2] == '/');
                    if (globstar && i + 2 == p.Length)
                    {
                        sb.Append(@"(?:(?!\.)[^/]+(?:/(?!\.)[^/]+)*)?");
                        i += 2;
                    }
                    else if (globstar)
                    {
                        sb.Append(@"(?:(?!\.)[^/]+/)*");
                        i += 3;
                        continue;
                    }
                    else
                    {
                        if (atSegmentStart)
                        {
                            sb.Append(NoDot);
                        }

                        sb.Append("[^/]*");
                        while (i < p.Length && p[i] == '*')
                        {
                            i++;
                        }
                    }

                    break;

                case '?':
                    if (atSegmentStart)
                    {
                        sb.Append(NoDot);
                    }

                    sb.Append("[^/]");
                    i++;
                    break;

                case '[':
                    int close = i + 2 <= p.Length ? p.IndexOf(']', i + 2) : -1;
                    if (close < 0)
                    {
                        sb.Append(@"\[");
                        i++;
                        break;
                    }

                    string body = p.Substring(i + 1, close - i - 1);
                    bool negate = body[0] == '!' || body[0] == '^';
                    if (negate)
                    {
                        body = body.Substring(1);
                    }

                    if (atSegmentStart)
                    {
                        sb.Append(NoDot);
                    }

                    sb.Append('[').Append(negate ? "^/" : string.Empty)
                      .Append(body.Replace(@"\", @"\\").Replace("]", @"\]").Replace("[", @"\["))
                      .Append(']');
                    i = close + 1;
                    break;

                case '{':
                    int end = FindBraceEnd(p, i);
                    if (end < 0)
                    {
                        sb.Append(@"\{");
                        i++;
                        break;
                    }

                    sb.Append("(?:");
                    bool first = true;
                    foreach (string option in SplitOptions(p.Substring(i + 1, end - i - 1)))
                    {
                        if (!first)
                        {
                            sb.Append('|');
                        }

                        first = false;
                        Append(sb, option, atSegmentStart);
                    }

                    sb.Append(')');
                    i = end + 1;
                    break;

                default:
                    sb.Append(Regex.Escape(c.ToString()));
                    i++;
                    break;
            }

            atSegmentStart = false;
        }
    }

    private static int FindBraceEnd(string p, int open)
    {
        int depth = 0;
        for (int i = open; i < p.Length; i++)
        {
            if (p[i] == '{')
            {
                depth++;
            }
            else if (p[i] == '}' && --depth == 0)
            {
                return i;
            }
        }

        return -1;
    }

    private static IEnumerable<string> SplitOptions(string body)
    {
        int depth = 0, start = 0;
        for (int i = 0; i < body.Length; i++)
        {
            if (body[i] == '{')
            {
                depth++;
            }
            else if (body[i] == '}')
            {
                depth--;
            }
            else if (body[i] == ',' && depth == 0)
            {
                yield return body.Substring(start, i - start);
                start = i + 1;
            }
        }

        yield return body.Substring(start);
    }
}

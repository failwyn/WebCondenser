using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace WebCondenser.Internal;

internal struct TextEdit
{
    public int Start;
    public int Length;
    public string NewText;
}

// Re-points relative url() references at the bundle's folder.
internal static class CssUrlRewriter
{
    // url("..."), url('...') or an unquoted url(...) with backslash escapes.
    private static readonly Regex Url = new Regex(
        @"url\(\s*(?:""((?:[^""\\]|\\.)*)""|'((?:[^'\\]|\\.)*)'|((?:[^)\\\s""']|\\.)*))\s*\)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline);

    public static List<TextEdit> GetEdits(string css, string cssDirectory, string outputDirectory)
    {
        var edits = new List<TextEdit>();
        if (string.Equals(
                Path.GetFullPath(cssDirectory).TrimEnd('\\', '/'),
                Path.GetFullPath(outputDirectory).TrimEnd('\\', '/'),
                PathUtil.PathComparison))
        {
            return edits;
        }

        foreach (Match match in Url.Matches(css))
        {
            char quote = match.Groups[1].Success ? '"' : match.Groups[2].Success ? '\'' : '\0';
            string raw = match.Groups[1].Success ? match.Groups[1].Value
                : match.Groups[2].Success ? match.Groups[2].Value
                : match.Groups[3].Value;
            string url = Unescape(raw).Trim();

            string? rewritten = Rewrite(url, cssDirectory, outputDirectory);
            if (rewritten == null || rewritten == url)
            {
                continue;
            }

            edits.Add(new TextEdit
            {
                Start = match.Index,
                Length = match.Length,
                NewText = "url(" + Format(rewritten, quote) + ")",
            });
        }

        return edits;
    }

    public static string Apply(string text, List<TextEdit> edits)
    {
        if (edits.Count == 0)
        {
            return text;
        }

        var sb = new StringBuilder(text.Length + 64);
        int position = 0;
        foreach (TextEdit edit in edits)
        {
            sb.Append(text, position, edit.Start - position).Append(edit.NewText);
            position = edit.Start + edit.Length;
        }

        return sb.Append(text, position, text.Length - position).ToString();
    }

    private static string? Rewrite(string url, string cssDirectory, string outputDirectory)
    {
        // Leave absolute, root-relative, scheme, data and fragment-only references alone.
        if (url.Length == 0 || url[0] == '/' || url[0] == '#' || url.IndexOf(':') >= 0 || url.IndexOf('<') >= 0)
        {
            return null;
        }

        int suffixStart = url.IndexOfAny(new[] { '?', '#' });
        string path = suffixStart < 0 ? url : url.Substring(0, suffixStart);
        string suffix = suffixStart < 0 ? string.Empty : url.Substring(suffixStart);
        if (path.Length == 0)
        {
            return null;
        }

        try
        {
            string absolute = Path.GetFullPath(Path.Combine(cssDirectory, path));
            string? relative = PathUtil.GetRelativePath(outputDirectory, absolute);
            return relative == null ? null : relative + suffix;
        }
        catch (ArgumentException)
        {
            return null;
        }
        catch (NotSupportedException)
        {
            return null;
        }
        catch (PathTooLongException)
        {
            return null;
        }
    }

    private static string Unescape(string value)
    {
        if (value.IndexOf('\\') < 0)
        {
            return value;
        }

        var sb = new StringBuilder(value.Length);
        for (int i = 0; i < value.Length; i++)
        {
            if (value[i] == '\\' && i + 1 < value.Length)
            {
                i++;
            }

            sb.Append(value[i]);
        }

        return sb.ToString();
    }

    private static string Format(string url, char quote)
    {
        if (quote != '\0')
        {
            return quote + url.Replace("\\", "\\\\").Replace(quote.ToString(), "\\" + quote) + quote;
        }

        var sb = new StringBuilder(url.Length + 4);
        foreach (char c in url)
        {
            if (c == ' ' || c == '\t' || c == '(' || c == ')' || c == '"' || c == '\'' || c == '\\')
            {
                sb.Append('\\');
            }

            sb.Append(c);
        }

        return sb.ToString();
    }
}

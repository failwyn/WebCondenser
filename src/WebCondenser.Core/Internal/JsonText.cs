using System;
using System.Linq;

namespace WebCondenser.Internal;

// Helpers for editing JSON as text, keeping comments and layout.
internal static class JsonText
{
    private const char ByteOrderMark = (char)0xFEFF;

    // The line ending the text uses.
    public static string NewlineOf(string text) => text.IndexOf("\r\n", StringComparison.Ordinal) >= 0 ? "\r\n" : "\n";

    // Index of the first character at or after 'index' that is not whitespace or part of a comment.
    public static int SkipTrivia(string text, int index)
    {
        while (index < text.Length)
        {
            char c = text[index];
            if (char.IsWhiteSpace(c) || c == ByteOrderMark)
            {
                index++;
            }
            else if (c == '/' && index + 1 < text.Length && text[index + 1] == '/')
            {
                int end = text.IndexOf('\n', index);
                index = end < 0 ? text.Length : end + 1;
            }
            else if (c == '/' && index + 1 < text.Length && text[index + 1] == '*')
            {
                int end = text.IndexOf("*/", index + 2, StringComparison.Ordinal);
                index = end < 0 ? text.Length : end + 2;
            }
            else
            {
                break;
            }
        }

        return index;
    }

    // Index of the bracket closing text[open], or -1. lastSignificant is the last non-trivia character before it.
    public static int FindClose(string text, int open, out int lastSignificant)
    {
        lastSignificant = open;
        int depth = 0;
        int i = open;
        while (i < text.Length)
        {
            i = SkipTrivia(text, i);
            if (i >= text.Length)
            {
                break;
            }

            char c = text[i];
            if (c == '"' || c == '\'')
            {
                int end = SkipString(text, i);
                if (end < 0)
                {
                    return -1;
                }

                lastSignificant = end - 1;
                i = end;
                continue;
            }

            if (c == '[' || c == '{')
            {
                depth++;
            }
            else if ((c == ']' || c == '}') && --depth == 0)
            {
                return i;
            }

            lastSignificant = i;
            i++;
        }

        return -1;
    }

    // Finds a member of the object opening at text[open]: where its name starts and its value's first and last character.
    public static bool FindMember(string text, int open, string name, out int nameStart, out int valueStart, out int valueEnd)
    {
        nameStart = valueStart = valueEnd = -1;
        bool found = false;
        int i = open + 1;
        while (true)
        {
            i = SkipTrivia(text, i);
            if (i >= text.Length || (text[i] != '"' && text[i] != '\''))
            {
                return found;
            }

            int nameEnd = SkipString(text, i);
            int colon = nameEnd < 0 ? text.Length : SkipTrivia(text, nameEnd);
            if (colon >= text.Length || text[colon] != ':')
            {
                return found;
            }

            int start = SkipTrivia(text, colon + 1);
            int end = FindValueEnd(text, start);
            if (end < 0)
            {
                return found;
            }

            // The last of several members with one name wins, as it does for the reader.
            if (string.Equals(Json.Parse(text.Substring(i, nameEnd - i)) as string, name, StringComparison.OrdinalIgnoreCase))
            {
                nameStart = i;
                valueStart = start;
                valueEnd = end;
                found = true;
            }

            i = SkipTrivia(text, end + 1);
            if (i < text.Length && text[i] == ',')
            {
                i++;
            }
        }
    }

    // Gives a member of the object opening at text[open] a new value, adds it, or takes it out when value is null.
    public static string SetMember(string text, int open, string name, string? value, string newline, bool addFirst = false)
    {
        if (!FindMember(text, open, name, out int nameStart, out int valueStart, out int valueEnd))
        {
            return value == null ? text : AddItem(text, open, Json.Quote(name) + ": " + value, newline, addFirst);
        }

        return value == null
            ? RemoveMember(text, open, nameStart, valueEnd)
            : text.Substring(0, valueStart) + value + text.Substring(valueEnd + 1);
    }

    // True when the object opening at text[open] has no members.
    public static bool IsEmptyObject(string text, int open)
    {
        int close = FindClose(text, open, out int last);
        return close >= 0 && last == open;
    }

    // Adds a member or element to the object or array opening at text[open]; an item of several '\n' lines is indented to fit.
    public static string AddItem(string text, int open, string member, string newline, bool first = false)
    {
        int close = FindClose(text, open, out int last);
        bool empty = last == open;
        bool comma = !empty && text[last] != ',';
        if (text.IndexOf('\n', open, close - open) < 0)
        {
            member = string.Join(" ", member.Split('\n').Select(line => line.Trim()));
            return first
                ? text.Substring(0, open + 1) + " " + member + (empty ? " " : ",") + text.Substring(empty ? close : open + 1)
                : text.Substring(0, last + 1) + (comma ? "," : string.Empty) + text.Substring(last + 1, close - last - 1).TrimEnd() + " " + member + " " + text.Substring(close);
        }

        string closeIndent = LineIndent(text, close) ?? string.Empty;
        string indent = (empty ? null : LineIndent(text, SkipTrivia(text, open + 1))) ?? closeIndent + "  ";
        string between = text.Substring(last + 1, close - last - 1).TrimEnd();
        member = Indent(member, indent, newline);
        if (first)
        {
            string after = empty ? between + newline + closeIndent + text.Substring(close) : "," + text.Substring(open + 1);
            return text.Substring(0, open + 1) + newline + indent + member + after;
        }

        return text.Substring(0, last + 1) + (comma ? "," : string.Empty) + between + newline + indent + member + newline + closeIndent + text.Substring(close);
    }

    // Puts the indentation before every line of the item but the first.
    public static string Indent(string item, string indent, string newline) =>
        string.Join(newline + indent, item.Replace("\r", string.Empty).Split('\n'));

    // Finds the element at a position of the array opening at text[open]: its first and last character.
    public static bool FindElement(string text, int open, int index, out int start, out int end)
    {
        start = end = -1;
        int i = open + 1;
        for (int at = 0; ; at++)
        {
            i = SkipTrivia(text, i);
            if (i >= text.Length || text[i] == ']')
            {
                return false;
            }

            int last = FindValueEnd(text, i);
            if (last < 0)
            {
                return false;
            }

            if (at == index)
            {
                start = i;
                end = last;
                return true;
            }

            i = SkipTrivia(text, last + 1);
            if (i < text.Length && text[i] == ',')
            {
                i++;
            }
        }
    }

    private static string RemoveMember(string text, int open, int start, int valueEnd)
    {
        int end = SkipBlanks(text, valueEnd + 1);
        bool followed = end < text.Length && text[end] == ',';
        if (followed)
        {
            end++;
        }
        else
        {
            // The last member takes the comma before it along.
            end = valueEnd + 1;
            int before = start - 1;
            while (before > open && char.IsWhiteSpace(text[before]))
            {
                before--;
            }

            if (text[before] == ',')
            {
                start = before;
            }
        }

        string? indent = LineIndent(text, start);
        int rest = SkipBlanks(text, end);
        bool endsLine = rest >= text.Length || text[rest] == '\r' || text[rest] == '\n';
        if (indent != null && endsLine)
        {
            // The member had the line to itself.
            start -= indent.Length;
            end = rest < text.Length && text[rest] == '\r' ? rest + 1 : rest;
            end = end < text.Length && text[end] == '\n' ? end + 1 : end;
        }
        else if (followed && !endsLine)
        {
            end = rest;
        }

        return text.Remove(start, end - start);
    }

    private static int SkipBlanks(string text, int index)
    {
        while (index < text.Length && (text[index] == ' ' || text[index] == '\t'))
        {
            index++;
        }

        return index;
    }

    // The whitespace before text[index] when nothing else precedes it on its line, otherwise null.
    public static string? LineIndent(string text, int index)
    {
        int start = index;
        while (start > 0 && (text[start - 1] == ' ' || text[start - 1] == '\t'))
        {
            start--;
        }

        return start == 0 || text[start - 1] == '\n' || text[start - 1] == ByteOrderMark ? text.Substring(start, index - start) : null;
    }

    // Index of the last character of the value starting at text[start], or -1.
    private static int FindValueEnd(string text, int start)
    {
        if (start >= text.Length)
        {
            return -1;
        }

        char c = text[start];
        if (c == '{' || c == '[')
        {
            return FindClose(text, start, out _);
        }

        if (c == '"' || c == '\'')
        {
            return SkipString(text, start) - 1;
        }

        int i = start;
        while (i < text.Length && !char.IsWhiteSpace(text[i]) && text[i] != ',' && text[i] != '}' && text[i] != ']' && text[i] != '/')
        {
            i++;
        }

        return i > start ? i - 1 : -1;
    }

    // Returns the index just past the closing quote, or -1 when the string never ends.
    private static int SkipString(string text, int start)
    {
        char quote = text[start];
        for (int i = start + 1; i < text.Length; i++)
        {
            if (text[i] == '\\')
            {
                i++;
            }
            else if (text[i] == quote)
            {
                return i + 1;
            }
        }

        return -1;
    }
}

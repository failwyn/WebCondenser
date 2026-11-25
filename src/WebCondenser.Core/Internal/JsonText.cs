using System;

namespace WebCondenser.Internal;

// Helpers for editing JSON as text, keeping comments and layout.
internal static class JsonText
{
    private const char ByteOrderMark = (char)0xFEFF;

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

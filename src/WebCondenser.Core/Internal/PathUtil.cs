using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace WebCondenser.Internal;

internal static class PathUtil
{
    public static readonly bool IsWindows = Path.DirectorySeparatorChar == '\\';

    public static readonly StringComparison PathComparison =
        IsWindows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    public static readonly StringComparer PathComparer =
        IsWindows ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private static readonly char[] Separators = { '/', '\\' };

    // False for a name no file can have on any system this runs on, pattern characters aside.
    public static bool IsUsableName(string name)
    {
        foreach (char c in name)
        {
            if (c < ' ' || c == '"' || c == '<' || c == '>' || c == '|')
            {
                return false;
            }
        }

        return name.Trim().Length > 0;
    }

    // The name with anything that would garble a message taken out.
    public static string Printable(string name)
    {
        var sb = new StringBuilder(name.Length);
        foreach (char c in name)
        {
            sb.Append(c < ' ' ? '?' : c);
        }

        return sb.ToString();
    }

    // Config files use either slash; resolve against the config's folder.
    public static string Resolve(string baseDirectory, string relativePath)
    {
        string normalized = IsWindows ? relativePath : relativePath.Replace('\\', '/');
        try
        {
            return Path.GetFullPath(Path.Combine(baseDirectory, normalized));
        }
        catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException)
        {
            // A name from a config file that no path can have is a problem with that file, not with the program.
            throw new IOException($"'{relativePath}' cannot be used as a path.", ex);
        }
    }

    // Relative path with forward slashes, or null when the two paths share no root.
    public static string? GetRelativePath(string fromDirectory, string toPath)
    {
        string[] from = Split(fromDirectory);
        string[] to = Split(toPath);
        if (!string.Equals(from[0], to[0], PathComparison))
        {
            return null;
        }

        int common = 1;
        while (common < from.Length && common < to.Length && string.Equals(from[common], to[common], PathComparison))
        {
            common++;
        }

        var sb = new StringBuilder();
        for (int i = common; i < from.Length; i++)
        {
            sb.Append("../");
        }

        for (int i = common; i < to.Length; i++)
        {
            sb.Append(to[i]);
            if (i < to.Length - 1)
            {
                sb.Append('/');
            }
        }

        if (sb.Length == 0)
        {
            return ".";
        }

        if (sb[sb.Length - 1] == '/')
        {
            sb.Length--;
        }

        return sb.ToString();
    }

    private static string[] Split(string path)
    {
        string full = Path.GetFullPath(path);
        string root = Path.GetPathRoot(full) ?? string.Empty;
        string[] rest = full.Substring(root.Length).Split(Separators, StringSplitOptions.RemoveEmptyEntries);
        var parts = new string[rest.Length + 1];
        parts[0] = root.TrimEnd(Separators);
        Array.Copy(rest, 0, parts, 1, rest.Length);
        return parts;
    }

    // Returns the path as it is spelled on disk.
    public static string GetExactCase(string fullPath, Dictionary<string, string>? cache = null)
    {
        if (!IsWindows)
        {
            return fullPath;
        }

        string root = Path.GetPathRoot(fullPath) ?? string.Empty;
        string[] segments = fullPath.Substring(root.Length).Split(Separators, StringSplitOptions.RemoveEmptyEntries);
        string current = root;
        for (int i = 0; i < segments.Length; i++)
        {
            string candidate = Path.Combine(current, segments[i]);
            if (cache != null && cache.TryGetValue(candidate, out string? known))
            {
                current = known;
                continue;
            }

            string actual = candidate;
            try
            {
                string[] found = Directory.GetFileSystemEntries(current, segments[i]);
                if (found.Length == 1)
                {
                    actual = found[0];
                }
                else if (found.Length == 0)
                {
                    // Missing on disk: keep the rest as written.
                    for (int k = i; k < segments.Length; k++)
                    {
                        current = Path.Combine(current, segments[k]);
                    }

                    return current;
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
            catch (ArgumentException)
            {
            }

            if (cache != null)
            {
                cache[candidate] = actual;
            }

            current = actual;
        }

        return current;
    }

    // Percent-encodes a slash-separated relative path for use as a URL.
    public static string EscapeUrlPath(string path)
    {
        StringBuilder? sb = null;
        for (int i = 0; i < path.Length; i++)
        {
            char c = path[i];
            bool safe = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') ||
                        "-._~/!$&'()*+,;=:@".IndexOf(c) >= 0;
            if (safe)
            {
                sb?.Append(c);
                continue;
            }

            sb ??= new StringBuilder(path, 0, i, path.Length + 16);
            string unit = char.IsHighSurrogate(c) && i + 1 < path.Length ? path.Substring(i++, 2) : c.ToString();
            foreach (byte b in Encoding.UTF8.GetBytes(unit))
            {
                sb.Append('%').Append(b.ToString("X2"));
            }
        }

        return sb == null ? path : sb.ToString();
    }

    public static bool HasUrlScheme(string value)
    {
        // A single letter before the colon is a Windows drive, not a scheme.
        int colon = value.IndexOf(':');
        if (colon < 2)
        {
            return false;
        }

        for (int i = 0; i < colon; i++)
        {
            char c = value[i];
            bool ok = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (i > 0 && ((c >= '0' && c <= '9') || c == '+' || c == '-' || c == '.'));
            if (!ok)
            {
                return false;
            }
        }

        return true;
    }
}

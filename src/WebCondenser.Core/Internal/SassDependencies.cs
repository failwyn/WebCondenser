using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace WebCondenser.Internal;

// Finds the files a stylesheet loads through @use, @forward and @import.
internal static class SassDependencies
{
    private static readonly Regex Statement = new Regex(@"@(use|forward|import)\s+([^;{}]+)|load-css\(\s*([^)]+)\)", RegexOptions.CultureInvariant);
    private static readonly Regex Quoted = new Regex(@"""([^""]*)""|'([^']*)'", RegexOptions.CultureInvariant);
    private static readonly string[] Extensions = { ".scss", ".sass", ".css" };

    // The stylesheet and everything it loads. complete is false when a reference could not be followed.
    public static HashSet<string> Resolve(string rootFile, IEnumerable<string> loadPaths, out bool complete)
    {
        var files = new HashSet<string>(PathUtil.PathComparer);
        var pending = new Stack<string>();
        var paths = new List<string>(loadPaths);
        complete = true;

        pending.Push(Path.GetFullPath(rootFile));
        while (pending.Count > 0)
        {
            string file = pending.Pop();
            if (!files.Add(file))
            {
                continue;
            }

            string text;
            try
            {
                text = StripComments(File.ReadAllText(file));
            }
            catch (Exception ex) when (FileProblem.Is(ex))
            {
                complete = false;
                continue;
            }

            foreach (Match statement in Statement.Matches(text))
            {
                bool import = statement.Groups[1].Value == "import";
                string body = statement.Groups[2].Success ? statement.Groups[2].Value : statement.Groups[3].Value;
                MatchCollection names = Quoted.Matches(body);
                if (names.Count == 0)
                {
                    // An unquoted or computed reference.
                    complete &= body.TrimStart().StartsWith("url(", StringComparison.OrdinalIgnoreCase);
                    continue;
                }

                // @use and @forward name one file; what follows is configuration.
                int count = import ? names.Count : 1;
                for (int i = 0; i < count; i++)
                {
                    string name = names[i].Groups[1].Success ? names[i].Groups[1].Value : names[i].Groups[2].Value;
                    if (IsExternal(name, import))
                    {
                        continue;
                    }

                    List<string> found = Find(name, Path.GetDirectoryName(file)!, paths);
                    if (found.Count == 0)
                    {
                        complete = false;
                    }

                    foreach (string dependency in found)
                    {
                        pending.Push(dependency);
                    }
                }
            }
        }

        return files;
    }

    private static bool IsExternal(string name, bool import)
    {
        if (name.StartsWith("sass:", StringComparison.Ordinal) || name.StartsWith("//", StringComparison.Ordinal) || PathUtil.HasUrlScheme(name))
        {
            return !name.StartsWith("pkg:", StringComparison.Ordinal);
        }

        // "@import 'x.css'" stays a plain CSS import.
        return import && name.EndsWith(".css", StringComparison.OrdinalIgnoreCase);
    }

    private static List<string> Find(string name, string fromDirectory, List<string> loadPaths)
    {
        var found = new List<string>();
        if (name.IndexOf("#{", StringComparison.Ordinal) >= 0 || name.StartsWith("pkg:", StringComparison.Ordinal))
        {
            return found;
        }

        var roots = new List<string> { fromDirectory };
        roots.AddRange(loadPaths);
        foreach (string root in roots)
        {
            string path;
            try
            {
                path = Path.GetFullPath(Path.Combine(root, name.Replace('/', Path.DirectorySeparatorChar)));
            }
            catch (Exception ex) when (FileProblem.IsBadPath(ex))
            {
                continue;
            }

            string directory = Path.GetDirectoryName(path) ?? root;
            string file = Path.GetFileName(path);
            bool hasExtension = Array.Exists(Extensions, e => file.EndsWith(e, StringComparison.OrdinalIgnoreCase));

            foreach (string extension in hasExtension ? new[] { string.Empty } : Extensions)
            {
                AddIfExists(found, Path.Combine(directory, file + extension));
                AddIfExists(found, Path.Combine(directory, "_" + file + extension));
                if (!hasExtension)
                {
                    AddIfExists(found, Path.Combine(directory, file + ".import" + extension));
                    AddIfExists(found, Path.Combine(directory, "_" + file + ".import" + extension));
                    AddIfExists(found, Path.Combine(path, "index" + extension));
                    AddIfExists(found, Path.Combine(path, "_index" + extension));
                }
            }

            if (found.Count > 0)
            {
                break;
            }
        }

        return found;
    }

    private static void AddIfExists(List<string> found, string file)
    {
        if (File.Exists(file))
        {
            found.Add(file);
        }
    }

    // Removes /* */ and // comments, leaving string contents alone.
    private static string StripComments(string text)
    {
        var sb = new StringBuilder(text.Length);
        char quote = '\0';
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (quote != '\0')
            {
                sb.Append(c);
                if (c == '\\' && i + 1 < text.Length)
                {
                    sb.Append(text[++i]);
                }
                else if (c == quote)
                {
                    quote = '\0';
                }
            }
            else if (c == '"' || c == '\'')
            {
                quote = c;
                sb.Append(c);
            }
            else if (c == '/' && i + 1 < text.Length && text[i + 1] == '*')
            {
                int end = text.IndexOf("*/", i + 2, StringComparison.Ordinal);
                i = end < 0 ? text.Length : end + 1;
            }
            else if (c == '/' && i + 1 < text.Length && text[i + 1] == '/')
            {
                int end = text.IndexOf('\n', i);
                i = end < 0 ? text.Length : end - 1;
            }
            else
            {
                sb.Append(c);
            }
        }

        return sb.ToString();
    }
}

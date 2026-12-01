using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using WebCondenser.Internal;

namespace WebCondenser;

public sealed class ResolvedInputs
{
    internal ResolvedInputs(IReadOnlyList<string> files, IReadOnlyList<string> missing)
    {
        Files = files;
        Missing = missing;
    }

    // Existing files in bundle order, spelled as they are on disk.
    public IReadOnlyList<string> Files { get; }

    // Entries listed in the config that do not exist.
    public IReadOnlyList<string> Missing { get; }
}

// Expands a bundle's inputFiles (files, folders, globs and "!" exclusions) to absolute paths.
public static class InputResolver
{
    private static readonly char[] PatternCharacters = { '*', '?', '[', '{' };
    private static readonly char[] Wildcards = { '*', '?' };

    public static ResolvedInputs Resolve(Bundle bundle, ICollection<Diagnostic>? diagnostics = null)
    {
        var files = new List<string>();
        if (bundle.InputFiles.Count == 0)
        {
            return new ResolvedInputs(files, files);
        }

        string folder = bundle.BaseDirectory;
        string firstExtension = Path.GetExtension(bundle.InputFiles[0]);
        string outputFile = bundle.OutputFile;
        string minFile = bundle.MinFile;

        foreach (string input in bundle.InputFiles.Where(f => !f.StartsWith("!", StringComparison.Ordinal)))
        {
            string pattern = input.Replace('\\', '/');
            int first = pattern.IndexOfAny(PatternCharacters);
            if (first >= 0 && !IsOnDisk(folder, pattern))
            {
                Glob? glob = Glob.TryCreate(pattern);
                if (glob == null)
                {
                    diagnostics?.Add(NotAPattern(bundle, input));
                    continue;
                }

                int lastSlash = pattern.LastIndexOf('/', first);
                string searchDirectory = PathUtil.Resolve(folder, lastSlash < 0 ? string.Empty : pattern.Substring(0, lastSlash + 1));
                var matches = new List<string>();
                if (Directory.Exists(searchDirectory))
                {
                    foreach (string file in Directory.EnumerateFiles(searchDirectory, "*", SearchOption.AllDirectories))
                    {
                        if (firstExtension.Length > 0 &&
                            !string.Equals(Path.GetExtension(file), firstExtension, StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }

                        string? relative = PathUtil.GetRelativePath(folder, file);
                        if (relative != null && glob.IsMatch(relative) && !Same(file, outputFile) && !Same(file, minFile))
                        {
                            matches.Add(file);
                        }
                    }
                }

                if (matches.Count == 0)
                {
                    diagnostics?.Add(new Diagnostic(
                        DiagnosticSeverity.Warning,
                        DiagnosticCodes.PatternMatchedNothing,
                        $"No files matched the pattern '{input}'.",
                        bundle.ConfigFile));
                }

                // Ordinal, so the order is the same everywhere.
                matches.Sort(StringComparer.OrdinalIgnoreCase);
                files.AddRange(matches.Where(m => !Contains(files, m)));
                continue;
            }

            string fullPath = PathUtil.Resolve(folder, pattern);
            if (Directory.Exists(fullPath))
            {
                string outputExtension = Path.GetExtension(bundle.OutputFileName);
                List<string> found = Directory.EnumerateFiles(fullPath, "*", SearchOption.TopDirectoryOnly)
                    .Where(f => string.Equals(Path.GetExtension(f), outputExtension, StringComparison.OrdinalIgnoreCase))
                    .Where(f => !Contains(files, f) && !Same(f, outputFile) && !Same(f, minFile))
                    .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                    .ToList();
                if (found.Count == 0)
                {
                    diagnostics?.Add(new Diagnostic(
                        DiagnosticSeverity.Warning,
                        DiagnosticCodes.PatternMatchedNothing,
                        $"No files were found in '{input}'.",
                        bundle.ConfigFile));
                }

                files.AddRange(found);
            }
            else
            {
                files.Add(fullPath);
            }
        }

        foreach (string input in bundle.InputFiles.Where(f => f.StartsWith("!", StringComparison.Ordinal)))
        {
            Glob? glob = Glob.TryCreate(input.Substring(1));
            if (glob == null)
            {
                diagnostics?.Add(NotAPattern(bundle, input));
                continue;
            }

            files = files.Where(f =>
            {
                string? relative = PathUtil.GetRelativePath(folder, f);
                return relative == null || !glob.IsMatch(relative);
            }).ToList();
        }

        var existing = new List<string>();
        var missing = new List<string>();
        var caseCache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string file in files)
        {
            if (File.Exists(file))
            {
                existing.Add(PathUtil.GetExactCase(file, caseCache));
                continue;
            }

            missing.Add(file);
            diagnostics?.Add(new Diagnostic(
                DiagnosticSeverity.Warning,
                DiagnosticCodes.InputNotFound,
                $"Input file '{PathUtil.GetRelativePath(folder, file) ?? file}' was not found and was skipped.",
                bundle.ConfigFile));
        }

        return new ResolvedInputs(existing, missing);
    }

    // A name with brackets or braces that is there as written is that file or folder. No file name has * or ? in it.
    private static bool IsOnDisk(string folder, string pattern)
    {
        if (pattern.IndexOfAny(Wildcards) >= 0)
        {
            return false;
        }

        string path = PathUtil.Resolve(folder, pattern);
        return File.Exists(path) || Directory.Exists(path);
    }

    private static Diagnostic NotAPattern(Bundle bundle, string input) =>
        new Diagnostic(
            DiagnosticSeverity.Error,
            DiagnosticCodes.PatternInvalid,
            $"{bundle.OutputFileName}: '{input}' is not a pattern that can be read. Check its brackets and ranges.",
            bundle.ConfigFile);

    private static bool Same(string a, string b) => string.Equals(a, b, PathUtil.PathComparison);

    private static bool Contains(List<string> files, string file) => files.Any(f => Same(f, file));
}

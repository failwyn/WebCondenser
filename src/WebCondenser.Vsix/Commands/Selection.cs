using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.Extensibility;

namespace WebCondenser.Vsix.Commands;

// Turns what is selected in Solution Explorer into something to build.
internal static class Selection
{
    private static readonly string[] ConfigFiles = { BundleConfig.DefaultFileName, CompileConfig.DefaultFileName, CompileConfig.DefaultsFileName, ProjectSettings.FileName };

    // A config file when one is selected; otherwise the nearest folder above the selection that has one. Null when there is none.
    public static async Task<string?> GetTargetAsync(IClientContext context, CancellationToken cancellationToken)
    {
        string? path = await GetPathAsync(context, cancellationToken).ConfigureAwait(false);
        if (path == null)
        {
            return null;
        }

        if (File.Exists(path) && ConfigFiles.Contains(Path.GetFileName(path), StringComparer.OrdinalIgnoreCase))
        {
            return path;
        }

        string? directory = Directory.Exists(path) ? path : Path.GetDirectoryName(path);
        while (!string.IsNullOrEmpty(directory))
        {
            if (ProjectWatcher.HasConfig(directory))
            {
                return directory;
            }

            directory = Path.GetDirectoryName(directory);
        }

        return null;
    }

    // The file or folder selected in Solution Explorer; null when there is none.
    public static async Task<string?> GetPathAsync(IClientContext context, CancellationToken cancellationToken)
    {
        Uri? selected;
        try
        {
            selected = await context.GetSelectedPathAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (InvalidOperationException)
        {
            return null;
        }

        return selected == null || !selected.IsFile ? null : OnDisk(selected.LocalPath);
    }

    // The project folder that holds the path, the deepest one when several do; null when none does.
    public static string? ProjectOf(string path, IReadOnlyList<string> projectDirectories)
    {
        string? best = null;
        foreach (string candidate in projectDirectories)
        {
            string directory = candidate.TrimEnd(Path.DirectorySeparatorChar);
            bool holds = path.Equals(directory, StringComparison.OrdinalIgnoreCase)
                || path.StartsWith(directory + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
            if (holds && (best == null || directory.Length > best.TrimEnd(Path.DirectorySeparatorChar).Length))
            {
                best = candidate;
            }
        }

        return best;
    }

    // The path as it is spelled on disk; the selection arrives in lower case.
    private static string OnDisk(string path)
    {
        path = Path.TrimEndingDirectorySeparator(path);
        string? parent = Path.GetDirectoryName(path);
        if (string.IsNullOrEmpty(parent))
        {
            return path.Length > 1 && path[1] == ':' ? char.ToUpperInvariant(path[0]) + path.Substring(1) : path;
        }

        parent = OnDisk(parent);
        string name = Path.GetFileName(path);
        try
        {
            return Directory.EnumerateFileSystemEntries(parent, name).FirstOrDefault() ?? Path.Combine(parent, name);
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
        {
            return Path.Combine(parent, name);
        }
    }
}
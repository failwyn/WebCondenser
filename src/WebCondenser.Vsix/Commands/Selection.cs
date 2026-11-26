using System;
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
        Uri? selected;
        try
        {
            selected = await context.GetSelectedPathAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (InvalidOperationException)
        {
            return null;
        }

        if (selected == null || !selected.IsFile)
        {
            return null;
        }

        string path = selected.LocalPath;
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
}
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.Extensibility;
using Microsoft.VisualStudio.Extensibility.Shell;
using Microsoft.VisualStudio.ProjectSystem.Query;

namespace WebCondenser.Vsix;

// Keeps a project's outputs inside its own folder, its solution's, and the folders the user has approved.
internal sealed class OutputGuard
{
    private readonly VisualStudioExtensibility _extensibility;
    private readonly OutputLog _log;
    private readonly HashSet<string> _approved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _declined = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    public OutputGuard(VisualStudioExtensibility extensibility, OutputLog log)
    {
        _extensibility = extensibility;
        _log = log;
    }

    // The check for one build or clean of a path. With ask, each folder outside the allowed ones is put to the user first.
    public async Task<Func<string, bool>> ForAsync(string path, string directory, bool ask, CancellationToken cancellationToken)
    {
        var folders = new List<string> { directory };
        string? solution = await SolutionDirectoryAsync(cancellationToken).ConfigureAwait(false);
        if (solution != null)
        {
            folders.Add(solution);
        }

        folders.AddRange(UserSettings.Load().OutputFolders.Where(Path.IsPathFullyQualified));
        lock (_approved)
        {
            folders.AddRange(_approved);
        }

        if (ask)
        {
            foreach (string folder in Outside(path, folders))
            {
                if (await ApproveAsync(Path.GetFileName(directory), folder, cancellationToken).ConfigureAwait(false))
                {
                    folders.Add(folder);
                }
            }
        }

        return file => IsInside(file, folders);
    }

    // True when the file is below one of the folders with no link on the way down.
    internal static bool IsInside(string file, IEnumerable<string> folders)
    {
        string full = Path.GetFullPath(file);
        foreach (string folder in folders)
        {
            string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
            string prefix = Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar;
            if (full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && !CrossesLink(root, full))
            {
                return true;
            }
        }

        return false;
    }

    // A link below the root could lead out of it.
    private static bool CrossesLink(string root, string file)
    {
        for (string? current = file; current != null && current.Length > root.Length; current = Path.GetDirectoryName(current))
        {
            try
            {
                FileSystemInfo entry = Directory.Exists(current) ? new DirectoryInfo(current) : new FileInfo(current);
                if (entry.Exists && entry.LinkTarget != null)
                {
                    return true;
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                return true;
            }
        }

        return false;
    }

    // The folders, outside the allowed ones, that a build of the path would write to.
    private static List<string> Outside(string path, List<string> folders)
    {
        try
        {
            return ProjectProcessor.Outputs(path)
                .Where(f => !IsInside(f, folders))
                .Select(f => Path.GetDirectoryName(f)!)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is NotSupportedException)
        {
            return new List<string>();
        }
    }

    private async Task<bool> ApproveAsync(string project, string folder, CancellationToken cancellationToken)
    {
        lock (_declined)
        {
            // Asked once per session; a no is not asked again on every save.
            if (_declined.Contains(folder))
            {
                return false;
            }
        }

        bool approved = await _extensibility.Shell().ShowPromptAsync(
            $"{project} is set up to write files outside its own folder and its solution's, into:\n\n{folder}\n\n" +
            "A project could use this to put files anywhere on this computer. Let WebCondenser write to this folder?",
            PromptOptions.OKCancel,
            cancellationToken).ConfigureAwait(false);

        if (!approved)
        {
            lock (_declined)
            {
                _declined.Add(folder);
            }

            _log.Write($"[{project}] not allowed to write to {folder}");
            return false;
        }

        bool kept = Remember(folder);
        _log.Write($"[{project}] allowed to write to {folder}" + (kept ? $"; kept in {UserSettings.DefaultFile}" : " until Visual Studio closes"));
        return true;
    }

    // Adds the folder to the user's settings file; false when that file could not be changed.
    private bool Remember(string folder)
    {
        lock (_approved)
        {
            _approved.Add(folder);
        }

        try
        {
            UserSettings user = UserSettings.Load();
            if (user.HasErrors)
            {
                return false;
            }

            if (!user.OutputFolders.Contains(folder, StringComparer.OrdinalIgnoreCase))
            {
                user.OutputFolders.Add(folder);
                user.Save();
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
        {
            return false;
        }
    }

    private async Task<string?> SolutionDirectoryAsync(CancellationToken cancellationToken)
    {
        try
        {
            IQueryResults<ISolutionSnapshot> solutions = await _extensibility.Workspaces()
                .QuerySolutionAsync(s => s.With(x => x.Directory), cancellationToken)
                .ConfigureAwait(false);
            string? directory = solutions.Select(s => s.Directory).FirstOrDefault(d => !string.IsNullOrEmpty(d));
            return directory != null && Path.IsPathFullyQualified(directory) ? directory : null;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException && ex is not OperationCanceledException)
        {
            // The project system is not ready or is closing; the project's own folder still applies.
            return null;
        }
    }
}

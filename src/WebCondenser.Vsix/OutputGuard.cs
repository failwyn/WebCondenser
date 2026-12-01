using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace WebCondenser.Vsix;

// Keeps a project's outputs inside its own folder, its solution's, and the folders the user has approved.
internal sealed class OutputGuard
{
    private readonly IUserPrompt _prompt;
    private readonly ISolutionInfo _solution;
    private readonly ILog _log;
    private readonly string _settingsFile;
    private readonly HashSet<string> _approved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _declined = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    public OutputGuard(IUserPrompt prompt, ISolutionInfo solution, ILog log)
        : this(prompt, solution, log, UserSettings.DefaultFile)
    {
    }

    internal OutputGuard(IUserPrompt prompt, ISolutionInfo solution, ILog log, string settingsFile)
    {
        _prompt = prompt;
        _solution = solution;
        _log = log;
        _settingsFile = settingsFile;
    }

    // The check for one build or clean of a path. With ask, each folder outside the allowed ones is put to the user first.
    public async Task<Func<string, bool>> ForAsync(string path, string directory, bool ask, CancellationToken cancellationToken)
    {
        var folders = new List<string> { directory };
        string? solution = await _solution.GetDirectoryAsync(cancellationToken).ConfigureAwait(false);
        if (solution != null && Path.IsPathFullyQualified(solution))
        {
            folders.Add(solution);
        }

        folders.AddRange(UserSettings.Load(_settingsFile).OutputFolders.Where(Path.IsPathFullyQualified));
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
            catch (Exception ex) when (FileProblem.Is(ex))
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
        catch (Exception ex) when (FileProblem.IsOrBadPath(ex))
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

        bool approved = await _prompt.ConfirmAsync(
            $"{project} is set up to write files outside its own folder and its solution's, into:\n\n{folder}\n\n" +
            "A project could use this to put files anywhere on this computer. Let WebCondenser write to this folder?",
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
        _log.Write($"[{project}] allowed to write to {folder}" + (kept ? $"; kept in {_settingsFile}" : " until Visual Studio closes"));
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
            UserSettings user = UserSettings.Load(_settingsFile);
            if (user.HasErrors)
            {
                return false;
            }

            if (!user.OutputFolders.Contains(folder, StringComparer.OrdinalIgnoreCase))
            {
                user.OutputFolders.Add(folder);
                user.Save(_settingsFile);
            }

            return true;
        }
        catch (Exception ex) when (FileProblem.Is(ex))
        {
            return false;
        }
    }
}

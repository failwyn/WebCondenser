using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.Extensibility;
using Microsoft.VisualStudio.ProjectSystem.Query;

namespace WebCondenser.Vsix;

// Keeps a watcher on every project of the solution that has a webcondenser.json.
internal sealed class SolutionWatcher : IDisposable
{
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromSeconds(15);

    private readonly Dictionary<string, ProjectWatcher> _watchers = new Dictionary<string, ProjectWatcher>(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _leftAlone = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    private readonly VisualStudioExtensibility _extensibility;
    private readonly ProjectBuilder _builder;
    private readonly OutputLog _log;
    private Timer? _timer;
    private int _refreshing;

    public SolutionWatcher(VisualStudioExtensibility extensibility, ProjectBuilder builder, OutputLog log)
    {
        _extensibility = extensibility;
        _builder = builder;
        _log = log;
    }

    // Projects come and go with the solution, and a config file can be added later, so the list is checked regularly.
    public void Start() => _timer ??= new Timer(_ => _ = RefreshAsync(CancellationToken.None), null, TimeSpan.Zero, RefreshInterval);

    // True for a project the extension builds by itself. One with only the old tools' files is theirs.
    public static bool IsSetUp(string directory) => File.Exists(Path.Combine(directory, ProjectSettings.FileName));

    // The folders of the solution's projects that have a webcondenser.json.
    public async Task<IReadOnlyList<string>> RefreshAsync(CancellationToken cancellationToken)
    {
        if (Interlocked.Exchange(ref _refreshing, 1) == 1)
        {
            return Watched();
        }

        try
        {
            List<string> directories = await QueryDirectoriesAsync(cancellationToken).ConfigureAwait(false);
            var wanted = new HashSet<string>(directories.Where(IsSetUp), StringComparer.OrdinalIgnoreCase);

            lock (_watchers)
            {
                // Said once for each project that is left to the old tools.
                _leftAlone.RemoveWhere(wanted.Contains);
                foreach (string directory in directories.Where(d => !wanted.Contains(d) && ProjectWatcher.HasConfig(d) && _leftAlone.Add(d)))
                {
                    _log.Write(
                        $"[{Path.GetFileName(directory)}] not watched: it has no {ProjectSettings.FileName}, so its {BundleConfig.DefaultFileName} and {CompileConfig.DefaultFileName} are left to other tools. " +
                        $"\"Import into {ProjectSettings.FileName}\" on either file moves it here.");
                }

                foreach (string gone in _watchers.Keys.Where(d => !wanted.Contains(d)).ToList())
                {
                    _watchers[gone].Dispose();
                    _watchers.Remove(gone);
                }

                foreach (string directory in wanted.Where(d => !_watchers.ContainsKey(d)))
                {
                    var watcher = new ProjectWatcher(
                        directory,
                        (_, token) => _builder.BuildAsync(directory, force: false, quiet: true, token),
                        new ProjectWatcherOptions { Error = ex => _log.Write($"[{Path.GetFileName(directory)}] {ex.Message}") });
                    watcher.Start();
                    _watchers.Add(directory, watcher);
                    _log.Write($"[{Path.GetFileName(directory)}] watching {directory}");
                }
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // The project system is not ready or is closing; the next round tries again.
        }
        finally
        {
            Interlocked.Exchange(ref _refreshing, 0);
        }

        return Watched();
    }

    // The folder of every project in the solution, with or without a config file.
    public async Task<IReadOnlyList<string>> GetProjectDirectoriesAsync(CancellationToken cancellationToken)
    {
        try
        {
            return await QueryDirectoriesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException && ex is not OperationCanceledException)
        {
            return Array.Empty<string>();
        }
    }

    // The project file of every project in the solution.
    public async Task<IReadOnlyList<string>> GetProjectFilesAsync(CancellationToken cancellationToken)
    {
        try
        {
            IQueryResults<IProjectSnapshot> projects = await _extensibility.Workspaces()
                .QueryProjectsAsync(p => p.With(x => x.Path), cancellationToken)
                .ConfigureAwait(false);
            return projects.Select(p => p.Path).Where(p => !string.IsNullOrEmpty(p) && File.Exists(p)).Select(p => p!).ToList();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException && ex is not OperationCanceledException)
        {
            return Array.Empty<string>();
        }
    }

    public void Dispose()
    {
        _timer?.Dispose();
        lock (_watchers)
        {
            foreach (ProjectWatcher watcher in _watchers.Values)
            {
                watcher.Dispose();
            }

            _watchers.Clear();
        }
    }

    private async Task<List<string>> QueryDirectoriesAsync(CancellationToken cancellationToken)
    {
        IQueryResults<IProjectSnapshot> projects = await _extensibility.Workspaces()
            .QueryProjectsAsync(p => p.With(x => x.Path), cancellationToken)
            .ConfigureAwait(false);

        return projects
            .Select(p => string.IsNullOrEmpty(p.Path) ? null : Path.GetDirectoryName(p.Path))
            .Where(d => d != null && Directory.Exists(d))
            .Select(d => d!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(d => Path.GetFileName(d), StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private IReadOnlyList<string> Watched()
    {
        lock (_watchers)
        {
            return _watchers.Keys.ToList();
        }
    }
}
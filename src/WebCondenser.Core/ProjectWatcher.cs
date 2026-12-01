using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WebCondenser.Internal;

namespace WebCondenser;

public sealed class ProjectWatcherOptions
{
    // Quiet time after the last change before a build is asked for.
    public TimeSpan Delay { get; set; } = TimeSpan.FromMilliseconds(300);

    // Told about a failure in the build callback or in the watcher itself.
    public Action<Exception>? Error { get; set; }
}

// Watches a project folder and asks for one build per burst of changes to its sources or config files.
public sealed class ProjectWatcher : IDisposable
{
    private static readonly string[] SourceExtensions = { ".js", ".mjs", ".cjs", ".css", ".scss", ".sass" };
    private static readonly string[] IgnoredFolders = { "node_modules", "bin", "obj", ".git", ".vs" };
    private static readonly string[] ConfigFiles =
    {
        BundleConfig.DefaultFileName, CompileConfig.DefaultFileName, CompileConfig.DefaultsFileName, ProjectSettings.FileName,
    };

    private readonly Func<IReadOnlyCollection<string>, CancellationToken, Task> _build;
    private readonly ProjectWatcherOptions _options;
    private readonly object _gate = new object();
    private readonly HashSet<string> _pending = new HashSet<string>(PathUtil.PathComparer);
    private readonly CancellationTokenSource _stop = new CancellationTokenSource();
    private readonly Timer _timer;
    private FileSystemWatcher? _files;
    private HashSet<string>? _outputs;
    private bool _building;
    private bool _disposed;

    // build receives the changed files; the list is empty when changes were missed and everything should be checked.
    public ProjectWatcher(string projectDirectory, Func<IReadOnlyCollection<string>, CancellationToken, Task> build, ProjectWatcherOptions? options = null)
    {
        ProjectDirectory = Path.GetFullPath(projectDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        _build = build ?? throw new ArgumentNullException(nameof(build));
        _options = options ?? new ProjectWatcherOptions();
        _timer = new Timer(_ => Fire(), null, Timeout.Infinite, Timeout.Infinite);
    }

    public string ProjectDirectory { get; }

    // True for a folder that holds any of the config files.
    public static bool HasConfig(string directory) =>
        ConfigFiles.Any(f => f != CompileConfig.DefaultsFileName && File.Exists(Path.Combine(directory, f)));

    public void Start()
    {
        lock (_gate)
        {
            if (_disposed || _files != null)
            {
                return;
            }

            _files = new FileSystemWatcher(ProjectDirectory)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size,
                InternalBufferSize = 64 * 1024,
            };
            _files.Changed += (_, e) => Notify(e.FullPath);
            _files.Created += (_, e) => Notify(e.FullPath);
            _files.Deleted += (_, e) => Notify(e.FullPath);
            _files.Renamed += (_, e) => Notify(e.FullPath);
            _files.Error += (_, _) => Schedule(null);
            _files.EnableRaisingEvents = true;
        }
    }

    // Reports a change; also the way in for a host that learns of changes itself.
    public void Notify(string file)
    {
        if (IsRelevant(file))
        {
            Schedule(Path.GetFullPath(file));
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _files?.Dispose();
            _timer.Dispose();
            _stop.Cancel();
        }
    }

    // A source or config file of this project that the tool did not write itself.
    internal bool IsRelevant(string file)
    {
        string full = Path.GetFullPath(file);
        if (!full.StartsWith(ProjectDirectory + Path.DirectorySeparatorChar, PathUtil.PathComparison))
        {
            return false;
        }

        string relative = full.Substring(ProjectDirectory.Length + 1);
        string[] parts = relative.Split(Path.DirectorySeparatorChar);
        if (parts.Take(parts.Length - 1).Any(p => IgnoredFolders.Contains(p, StringComparer.OrdinalIgnoreCase)))
        {
            return false;
        }

        if (parts.Length == 1 && ConfigFiles.Contains(parts[0], StringComparer.OrdinalIgnoreCase))
        {
            // The outputs are whatever the config says, so they are read again.
            lock (_gate)
            {
                _outputs = null;
            }

            return true;
        }

        return SourceExtensions.Contains(Path.GetExtension(full), StringComparer.OrdinalIgnoreCase) && !Outputs().Contains(full);
    }

    private HashSet<string> Outputs()
    {
        lock (_gate)
        {
            if (_outputs == null)
            {
                try
                {
                    _outputs = new HashSet<string>(ProjectProcessor.Outputs(ProjectDirectory), PathUtil.PathComparer);
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is NotSupportedException)
                {
                    _outputs = new HashSet<string>(PathUtil.PathComparer);
                }
            }

            return _outputs;
        }
    }

    private void Schedule(string? file)
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            // Null marks an overflow: something changed, but not what.
            _pending.Add(file ?? string.Empty);
            _timer.Change(_options.Delay, Timeout.InfiniteTimeSpan);
        }
    }

    private void Fire()
    {
        string[] changes;
        lock (_gate)
        {
            if (_disposed || _building || _pending.Count == 0)
            {
                return;
            }

            changes = _pending.Contains(string.Empty) ? Array.Empty<string>() : _pending.ToArray();
            _pending.Clear();
            _building = true;
        }

        _ = RunAsync(changes);
    }

    private async Task RunAsync(string[] changes)
    {
        try
        {
            await _build(changes, _stop.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            _options.Error?.Invoke(ex);
        }
        finally
        {
            lock (_gate)
            {
                _building = false;

                // Changes that arrived while building get their own run.
                if (!_disposed && _pending.Count > 0)
                {
                    _timer.Change(_options.Delay, Timeout.InfiniteTimeSpan);
                }
            }
        }
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace WebCondenser.Vsix;

// Each project's problems as of its last build or clean, kept in step with the Error List.
internal sealed class ProblemList
{
    private readonly Dictionary<string, Project> _projects = new Dictionary<string, Project>(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _shown = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _gate = new SemaphoreSlim(1, 1);
    private readonly IErrorList _list;
    private readonly ILog _log;
    private bool _failed;

    public ProblemList(IErrorList list, ILog log)
    {
        _list = list;
        _log = log;
    }

    // Starts the record of one build or clean. A problem that names no file is placed at home.
    public Run Begin(string path, string directory, string home) => new Run(path, directory, home);

    // Makes the run's problems the project's. finished is false for a build that stopped before it reached its entries.
    public async Task ShowAsync(Run run, bool finished, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!_projects.TryGetValue(run.Directory, out var project))
            {
                _projects[run.Directory] = project = new Project();
            }

            project.General = run.General;
            if (finished)
            {
                // An entry the run should have met and did not is no longer in the config.
                foreach (var gone in project.Entries.Where(e => run.Covers(e.Value.ConfigFile) && !run.Entries.ContainsKey(e.Key)).Select(e => e.Key).ToList())
                {
                    project.Entries.Remove(gone);
                }

                foreach (var entry in run.Entries)
                {
                    // An entry left as it was still has the problems of the run that made it.
                    project.Entries[entry.Key] = entry.Value.UpToDate && project.Entries.TryGetValue(entry.Key, out var before)
                        ? new Entry(entry.Value.ConfigFile, before.Problems.Concat(entry.Value.Problems).GroupBy(d => d.ToString()).Select(same => same.First()).ToList())
                        : entry.Value;
                }
            }

            await PublishAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    // Forgets every project that is no longer in one of the solution's project folders or has no config file left.
    public async Task KeepAsync(IReadOnlyCollection<string> projectDirectories, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var gone = _projects.Keys
                .Where(d => !ProjectProcessor.HasConfig(d) || !projectDirectories.Any(p => IsAtOrBelow(d, p)))
                .ToList();
            if (gone.Count > 0)
            {
                gone.ForEach(d => _projects.Remove(d));
                await PublishAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task ForgetAsync(IReadOnlyCollection<string> directories, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (directories.Count(d => _projects.Remove(d)) > 0)
            {
                await PublishAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private static bool IsAtOrBelow(string directory, string parent)
    {
        var root = parent.TrimEnd(Path.DirectorySeparatorChar);
        return directory.StartsWith(root, StringComparison.OrdinalIgnoreCase)
            && (directory.Length == root.Length || directory[root.Length] == Path.DirectorySeparatorChar);
    }

    // Tells the Error List about each file whose problems are not what it shows.
    private async Task PublishAsync(CancellationToken cancellationToken)
    {
        // A file can have problems from more than one project, and the list takes a file's problems as a whole.
        var wanted = _projects.Values
            .SelectMany(p => p.General.Concat(p.Entries.Values.SelectMany(e => e.Problems)))
            .GroupBy(d => d.File!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.GroupBy(d => d.ToString()).Select(same => same.First()).ToList(), StringComparer.OrdinalIgnoreCase);

        foreach (var file in _shown.Keys.Concat(wanted.Keys).Distinct(StringComparer.OrdinalIgnoreCase).ToList())
        {
            var problems = wanted.TryGetValue(file, out var found) ? found : [];
            var text = string.Join("\n", problems.Select(p => p.ToString()));
            if (_shown.TryGetValue(file, out var shown) ? shown == text : problems.Count == 0)
            {
                continue;
            }

            try
            {
                await _list.ShowAsync(file, problems, cancellationToken).ConfigureAwait(false);
                if (problems.Count == 0)
                {
                    _shown.Remove(file);
                }
                else
                {
                    _shown[file] = text;
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException && ex is not OperationCanceledException)
            {
                // Tried again with the next change; the Output pane has every problem meanwhile.
                if (!_failed)
                {
                    _failed = true;
                    _log.Write("The Error List could not be updated: " + ex.Message);
                }
            }
        }
    }

    // What one build or clean found.
    public sealed class Run
    {
        private readonly string? _only;
        private readonly string _home;

        internal Run(string path, string directory, string home)
        {
            Directory = directory;
            _home = home;

            // A config file other than webcondenser.json stands for its own list only.
            var name = Path.GetFileName(path);
            _only = System.IO.Directory.Exists(path) || Is(name, ProjectSettings.FileName) ? null
                : Is(name, CompileConfig.DefaultsFileName) ? Path.Combine(directory, CompileConfig.DefaultFileName)
                : Path.GetFullPath(path);
        }

        internal string Directory { get; }

        internal List<Diagnostic> General { get; } = [];

        internal Dictionary<string, Entry> Entries { get; } = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);

        // A problem of the project as a whole. Returns it with the file it is placed at.
        public Diagnostic Add(Diagnostic problem)
        {
            var placed = Place(problem);
            General.Add(placed);
            return placed;
        }

        // The problems of one compile entry or bundle. upToDate is true when the entry was left as it was.
        public void Add(string kind, string configFile, string output, bool upToDate, IEnumerable<Diagnostic> problems) =>
            Entries[kind + "|" + configFile + "|" + output] = new Entry(configFile, problems.Select(Place).ToList(), upToDate);

        internal bool Covers(string configFile) => _only == null || Is(_only, configFile);

        private static bool Is(string name, string expected) => string.Equals(name, expected, StringComparison.OrdinalIgnoreCase);

        // The Error List needs a full path for every problem.
        private Diagnostic Place(Diagnostic problem)
        {
            string file;
            try
            {
                file = string.IsNullOrEmpty(problem.File) ? _home : Path.GetFullPath(problem.File, Directory);
            }
            catch (Exception ex) when (FileProblem.IsOrBadPath(ex))
            {
                file = _home;
            }

            return file == problem.File ? problem : new Diagnostic(problem.Severity, problem.Code, problem.Message, file, problem.Line, problem.Column);
        }
    }

    internal sealed class Entry
    {
        public Entry(string configFile, List<Diagnostic> problems, bool upToDate = false)
        {
            ConfigFile = configFile;
            Problems = problems;
            UpToDate = upToDate;
        }

        public string ConfigFile { get; }

        public bool UpToDate { get; }

        public List<Diagnostic> Problems { get; }
    }

    private sealed class Project
    {
        public List<Diagnostic> General { get; set; } = [];

        public Dictionary<string, Entry> Entries { get; } = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
    }
}

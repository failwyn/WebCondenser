using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WebCondenser.Engines;

namespace WebCondenser.Vsix;

// Runs builds and cleans for a project folder or one of its config files, one at a time per project.
internal sealed class ProjectBuilder
{
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _gates = new ConcurrentDictionary<string, SemaphoreSlim>(StringComparer.OrdinalIgnoreCase);
    private readonly DownloadConsent _consent;
    private readonly OutputGuard _guard;
    private readonly ProblemList _problems;
    private readonly ILog _log;

    public ProjectBuilder(DownloadConsent consent, OutputGuard guard, ProblemList problems, ILog log)
    {
        _consent = consent;
        _guard = guard;
        _problems = problems;
        _log = log;
    }

    // Where engines come from for a build; tests give their own.
    internal Func<EngineResolverOptions> EngineOptions { get; set; } = EngineResolverOptions.FromEnvironment;

    public static string DirectoryOf(string path) => Directory.Exists(path) ? path : Path.GetDirectoryName(path)!;

    // quiet leaves out the summary when nothing was written and nothing went wrong.
    public async Task<bool> BuildAsync(string path, bool force, bool quiet, CancellationToken cancellationToken)
    {
        var directory = DirectoryOf(path);
        var gate = _gates.GetOrAdd(directory, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        var run = _problems.Begin(path, directory, HomeOf(path, directory));
        try
        {
            return await Task.Run(() => BuildCoreAsync(path, directory, run, force, quiet, cancellationToken), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (FileProblem.Is(ex))
        {
            _log.Write(run.Add(new Diagnostic(DiagnosticSeverity.Error, DiagnosticCodes.WriteFailed, ex.Message)));
            await _problems.ShowAsync(run, finished: false, cancellationToken).ConfigureAwait(false);
            return false;
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<bool> CleanAsync(string path, CancellationToken cancellationToken)
    {
        var directory = DirectoryOf(path);
        var gate = _gates.GetOrAdd(directory, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var allowed = await _guard.ForAsync(path, directory, ask: false, cancellationToken).ConfigureAwait(false);
            var result = await Task.Run(() => ProjectProcessor.Clean(path, allowed), cancellationToken).ConfigureAwait(false);
            var run = _problems.Begin(path, directory, HomeOf(path, directory));
            var name = Path.GetFileName(directory);
            foreach (var file in result.DeletedFiles)
            {
                _log.Write($"[{name}] deleted     {Relative(directory, file)}");
            }

            foreach (var diagnostic in result.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error))
            {
                _log.Write(run.Add(diagnostic));
            }

            _log.Write($"[{name}] {Count(result.DeletedFiles.Count, "file")} deleted");
            await _problems.ShowAsync(run, finished: true, cancellationToken).ConfigureAwait(false);
            return result.Success;
        }
        finally
        {
            gate.Release();
        }
    }

    private static string Relative(string directory, string file) => Path.GetRelativePath(directory, file).Replace('\\', '/');

    private static string Count(int count, string noun) =>
        count.ToString(CultureInfo.InvariantCulture) + " " + noun + (count == 1 ? string.Empty : "s");

    // Where a problem that names no file is placed: the project's settings file, or else the config file being built.
    private static string HomeOf(string path, string directory)
    {
        var settings = Path.Combine(directory, ProjectSettings.FileName);
        return File.Exists(settings) ? settings
            : File.Exists(path) ? path
            : ProjectProcessor.ConfigFileNames.Select(n => Path.Combine(directory, n)).FirstOrDefault(File.Exists) ?? path;
    }

    private async Task<bool> BuildCoreAsync(string path, string directory, ProblemList.Run run, bool force, bool quiet, CancellationToken cancellationToken)
    {
        var name = Path.GetFileName(directory);
        var watch = Stopwatch.StartNew();

        // A project whose settings cannot be read is not built, so there is nothing to ask about.
        var ask = !ProjectSettings.Load(directory).HasErrors;
        var allowed = await _guard.ForAsync(path, directory, ask, cancellationToken).ConfigureAwait(false);
        var host = new Host(this, name, run, allowed);
        var options = new ProjectBuildOptions { Force = force, Engines = EngineOptions() };

        var result = await ProjectBuild.RunAsync(path, host, options, cancellationToken).ConfigureAwait(false);
        await _problems.ShowAsync(run, finished: result != null, cancellationToken).ConfigureAwait(false);
        if (result == null)
        {
            return false;
        }

        var all = result.AllDiagnostics.ToList();
        var errors = all.Count(d => d.Severity == DiagnosticSeverity.Error);
        var warnings = all.Count(d => d.Severity == DiagnosticSeverity.Warning);
        if (!quiet || host.Written > 0 || errors > 0 || warnings > 0)
        {
            _log.Write(
                $"[{name}] {Count(host.Written, "file")} written, {Count(warnings, "warning")}, {Count(errors, "error")} " +
                $"({watch.Elapsed.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture)} s)");
        }

        return result.Success;
    }

    // A build's progress as lines in the extension's pane and its problems for the Error List, with the user asked what the build needs to know.
    private sealed class Host : IBuildHost
    {
        private readonly ProjectBuilder _builder;
        private readonly string _name;
        private readonly ProblemList.Run _run;
        private readonly Func<string, bool> _allowed;

        public Host(ProjectBuilder builder, string name, ProblemList.Run run, Func<string, bool> allowed)
        {
            _builder = builder;
            _name = name;
            _run = run;
            _allowed = allowed;
        }

        public int Written { get; private set; }

        public void Log(string message) => _builder._log.Write(message);

        public void Report(Diagnostic diagnostic) => _builder._log.Write(_run.Add(diagnostic));

        public void EngineFound(EngineLocation engine)
        {
        }

        public Task<bool> ConfirmDownloadAsync(EngineDownloadRequest request, CancellationToken cancellationToken) =>
            _builder._consent.AskAsync(request, cancellationToken);

        public bool AllowOutput(string file) => _allowed(file);

        public void Compiled(CompileResult result)
        {
            _run.Add("compile", result.Entry.ConfigFile, result.Entry.OutputFile, result.UpToDate, result.Diagnostics);
            Written += Finished("compiled", result.Entry.OutputFile, result.Success, result.WrittenFiles.Count, result.Diagnostics);
        }

        public void Bundled(BundleResult result)
        {
            _run.Add("bundle", result.Bundle.ConfigFile, result.Bundle.OutputFileName, result.UpToDate, result.Diagnostics);
            Written += Finished("bundled", result.Bundle.OutputFileName, result.Success, result.WrittenFiles.Count, result.Diagnostics);
        }

        private int Finished(string done, string output, bool success, int written, IReadOnlyList<Diagnostic> diagnostics)
        {
            if (!success)
            {
                _builder._log.Write($"[{_name}] failed      {output}");
            }
            else if (written > 0)
            {
                _builder._log.Write($"[{_name}] {done,-11} {output}");
            }

            foreach (var diagnostic in diagnostics)
            {
                _builder._log.Write(diagnostic);
            }

            return written;
        }
    }
}

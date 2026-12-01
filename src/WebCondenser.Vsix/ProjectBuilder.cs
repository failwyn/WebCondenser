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
    private readonly ILog _log;

    public ProjectBuilder(DownloadConsent consent, OutputGuard guard, ILog log)
    {
        _consent = consent;
        _guard = guard;
        _log = log;
    }

    // Where engines come from for a build; tests give their own.
    internal Func<EngineResolverOptions> EngineOptions { get; set; } = EngineResolverOptions.FromEnvironment;

    public static string DirectoryOf(string path) => Directory.Exists(path) ? path : Path.GetDirectoryName(path)!;

    // quiet leaves out the summary when nothing was written and nothing went wrong.
    public async Task<bool> BuildAsync(string path, bool force, bool quiet, CancellationToken cancellationToken)
    {
        string directory = DirectoryOf(path);
        SemaphoreSlim gate = _gates.GetOrAdd(directory, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await Task.Run(() => BuildCoreAsync(path, directory, force, quiet, cancellationToken), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (FileProblem.Is(ex))
        {
            _log.Write(new Diagnostic(DiagnosticSeverity.Error, DiagnosticCodes.WriteFailed, ex.Message, path));
            return false;
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<bool> CleanAsync(string path, CancellationToken cancellationToken)
    {
        string directory = DirectoryOf(path);
        SemaphoreSlim gate = _gates.GetOrAdd(directory, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            Func<string, bool> allowed = await _guard.ForAsync(path, directory, ask: false, cancellationToken).ConfigureAwait(false);
            CleanResult result = await Task.Run(() => ProjectProcessor.Clean(path, allowed), cancellationToken).ConfigureAwait(false);
            string name = Path.GetFileName(directory);
            foreach (string file in result.DeletedFiles)
            {
                _log.Write($"[{name}] deleted     {Relative(directory, file)}");
            }

            foreach (Diagnostic diagnostic in result.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error))
            {
                _log.Write(diagnostic);
            }

            _log.Write($"[{name}] {Count(result.DeletedFiles.Count, "file")} deleted");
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

    private async Task<bool> BuildCoreAsync(string path, string directory, bool force, bool quiet, CancellationToken cancellationToken)
    {
        string name = Path.GetFileName(directory);
        var watch = Stopwatch.StartNew();

        // A project whose settings cannot be read is not built, so there is nothing to ask about.
        bool ask = !ProjectSettings.Load(directory).HasErrors;
        Func<string, bool> allowed = await _guard.ForAsync(path, directory, ask, cancellationToken).ConfigureAwait(false);
        string settingsFile = Path.Combine(directory, ProjectSettings.FileName);
        var host = new Host(this, name, File.Exists(settingsFile) ? settingsFile : path, allowed);
        var options = new ProjectBuildOptions { Force = force, Engines = EngineOptions() };

        ProjectResult? result = await ProjectBuild.RunAsync(path, host, options, cancellationToken).ConfigureAwait(false);
        if (result == null)
        {
            return false;
        }

        List<Diagnostic> all = result.AllDiagnostics.ToList();
        int errors = all.Count(d => d.Severity == DiagnosticSeverity.Error);
        int warnings = all.Count(d => d.Severity == DiagnosticSeverity.Warning);
        if (!quiet || host.Written > 0 || errors > 0 || warnings > 0)
        {
            _log.Write(
                $"[{name}] {Count(host.Written, "file")} written, {Count(warnings, "warning")}, {Count(errors, "error")} " +
                $"({watch.Elapsed.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture)} s)");
        }

        return result.Success;
    }

    // A build's progress as lines in the extension's pane, with the user asked what the build needs to know.
    private sealed class Host : IBuildHost
    {
        private readonly ProjectBuilder _builder;
        private readonly string _name;
        private readonly string _file;
        private readonly Func<string, bool> _allowed;

        public Host(ProjectBuilder builder, string name, string file, Func<string, bool> allowed)
        {
            _builder = builder;
            _name = name;
            _file = file;
            _allowed = allowed;
        }

        public int Written { get; private set; }

        public void Log(string message) => _builder._log.Write(message);

        // A problem that names no file is placed at the project's settings file, or else at what was being built.
        public void Report(Diagnostic diagnostic) =>
            _builder._log.Write(string.IsNullOrEmpty(diagnostic.File)
                ? new Diagnostic(diagnostic.Severity, diagnostic.Code, diagnostic.Message, _file)
                : diagnostic);

        public void EngineFound(EngineLocation engine)
        {
        }

        public Task<bool> ConfirmDownloadAsync(EngineDownloadRequest request, CancellationToken cancellationToken) =>
            _builder._consent.AskAsync(request, cancellationToken);

        public bool AllowOutput(string file) => _allowed(file);

        public void Compiled(CompileResult result) =>
            Written += Finished("compiled", result.Entry.OutputFile, result.Success, result.WrittenFiles.Count, result.Diagnostics);

        public void Bundled(BundleResult result) =>
            Written += Finished("bundled", result.Bundle.OutputFileName, result.Success, result.WrittenFiles.Count, result.Diagnostics);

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

            foreach (Diagnostic diagnostic in diagnostics)
            {
                _builder._log.Write(diagnostic);
            }

            return written;
        }
    }
}

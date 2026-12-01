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
    private readonly EngineProvider _engines;
    private readonly OutputGuard _guard;
    private readonly OutputLog _log;

    public ProjectBuilder(EngineProvider engines, OutputGuard guard, OutputLog log)
    {
        _engines = engines;
        _guard = guard;
        _log = log;
    }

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
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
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

        ProjectSettings settings = ProjectSettings.Load(directory);
        if (settings.HasErrors)
        {
            Write(settings.Diagnostics);
            return false;
        }

        int written = 0;
        var options = new ProjectProcessorOptions
        {
            Force = force,
            Compiled = r => written += Report(name, "compiled", r.Entry.OutputFile, r.Success, r.WrittenFiles.Count, r.Diagnostics),
            Bundled = r => written += Report(name, "bundled", r.Bundle.OutputFileName, r.Success, r.WrittenFiles.Count, r.Diagnostics),
            AllowOutput = await _guard.ForAsync(path, directory, ask: true, cancellationToken).ConfigureAwait(false),
        };

        foreach (EngineKind kind in ProjectProcessor.RequiredEngines(path))
        {
            EngineLocation engine;
            try
            {
                engine = await _engines.ResolveAsync(kind, directory, cancellationToken).ConfigureAwait(false);
            }
            catch (EngineResolutionException ex)
            {
                _log.Write(new Diagnostic(DiagnosticSeverity.Error, ex.FileMismatch ? DiagnosticCodes.EngineChanged : DiagnosticCodes.EngineMissing, ex.Message, settings.File ?? path));
                return false;
            }

            options.SetEnginePath(kind, engine.Path);
        }

        ProjectResult result = new ProjectProcessor(options).Process(path, cancellationToken);
        Write(result.ConfigDiagnostics);

        List<Diagnostic> all = result.AllDiagnostics.ToList();
        int errors = all.Count(d => d.Severity == DiagnosticSeverity.Error);
        int warnings = all.Count(d => d.Severity == DiagnosticSeverity.Warning);
        if (!quiet || written > 0 || errors > 0 || warnings > 0)
        {
            _log.Write(
                $"[{name}] {Count(written, "file")} written, {Count(warnings, "warning")}, {Count(errors, "error")} " +
                $"({watch.Elapsed.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture)} s)");
        }

        return result.Success;
    }

    private int Report(string name, string done, string output, bool success, int written, IReadOnlyList<Diagnostic> diagnostics)
    {
        if (!success)
        {
            _log.Write($"[{name}] failed      {output}");
        }
        else if (written > 0)
        {
            _log.Write($"[{name}] {done,-11} {output}");
        }

        Write(diagnostics);
        return written;
    }

    private void Write(IEnumerable<Diagnostic> diagnostics)
    {
        foreach (Diagnostic diagnostic in diagnostics)
        {
            _log.Write(diagnostic);
        }
    }
}
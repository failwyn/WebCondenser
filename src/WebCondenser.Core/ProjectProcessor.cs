using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace WebCondenser;

public sealed class ProjectProcessorOptions
{
    // Full path to Dart Sass's dart.exe; needed when the project has compile entries.
    public string? SassPath { get; set; }

    // Full path to esbuild; needed when anything is minified.
    public string? EsbuildPath { get; set; }

    // Target used when neither a bundle nor webcondenser.json sets one. Defaults to esnext.
    public string? DefaultTarget { get; set; }

    // Rebuild everything, whatever the timestamps say.
    public bool Force { get; set; }

    // Also report esbuild warnings, not only errors.
    public bool ReportEngineWarnings { get; set; }

    // Where intermediate files go. Defaults to the user's temp folder.
    public string? TempDirectory { get; set; }
}

public sealed class ProjectResult
{
    internal ProjectResult(IReadOnlyList<Diagnostic> configDiagnostics, IReadOnlyList<CompileResult> compiled, IReadOnlyList<BundleResult> bundles)
    {
        ConfigDiagnostics = configDiagnostics;
        Compiled = compiled;
        Bundles = bundles;
    }

    // Problems with the config files themselves.
    public IReadOnlyList<Diagnostic> ConfigDiagnostics { get; }

    public IReadOnlyList<CompileResult> Compiled { get; }

    public IReadOnlyList<BundleResult> Bundles { get; }

    public IEnumerable<Diagnostic> AllDiagnostics =>
        ConfigDiagnostics.Concat(Compiled.SelectMany(c => c.Diagnostics)).Concat(Bundles.SelectMany(b => b.Diagnostics));

    public bool Success => !AllDiagnostics.Any(d => d.Severity == DiagnosticSeverity.Error);
}

// Builds a project folder: compiles its stylesheets first, then makes its bundles.
public sealed class ProjectProcessor
{
    private readonly CompileProcessor _compiler;
    private readonly BundleProcessor _bundler;

    public ProjectProcessor(ProjectProcessorOptions? options = null)
    {
        options ??= new ProjectProcessorOptions();
        _compiler = new CompileProcessor(new CompileProcessorOptions
        {
            SassPath = options.SassPath,
            EsbuildPath = options.EsbuildPath,
            DefaultTarget = options.DefaultTarget,
            Force = options.Force,
            TempDirectory = options.TempDirectory,
        });
        _bundler = new BundleProcessor(new BundleProcessorOptions
        {
            EsbuildPath = options.EsbuildPath,
            DefaultTarget = options.DefaultTarget,
            Force = options.Force,
            ReportEngineWarnings = options.ReportEngineWarnings,
            TempDirectory = options.TempDirectory,
        });
    }

    public ProjectResult Process(string projectDirectory, CancellationToken cancellationToken = default)
    {
        CompileConfigResult compile = CompileConfig.LoadProject(projectDirectory);
        BundleConfigResult bundles = BundleConfig.LoadProject(projectDirectory);
        var diagnostics = compile.Diagnostics.Concat(bundles.Diagnostics).Concat(compile.Settings.Diagnostics).ToList();
        var compiled = new List<CompileResult>();
        var bundled = new List<BundleResult>();

        // A broken settings file stops the run.
        if (!compile.Settings.HasErrors)
        {
            foreach (CompileEntry entry in compile.Entries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                compiled.Add(_compiler.Process(entry, cancellationToken));
            }

            foreach (BundleResult result in _bundler.Process(bundles, cancellationToken))
            {
                bundled.Add(result);
            }
        }

        return new ProjectResult(diagnostics, compiled, bundled);
    }
}

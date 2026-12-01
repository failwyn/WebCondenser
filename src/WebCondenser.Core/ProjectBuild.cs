using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using WebCondenser.Engines;

namespace WebCondenser;

// What a host supplies to a build: where its messages go and its answers to the build's questions.
public interface IBuildHost
{
    // A note on what is happening, such as an engine being downloaded.
    void Log(string message);

    // A problem with the settings, the configuration or an engine.
    void Report(Diagnostic diagnostic);

    // An engine the build is going to run.
    void EngineFound(EngineLocation engine);

    // Asked before an engine version without a built-in hash is downloaded.
    Task<bool> ConfirmDownloadAsync(EngineDownloadRequest request, CancellationToken cancellationToken);

    // Asked about each entry's output file before anything is written for it.
    bool AllowOutput(string file);

    // Called as each compile entry finishes.
    void Compiled(CompileResult result);

    // Called as each bundle finishes.
    void Bundled(BundleResult result);
}

public sealed class ProjectBuildOptions
{
    // Where engines come from. The host's log and its answer about downloads are used where none is set here.
    public EngineResolverOptions Engines { get; set; } = new EngineResolverOptions();

    // Engine versions that win over the project's pins for this build.
    public IDictionary<EngineKind, string> EngineVersions { get; } = new Dictionary<EngineKind, string>();

    // Target used when neither a bundle nor webcondenser.json sets one. Defaults to esnext.
    public string? DefaultTarget { get; set; }

    // Rebuild everything, whatever the timestamps say.
    public bool Force { get; set; }

    // Also report esbuild warnings, not only errors.
    public bool ReportEngineWarnings { get; set; }

    // Where intermediate files go. Defaults to the user's temp folder.
    public string? TempDirectory { get; set; }
}

// Builds a project for a host: reads its settings, finds the engines it needs, then compiles and bundles.
public static class ProjectBuild
{
    // Null when the build stopped before anything was processed; the host has been told why.
    public static async Task<ProjectResult?> RunAsync(
        string path,
        IBuildHost host,
        ProjectBuildOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        options ??= new ProjectBuildOptions();
        string directory = Directory.Exists(path) ? path : Path.GetDirectoryName(Path.GetFullPath(path))!;

        ProjectSettings settings = ProjectSettings.Load(directory);
        if (settings.HasErrors)
        {
            Report(host, settings.Diagnostics);
            return null;
        }

        EngineResolverOptions engines = options.Engines;
        engines.Log ??= host.Log;
        engines.ConfirmDownload ??= host.ConfirmDownloadAsync;
        var resolver = new EngineResolver(engines);

        var processing = new ProjectProcessorOptions
        {
            Force = options.Force,
            DefaultTarget = options.DefaultTarget,
            ReportEngineWarnings = options.ReportEngineWarnings,
            TempDirectory = options.TempDirectory,
            AllowOutput = host.AllowOutput,
            Compiled = host.Compiled,
            Bundled = host.Bundled,
        };

        foreach (EngineKind kind in ProjectProcessor.RequiredEngines(path))
        {
            EngineLocation engine;
            try
            {
                options.EngineVersions.TryGetValue(kind, out string? version);
                engine = await resolver.ResolveAsync(kind, directory, version, cancellationToken).ConfigureAwait(false);
            }
            catch (EngineResolutionException ex)
            {
                host.Report(new Diagnostic(DiagnosticSeverity.Error, ex.FileMismatch ? DiagnosticCodes.EngineChanged : DiagnosticCodes.EngineMissing, ex.Message));
                return null;
            }

            host.EngineFound(engine);
            processing.SetEnginePath(kind, engine.Path);
        }

        ProjectResult result = new ProjectProcessor(processing).Process(path, cancellationToken);
        Report(host, result.ConfigDiagnostics);
        return result;
    }

    private static void Report(IBuildHost host, IEnumerable<Diagnostic> diagnostics)
    {
        foreach (Diagnostic diagnostic in diagnostics)
        {
            host.Report(diagnostic);
        }
    }
}

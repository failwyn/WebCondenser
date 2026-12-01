using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Build.Framework;
using WebCondenser.Engines;

namespace WebCondenser.Build;

// Compiles the project's stylesheets and makes its bundles.
public sealed class BuildTask : CondenserTask
{
    // The package this task came from; its tools folder holds the engines.
    public string? PackageDirectory { get; set; }

    // esbuild target when neither a bundle nor webcondenser.json sets one.
    public string? Target { get; set; }

    public bool Force { get; set; }

    public bool Offline { get; set; }

    public bool EngineWarnings { get; set; }

    // Lets a pinned engine version without a built-in hash be downloaded; its npm signature is still checked.
    public bool AllowUnlistedEngines { get; set; }

    // The folder whose files the project counts as content by itself, such as wwwroot; empty to report none.
    public string? ContentFolder { get; set; }

    // The files the project already lists.
    public string[]? KnownFiles { get; set; }

    // Generated files in the content folder that the project does not list yet.
    [Output]
    public string[] NewContent { get; private set; } = Array.Empty<string>();

    internal Func<EngineResolverOptions> EngineOptions { get; set; } = EngineResolverOptions.FromEnvironment;

    protected override bool Run(string directory)
    {
        ProjectSettings settings = ProjectSettings.Load(directory);
        if (settings.HasErrors)
        {
            Report(settings.Diagnostics);
            return false;
        }

        string? target = string.IsNullOrWhiteSpace(Target) ? null : Target!.Trim();
        if (target != null && !ProjectSettings.IsValidTarget(target))
        {
            Report(new Diagnostic(DiagnosticSeverity.Error, DiagnosticCodes.SettingsInvalid, $"WebCondenserTarget '{target}' is not a target; use for example es2020 or chrome100,firefox100."));
            return false;
        }

        var options = new ProjectBuildOptions
        {
            Force = Force,
            DefaultTarget = target,
            ReportEngineWarnings = EngineWarnings,
            Engines = EngineOptions(),
        };

        if (AllowUnlistedEngines)
        {
            options.Engines.ConfirmDownload = (_, _) => Task.FromResult(true);
        }

        if (!string.IsNullOrWhiteSpace(PackageDirectory))
        {
            options.Engines.PackageDirectory = Path.GetFullPath(PackageDirectory);
        }

        if (Offline)
        {
            options.Engines.AllowDownload = false;
        }

        ProjectResult? result = ProjectBuild.RunAsync(directory, new Host(this, directory), options, Cancellation).GetAwaiter().GetResult();
        if (result == null)
        {
            return false;
        }

        NewContent = FindNewContent(directory);
        return result.Success;
    }

    private string[] FindNewContent(string directory)
    {
        if (string.IsNullOrWhiteSpace(ContentFolder))
        {
            return Array.Empty<string>();
        }

        string folder = Path.Combine(directory, ContentFolder!.Trim()) + Path.DirectorySeparatorChar;
        var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (string file in KnownFiles ?? Array.Empty<string>())
            {
                known.Add(Path.GetFullPath(Path.Combine(directory, file)));
            }

            return ProjectProcessor.Outputs(directory)
                .Select(Path.GetFullPath)
                .Where(f => f.StartsWith(folder, StringComparison.OrdinalIgnoreCase) && !known.Contains(f) && File.Exists(f))
                .Select(f => Relative(directory, f))
                .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
        catch (Exception ex) when (FileProblem.IsOrBadPath(ex))
        {
            Message(MessageImportance.Low, "WebCondenser: the generated files could not be listed. " + ex.Message);
            return Array.Empty<string>();
        }
    }

    // The build's messages as MSBuild messages; there is nobody to ask, so a download that needs a yes gets a no.
    private sealed class Host : IBuildHost
    {
        private readonly BuildTask _task;
        private readonly string _directory;
        private bool _declined;

        public Host(BuildTask task, string directory)
        {
            _task = task;
            _directory = directory;
        }

        public void Log(string message) => _task.Message(MessageImportance.Normal, message);

        public void Report(Diagnostic diagnostic)
        {
            bool engine = diagnostic.Code == DiagnosticCodes.EngineMissing || diagnostic.Code == DiagnosticCodes.EngineChanged;
            _task.Report(_declined && engine
                ? new Diagnostic(
                    diagnostic.Severity,
                    diagnostic.Code,
                    diagnostic.Message + $" Set WebCondenserAllowUnlistedEngines to true in the project, or {EngineResolverOptions.AllowUnlistedVariable}=1 on the machine, to allow it.",
                    diagnostic.File)
                : diagnostic);
        }

        public void EngineFound(EngineLocation engine) =>
            _task.Message(MessageImportance.Low, $"WebCondenser: {engine.Kind} {engine.Version} ({engine.Source}) {engine.Path}");

        public Task<bool> ConfirmDownloadAsync(EngineDownloadRequest request, System.Threading.CancellationToken cancellationToken)
        {
            _declined = true;
            return Task.FromResult(false);
        }

        public bool AllowOutput(string file) => true;

        public void Compiled(CompileResult result) => _task.Report(_directory, result.Entry.OutputFile, result.WrittenFiles, result.Diagnostics);

        public void Bundled(BundleResult result) => _task.Report(_directory, result.Bundle.OutputFileName, result.WrittenFiles, result.Diagnostics);
    }

    private void Report(string directory, string output, IReadOnlyList<string> written, IReadOnlyList<Diagnostic> diagnostics)
    {
        foreach (string file in written)
        {
            Message(MessageImportance.High, "WebCondenser -> " + Relative(directory, file));
        }

        if (written.Count == 0)
        {
            Message(MessageImportance.Low, $"WebCondenser: {output} did not change");
        }

        Report(diagnostics);
    }
}

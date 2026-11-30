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

        var options = new ProjectProcessorOptions
        {
            Force = Force,
            DefaultTarget = target,
            ReportEngineWarnings = EngineWarnings,
            Compiled = r => Report(directory, r.Entry.OutputFile, r.WrittenFiles, r.Diagnostics),
            Bundled = r => Report(directory, r.Bundle.OutputFileName, r.WrittenFiles, r.Diagnostics),
        };

        if (!ResolveEngines(directory, options))
        {
            return false;
        }

        ProjectResult result = new ProjectProcessor(options).Process(directory, Cancellation);
        Report(result.ConfigDiagnostics);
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
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is NotSupportedException)
        {
            Message(MessageImportance.Low, "WebCondenser: the generated files could not be listed. " + ex.Message);
            return Array.Empty<string>();
        }
    }

    private bool ResolveEngines(string directory, ProjectProcessorOptions options)
    {
        bool declined = false;
        EngineResolverOptions engineOptions = EngineOptions();
        engineOptions.Log = text => Message(MessageImportance.Normal, text);
        if (AllowUnlistedEngines)
        {
            engineOptions.ConfirmDownload = (_, _) => Task.FromResult(true);
        }

        engineOptions.ConfirmDownload ??= (_, _) =>
        {
            declined = true;
            return Task.FromResult(false);
        };

        if (!string.IsNullOrWhiteSpace(PackageDirectory))
        {
            engineOptions.PackageDirectory = Path.GetFullPath(PackageDirectory);
        }

        if (Offline)
        {
            engineOptions.AllowDownload = false;
        }

        var resolver = new EngineResolver(engineOptions);
        foreach (EngineKind kind in ProjectProcessor.RequiredEngines(directory))
        {
            EngineLocation engine;
            try
            {
                engine = resolver.ResolveAsync(kind, directory, null, Cancellation).GetAwaiter().GetResult();
            }
            catch (EngineResolutionException ex)
            {
                string hint = declined ? $" Set WebCondenserAllowUnlistedEngines to true in the project, or {EngineResolverOptions.AllowUnlistedVariable}=1 on the machine, to allow it." : string.Empty;
                Report(new Diagnostic(DiagnosticSeverity.Error, ex.FileMismatch ? DiagnosticCodes.EngineChanged : DiagnosticCodes.EngineMissing, ex.Message + hint));
                return false;
            }

            Message(MessageImportance.Low, $"WebCondenser: {kind} {engine.Version} ({engine.Source}) {engine.Path}");
            options.SetEnginePath(kind, engine.Path);
        }

        return true;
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

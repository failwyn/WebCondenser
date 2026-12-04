using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using WebCondenser.Engines;
using WebCondenser.Internal;

namespace WebCondenser;

public sealed class ProjectProcessorOptions
{
    // Full path to Dart Sass's dart.exe; needed when the project compiles Sass.
    public string? SassPath { get; set; }

    // Full path to esbuild; needed when anything is minified or a script is compiled.
    public string? EsbuildPath { get; set; }

    // Full path to Lightning CSS; needed when a compile entry sets autoPrefix.
    public string? LightningCssPath { get; set; }

    // Sets the path of one engine.
    public void SetEnginePath(EngineKind kind, string path)
    {
        switch (kind)
        {
            case EngineKind.Sass: SassPath = path; break;
            case EngineKind.LightningCss: LightningCssPath = path; break;
            default: EsbuildPath = path; break;
        }
    }

    // Target used when neither a bundle nor webcondenser.json sets one. Defaults to esnext.
    public string? DefaultTarget { get; set; }

    // Rebuild everything, whatever the timestamps say.
    public bool Force { get; set; }

    // Also report esbuild warnings, not only errors.
    public bool ReportEngineWarnings { get; set; }

    // Where intermediate files go. Defaults to the user's temp folder.
    public string? TempDirectory { get; set; }

    // Asked about each entry's output file before anything is written; false leaves the entry unbuilt. Null allows every file.
    public Func<string, bool>? AllowOutput { get; set; }

    // Called as each compile entry finishes.
    public Action<CompileResult>? Compiled { get; set; }

    // Called as each bundle finishes.
    public Action<BundleResult>? Bundled { get; set; }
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

public sealed class CleanResult
{
    internal CleanResult(IReadOnlyList<string> deletedFiles, IReadOnlyList<Diagnostic> diagnostics)
    {
        DeletedFiles = deletedFiles;
        Diagnostics = diagnostics;
    }

    public IReadOnlyList<string> DeletedFiles { get; }

    public IReadOnlyList<Diagnostic> Diagnostics { get; }

    public bool Success => !Diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error);
}

// Builds a project folder, or only what one of its config files lists: compile entries first, then bundles.
public sealed class ProjectProcessor
{
    private readonly ProjectProcessorOptions _options;
    private readonly CompileProcessor _compiler;
    private readonly BundleProcessor _bundler;

    public ProjectProcessor(ProjectProcessorOptions? options = null)
    {
        _options = options ?? new ProjectProcessorOptions();
        _compiler = new CompileProcessor(new CompileProcessorOptions
        {
            SassPath = _options.SassPath,
            EsbuildPath = _options.EsbuildPath,
            LightningCssPath = _options.LightningCssPath,
            DefaultTarget = _options.DefaultTarget,
            Force = _options.Force,
            TempDirectory = _options.TempDirectory,
            AllowOutput = _options.AllowOutput,
        });
        _bundler = new BundleProcessor(new BundleProcessorOptions
        {
            EsbuildPath = _options.EsbuildPath,
            LightningCssPath = _options.LightningCssPath,
            DefaultTarget = _options.DefaultTarget,
            Force = _options.Force,
            ReportEngineWarnings = _options.ReportEngineWarnings,
            TempDirectory = _options.TempDirectory,
            AllowOutput = _options.AllowOutput,
        });
    }

    // The files that say what a project builds.
    public static IReadOnlyList<string> ConfigFileNames { get; } =
        [BundleConfig.DefaultFileName, CompileConfig.DefaultFileName, ProjectSettings.FileName];

    // True for a folder that holds one of the config files.
    public static bool HasConfig(string directory) => ConfigFileNames.Any(f => File.Exists(Path.Combine(directory, f)));

    // True for the name of a config file or of the compile defaults that go with one.
    public static bool IsConfigFileName(string name) =>
        string.Equals(name, CompileConfig.DefaultsFileName, StringComparison.OrdinalIgnoreCase) ||
        ConfigFileNames.Contains(name, StringComparer.OrdinalIgnoreCase);

    // The engines a build of this path will run.
    public static IReadOnlyCollection<EngineKind> RequiredEngines(string path)
    {
        var work = Work.Load(path);
        var engines = new List<EngineKind>();
        if (work.Entries.Any(e => e.IsSass))
        {
            engines.Add(EngineKind.Sass);
        }

        // Everything that is minified: the bundles, and the minified copy of each compiled file.
        var minified = work.Bundles.Where(b => b.Minify.Enabled && b.Kind != AssetKind.Html && b.Kind != AssetKind.Unknown)
            .Concat(work.Entries.Where(e => e.IsSupported && e.MinifiesOutput).Select(e => new Bundle(e.ConfigFile, e.OutputFile, [e.OutputFile], e.Minify)))
            .ToList();
        var byLightning = minified.Where(b => CssMinifier.UsesLightningCss(b, work.Settings, null)).ToList();
        if (minified.Count > byLightning.Count || work.Entries.Any(e => e.IsScript))
        {
            engines.Add(EngineKind.Esbuild);
        }

        if (byLightning.Count > 0 || work.Entries.Any(e => e.IsSass && e.AutoPrefix != null))
        {
            engines.Add(EngineKind.LightningCss);
        }

        return engines;
    }

    // Every file a build of this path may write.
    public static IReadOnlyCollection<string> Outputs(string path)
    {
        var work = Work.Load(path);
        var files = new HashSet<string>(PathUtil.PathComparer);
        // An entry whose paths cannot be formed writes nothing.
        foreach (var entry in work.Entries)
        {
            try
            {
                files.UnionWith(CompileProcessor.GeneratedFiles(entry));
            }
            catch (Exception ex) when (FileProblem.Is(ex))
            {
            }
        }

        foreach (var bundle in work.Bundles)
        {
            try
            {
                files.UnionWith(BundleProcessor.GeneratedFiles(bundle, InputResolver.Resolve(bundle).Files));
            }
            catch (Exception ex) when (FileProblem.Is(ex))
            {
            }
        }

        return files;
    }

    public ProjectResult Process(string path, CancellationToken cancellationToken = default)
    {
        var work = Work.Load(path);
        var compiled = new List<CompileResult>();
        var bundled = new List<BundleResult>();

        // A broken settings file stops the run.
        if (!work.Settings.HasErrors)
        {
            foreach (var entry in work.Entries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var result = _compiler.Process(entry, cancellationToken);
                compiled.Add(result);
                _options.Compiled?.Invoke(result);
            }

            foreach (var bundle in work.Bundles)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var result = _bundler.Process(bundle, work.Settings, cancellationToken);
                bundled.Add(result);
                _options.Bundled?.Invoke(result);
            }
        }

        return new ProjectResult(work.Diagnostics, compiled, bundled);
    }

    // Deletes the generated files, never a source file. allowOutput is asked as in a build.
    public static CleanResult Clean(string path, Func<string, bool>? allowOutput = null)
    {
        var work = Work.Load(path);
        var deleted = new List<string>();
        var diagnostics = new List<Diagnostic>(work.Diagnostics);

        foreach (var bundle in work.Bundles)
        {
            if (allowOutput != null && bundle.Kind != AssetKind.Html && !allowOutput(bundle.OutputFile))
            {
                diagnostics.Add(OutputWriter.NotAllowed(bundle.OutputFileName, bundle.OutputFile, bundle.ConfigFile));
                continue;
            }

            Delete(() => BundleProcessor.Clean(bundle, diagnostics), bundle.OutputFileName, bundle.ConfigFile, deleted, diagnostics);
        }

        foreach (var entry in work.Entries)
        {
            if (allowOutput != null && entry.IsSupported && !allowOutput(entry.OutputPath))
            {
                diagnostics.Add(OutputWriter.NotAllowed(entry.OutputFile, entry.OutputPath, entry.ConfigFile));
                continue;
            }

            Delete(() => CompileProcessor.Clean(entry), entry.OutputFile, entry.ConfigFile, deleted, diagnostics);
        }

        return new CleanResult(deleted, diagnostics);
    }

    private static void Delete(Func<IReadOnlyList<string>> clean, string output, string configFile, List<string> deleted, List<Diagnostic> diagnostics)
    {
        try
        {
            deleted.AddRange(clean());
        }
        catch (Exception ex) when (FileProblem.Is(ex))
        {
            diagnostics.Add(new Diagnostic(DiagnosticSeverity.Error, DiagnosticCodes.WriteFailed, $"{output}: {ex.Message}", configFile));
        }
    }

    // What a path asks for: both lists for a folder, one of them for a config file.
    private sealed class Work
    {
        private Work(IReadOnlyList<CompileEntry> entries, IReadOnlyList<Bundle> bundles, IEnumerable<Diagnostic> diagnostics, ProjectSettings settings)
        {
            Entries = entries;
            Bundles = bundles;
            Settings = settings;
            Diagnostics = diagnostics.Concat(settings.Diagnostics).ToList();
        }

        public IReadOnlyList<CompileEntry> Entries { get; }

        public IReadOnlyList<Bundle> Bundles { get; }

        public ProjectSettings Settings { get; }

        public IReadOnlyList<Diagnostic> Diagnostics { get; }

        public static Work Load(string path)
        {
            var full = Path.GetFullPath(path);
            var name = Path.GetFileName(full);
            var folder = Directory.Exists(full);

            if (folder || Is(name, ProjectSettings.FileName))
            {
                var directory = folder ? full : Path.GetDirectoryName(full)!;
                var compile = CompileConfig.LoadProject(directory);
                var bundles = BundleConfig.LoadProject(directory);
                return new Work(compile.Entries, bundles.Bundles, compile.Diagnostics.Concat(bundles.Diagnostics), compile.Settings);
            }

            if (Is(name, CompileConfig.DefaultFileName) || Is(name, CompileConfig.DefaultsFileName))
            {
                var compile = CompileConfig.Load(Path.Combine(Path.GetDirectoryName(full)!, CompileConfig.DefaultFileName));
                return new Work(compile.Entries, [], compile.Diagnostics, compile.Settings);
            }

            var config = BundleConfig.Load(full);
            return new Work([], config.Bundles, config.Diagnostics, config.Settings);
        }

        private static bool Is(string name, string expected) => string.Equals(name, expected, StringComparison.OrdinalIgnoreCase);
    }
}

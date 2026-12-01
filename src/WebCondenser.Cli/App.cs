using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using WebCondenser.Engines;

namespace WebCondenser.Cli;

internal sealed class App
{
    public const int Ok = 0;
    public const int Failed = 1;
    public const int BadArguments = 2;

    private static readonly EngineKind[] AllEngines = EngineInfo.All.Select(e => e.Kind).ToArray();

    private readonly TextWriter _out;
    private readonly TextWriter _error;
    private readonly TextReader? _input;
    private readonly Func<EngineResolverOptions> _environment;
    private bool _downloadDeclined;

    // input is null when there is nobody to answer a question.
    public App(TextWriter output, TextWriter error, TextReader? input = null, Func<EngineResolverOptions>? environment = null)
    {
        _out = output;
        _error = error;
        _input = input;
        _environment = environment ?? EngineResolverOptions.FromEnvironment;
    }

    public bool UseColor { get; set; }

    public string CurrentDirectory { get; set; } = Directory.GetCurrentDirectory();

    public static string Version
    {
        get
        {
            string version = typeof(App).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0";
            int build = version.IndexOf('+');
            return build < 0 ? version : version.Substring(0, build);
        }
    }

    public async Task<int> RunAsync(string[] args, CancellationToken cancellationToken = default)
    {
        try
        {
            CommandLine command = CommandLine.Parse(args);
            if (command.Has("version"))
            {
                _out.WriteLine(Version);
                return Ok;
            }

            if (command.Has("help") || command.Verb == CommandLine.Help)
            {
                _out.Write(HelpText.Create(Version));
                return Ok;
            }

            switch (command.Verb)
            {
                case CommandLine.Clean: return Clean(command);
                case CommandLine.Import: return Import(command);
                case CommandLine.Init: return Init(command);
                case CommandLine.Engines: return await ShowEnginesAsync(command, cancellationToken).ConfigureAwait(false);
                case CommandLine.SeedEngines: return await SeedEnginesAsync(command, cancellationToken).ConfigureAwait(false);
                default: return await BuildAsync(command, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (UsageException ex)
        {
            _error.WriteLine("webcondenser: " + ex.Message);
            _error.WriteLine("Run 'webcondenser --help' for usage.");
            return BadArguments;
        }
        catch (OperationCanceledException)
        {
            _error.WriteLine("Cancelled.");
            return Failed;
        }
    }

    private async Task<int> BuildAsync(CommandLine command, CancellationToken cancellationToken)
    {
        command.Allow(
            "force", "target", "engine-warnings", "quiet", "verbose", "esbuild-version", "sass-version", "lightningcss-version",
            "esbuild-path", "sass-path", "lightningcss-path", "engine-cache", "mirror", "offline", "allow-unlisted-engines");

        string path = TargetPath(command);
        string directory = ProjectDirectory(path);
        bool quiet = command.Has("quiet");
        bool verbose = command.Has("verbose");
        if (command.Get("target") is string target && !ProjectSettings.IsValidTarget(target))
        {
            throw new UsageException($"'{target}' is not a target; use for example es2020 or chrome100,firefox100.");
        }

        if (Directory.Exists(path) && !ProjectProcessor.HasConfig(path))
        {
            IReadOnlyList<string> names = ProjectProcessor.ConfigFileNames;
            Print(new Diagnostic(DiagnosticSeverity.Error, DiagnosticCodes.ConfigNotFound, $"There is no {string.Join(", ", names.Take(names.Count - 1))} or {names[names.Count - 1]} in '{path}'."));
            return Failed;
        }

        var watch = Stopwatch.StartNew();
        var options = new ProjectBuildOptions
        {
            Force = command.Has("force"),
            DefaultTarget = command.Get("target"),
            ReportEngineWarnings = command.Has("engine-warnings"),
            Engines = EngineOptions(command, quiet),
        };

        foreach (EngineKind kind in AllEngines)
        {
            if (command.Get(VersionOption(kind)) is string version)
            {
                options.EngineVersions[kind] = version;
            }
        }

        var host = new BuildHost(this, directory, quiet, verbose);
        ProjectResult? result = await ProjectBuild.RunAsync(path, host, options, cancellationToken).ConfigureAwait(false);
        if (result == null)
        {
            return Failed;
        }

        if (!quiet)
        {
            int written = host.Written;
            List<Diagnostic> all = result.AllDiagnostics.ToList();
            _out.WriteLine(
                $"{Count(result.Compiled.Count, "stylesheet")}, {Count(result.Bundles.Count, "bundle")}: {Count(written, "file")} written, " +
                $"{Count(all.Count(d => d.Severity == DiagnosticSeverity.Warning), "warning")}, {Count(all.Count(d => d.Severity == DiagnosticSeverity.Error), "error")} " +
                $"in {watch.Elapsed.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture)} s");
        }

        return result.Success ? Ok : Failed;
    }

    private int Clean(CommandLine command)
    {
        command.Allow("quiet");
        string path = TargetPath(command);
        string directory = ProjectDirectory(path);

        CleanResult result = ProjectProcessor.Clean(path);
        if (!command.Has("quiet"))
        {
            foreach (string file in result.DeletedFiles)
            {
                _out.WriteLine("  deleted     " + Relative(directory, file));
            }

            _out.WriteLine(Count(result.DeletedFiles.Count, "file") + " deleted");
        }

        Print(result.Diagnostics);
        return result.Success ? Ok : Failed;
    }

    private int Import(CommandLine command)
    {
        command.Allow("keep", "delete", "no-bundles", "no-compile", "quiet");
        if (command.Has("keep") && command.Has("delete"))
        {
            throw new UsageException("Use either '--keep' or '--delete', not both.");
        }

        if (command.Has("no-bundles") && command.Has("no-compile"))
        {
            throw new UsageException("'--no-bundles' and '--no-compile' together leave nothing to import.");
        }

        string directory = ProjectDirectory(TargetPath(command));
        var options = new ImportOptions
        {
            Bundles = !command.Has("no-bundles"),
            Compile = !command.Has("no-compile"),
            OldFiles = command.Has("keep") ? ImportedFileAction.Keep : command.Has("delete") ? ImportedFileAction.Delete : ImportedFileAction.Backup,
        };

        ImportResult result = ProjectImport.Import(directory, options);
        Print(result.Diagnostics);
        if (!command.Has("quiet"))
        {
            if (result.Changed)
            {
                string after = options.OldFiles == ImportedFileAction.Keep ? "The old files were kept and are ignored from now on."
                    : options.OldFiles == ImportedFileAction.Delete ? "The old files were deleted."
                    : "The old files were renamed to .bak.";
                _out.WriteLine($"Imported {string.Join(", ", result.ImportedFiles.Select(Path.GetFileName))} into {Path.GetFileName(result.TargetFile)}. {after}");
            }
            else
            {
                _out.WriteLine("Nothing was imported.");
            }
        }

        return result.Success ? Ok : Failed;
    }

    private int Init(CommandLine command)
    {
        command.Allow("quiet");
        ProjectFileEdit result = ProjectConfigEditor.Create(ProjectDirectory(TargetPath(command)));
        Print(result.Diagnostics);
        if (result.Changed && !command.Has("quiet"))
        {
            _out.WriteLine($"Created {result.File}. Add the files to compile and bundle to it.");
        }

        return result.Success ? Ok : Failed;
    }

    private async Task<int> ShowEnginesAsync(CommandLine command, CancellationToken cancellationToken)
    {
        command.Allow("esbuild-version", "sass-version", "lightningcss-version", "esbuild-path", "sass-path", "lightningcss-path", "engine-cache");
        string path = TargetPath(command);
        string directory = ProjectDirectory(path);

        ProjectSettings settings = ProjectSettings.Load(directory);
        Print(settings.Diagnostics);
        if (settings.HasErrors)
        {
            return Failed;
        }

        // Only reports; nothing is downloaded.
        EngineResolverOptions options = EngineOptions(command, quiet: true);
        options.AllowDownload = false;
        var resolver = new EngineResolver(options);
        IReadOnlyCollection<EngineKind> required = ProjectProcessor.RequiredEngines(path);

        // Lightning CSS is listed only for a project that uses it, or when asked about.
        bool prefixes = required.Contains(EngineKind.LightningCss) || command.Has("lightningcss-version") || command.Has("lightningcss-path");
        bool failed = false;
        foreach (EngineKind kind in AllEngines.Where(k => k != EngineKind.LightningCss || prefixes))
        {
            string note = required.Contains(kind) ? string.Empty : "  (not used by this project)";
            try
            {
                EngineLocation engine = await resolver.ResolveAsync(kind, directory, command.Get(VersionOption(kind)), cancellationToken).ConfigureAwait(false);
                _out.WriteLine($"{Name(kind),-12} {engine.Version ?? "-",-10} {Describe(engine.Source),-12} {engine.Path}{note}");
            }
            catch (EngineResolutionException ex) when (!ex.NotPresent)
            {
                failed = true;
                PrintEngineError(ex);
            }
            catch (EngineResolutionException)
            {
                string version = command.Get(VersionOption(kind)) ?? settings.GetEngineVersion(kind) ?? EngineResolver.DefaultVersion(kind);
                _out.WriteLine($"{Name(kind),-12} {version,-10} {"not present",-12} downloaded when first needed{note}");
            }
        }

        _out.WriteLine("cache: " + resolver.CacheDirectory);
        return failed ? Failed : Ok;
    }

    private async Task<int> SeedEnginesAsync(CommandLine command, CancellationToken cancellationToken)
    {
        command.Allow("esbuild-version", "sass-version", "lightningcss-version", "engine-cache", "mirror", "arch", "tools", "allow-unlisted-engines", "quiet");
        string directory = ProjectDirectory(TargetPath(command));
        bool quiet = command.Has("quiet");

        ProjectSettings settings = ProjectSettings.Load(directory);
        Print(settings.Diagnostics);
        if (settings.HasErrors)
        {
            return Failed;
        }

        string[] platforms = Platforms(command.Get("arch"));
        string? tools = command.Get("tools") is string folder ? Path.GetFullPath(folder, CurrentDirectory) : null;
        var resolver = new EngineResolver(EngineOptions(command, quiet));
        bool failed = false;

        // Lightning CSS is only fetched for a project that uses it, or when its version is given.
        bool prefixes = command.Has("lightningcss-version") || ProjectProcessor.RequiredEngines(directory).Contains(EngineKind.LightningCss);
        foreach (EngineKind kind in AllEngines.Where(k => k != EngineKind.LightningCss || prefixes))
        {
            string version = command.Get(VersionOption(kind)) ?? settings.GetEngineVersion(kind) ?? EngineResolver.DefaultVersion(kind);
            foreach (string platform in platforms)
            {
                try
                {
                    EngineLocation engine = tools == null
                        ? await resolver.InstallAsync(kind, version, platform, cancellationToken).ConfigureAwait(false)
                        : await resolver.ExportAsync(kind, tools, version, platform, cancellationToken).ConfigureAwait(false);
                    if (!quiet)
                    {
                        _out.WriteLine($"{Name(kind),-12} {version,-10} {platform,-10} {(engine.Source == EngineSource.Download ? "downloaded" : "already present")}");
                    }
                }
                catch (EngineResolutionException ex)
                {
                    failed = true;
                    PrintEngineError(ex);
                }
            }
        }

        if (!quiet && tools != null)
        {
            _out.WriteLine("tools: " + tools);
        }
        else if (!quiet)
        {
            _out.WriteLine("cache: " + resolver.CacheDirectory);
            if (command.Has("engine-cache"))
            {
                _out.WriteLine($@"To use it on another machine, copy the folder to %LOCALAPPDATA%\WebCondenser\tools there, or point {EngineResolverOptions.CacheVariable} at it.");
            }
        }

        return failed ? Failed : Ok;
    }

    private static string Name(EngineKind kind) => EngineInfo.Of(kind).Name;

    private static string VersionOption(EngineKind kind) => Name(kind) + "-version";

    private static string Describe(EngineSource source)
    {
        switch (source)
        {
            case EngineSource.Explicit: return "given path";
            case EngineSource.NuGetPackage: return "package";
            case EngineSource.Embedded: return "built in";
            case EngineSource.Download: return "download";
            default: return "cache";
        }
    }

    private static string State(bool success, int written, bool upToDate, int unchanged, string done) =>
        !success ? "failed"
        : written > 0 ? done
        : upToDate ? "up to date"
        : unchanged > 0 ? "unchanged"
        : "skipped";

    private static string Count(int count, string noun) =>
        count.ToString(CultureInfo.InvariantCulture) + " " + noun + (count == 1 ? string.Empty : "s");

    private static string[] Platforms(string? arch)
    {
        switch (arch?.ToLowerInvariant())
        {
            case null: return new[] { EngineResolver.CurrentRuntimeIdentifier };
            case "x64": return new[] { "win-x64" };
            case "arm64": return new[] { "win-arm64" };
            case "all": return EngineResolver.SupportedRuntimeIdentifiers.ToArray();
            default: throw new UsageException($"'{arch}' is not a platform; use x64, arm64 or all.");
        }
    }

    private static string ProjectDirectory(string path) => Directory.Exists(path) ? path : Path.GetDirectoryName(path)!;

    private static string Relative(string directory, string file) => Path.GetRelativePath(directory, file).Replace('\\', '/');

    private string TargetPath(CommandLine command)
    {
        if (command.Paths.Count > 1)
        {
            throw new UsageException($"Only one path can be given; found '{command.Paths[0]}' and '{command.Paths[1]}'.");
        }

        string path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(command.Paths.Count == 1 ? command.Paths[0] : ".", CurrentDirectory));
        if (!Directory.Exists(path) && !File.Exists(path))
        {
            throw new UsageException($"'{path}' was not found.");
        }

        return path;
    }

    private EngineResolverOptions EngineOptions(CommandLine command, bool quiet)
    {
        EngineResolverOptions options = _environment();
        if (command.Get("engine-cache") is string cache)
        {
            options.CacheDirectory = Path.GetFullPath(cache, CurrentDirectory);
        }

        if (command.Get("mirror") is string mirror)
        {
            options.MirrorUrl = mirror;
        }

        if (command.Has("offline"))
        {
            options.AllowDownload = false;
        }

        if (command.Get("esbuild-path") is string esbuild)
        {
            options.ExplicitPaths[EngineKind.Esbuild] = Path.GetFullPath(esbuild, CurrentDirectory);
        }

        if (command.Get("sass-path") is string sass)
        {
            options.ExplicitPaths[EngineKind.Sass] = Path.GetFullPath(sass, CurrentDirectory);
        }

        if (command.Get("lightningcss-path") is string lightning)
        {
            options.ExplicitPaths[EngineKind.LightningCss] = Path.GetFullPath(lightning, CurrentDirectory);
        }

        if (command.Has("allow-unlisted-engines"))
        {
            options.ConfirmDownload = (_, _) => Task.FromResult(true);
        }
        else
        {
            options.ConfirmDownload ??= AskAsync;
        }

        if (!quiet)
        {
            options.Log = _out.WriteLine;
        }

        return options;
    }

    private Task<bool> AskAsync(EngineDownloadRequest request, CancellationToken cancellationToken)
    {
        if (_input == null)
        {
            _downloadDeclined = true;
            return Task.FromResult(false);
        }

        _out.WriteLine($"{Name(request.Kind)} {request.Version} is not a version this release has a hash for. Its npm registry signature is valid.");
        _out.Write($"Download it from {request.Url.Host}? [y/N] ");
        string answer = (_input.ReadLine() ?? string.Empty).Trim();
        bool yes = answer.Equals("y", StringComparison.OrdinalIgnoreCase) || answer.Equals("yes", StringComparison.OrdinalIgnoreCase);
        _downloadDeclined = !yes;
        return Task.FromResult(yes);
    }

    // What to do about a download nobody could approve; empty when that is not what happened.
    private string EngineHint => _downloadDeclined && _input == null
        ? $" Pass --allow-unlisted-engines or set {EngineResolverOptions.AllowUnlistedVariable}=1 to allow it."
        : string.Empty;

    private void PrintEngineError(EngineResolutionException ex) =>
        Print(new Diagnostic(DiagnosticSeverity.Error, ex.FileMismatch ? DiagnosticCodes.EngineChanged : DiagnosticCodes.EngineMissing, ex.Message + EngineHint));

    // A build's progress as lines on the console.
    private sealed class BuildHost : IBuildHost
    {
        private readonly App _app;
        private readonly string _directory;
        private readonly bool _quiet;
        private readonly bool _verbose;

        public BuildHost(App app, string directory, bool quiet, bool verbose)
        {
            _app = app;
            _directory = directory;
            _quiet = quiet;
            _verbose = verbose;
        }

        public int Written { get; private set; }

        public void Log(string message)
        {
            if (!_quiet)
            {
                _app._out.WriteLine(message);
            }
        }

        public void Report(Diagnostic diagnostic)
        {
            bool engine = diagnostic.Code == DiagnosticCodes.EngineMissing || diagnostic.Code == DiagnosticCodes.EngineChanged;
            _app.Print(engine && _app.EngineHint.Length > 0
                ? new Diagnostic(diagnostic.Severity, diagnostic.Code, diagnostic.Message + _app.EngineHint, diagnostic.File)
                : diagnostic);
        }

        public void EngineFound(EngineLocation engine)
        {
            if (_verbose && !_quiet)
            {
                _app._out.WriteLine($"{Name(engine.Kind)} {engine.Version ?? "(version not recorded)"} from {Describe(engine.Source)}: {engine.Path}");
            }
        }

        public Task<bool> ConfirmDownloadAsync(EngineDownloadRequest request, CancellationToken cancellationToken) =>
            _app.AskAsync(request, cancellationToken);

        public bool AllowOutput(string file) => true;

        public void Compiled(CompileResult result)
        {
            Written += result.WrittenFiles.Count;
            _app.Report(State(result.Success, result.WrittenFiles.Count, result.UpToDate, result.UnchangedFiles.Count, "compiled"), result.Entry.OutputFile, result.WrittenFiles, result.Diagnostics, _directory, _quiet, _verbose);
        }

        public void Bundled(BundleResult result)
        {
            Written += result.WrittenFiles.Count;
            _app.Report(State(result.Success, result.WrittenFiles.Count, result.UpToDate, result.UnchangedFiles.Count, "bundled"), result.Bundle.OutputFileName, result.WrittenFiles, result.Diagnostics, _directory, _quiet, _verbose);
        }
    }

    private void Report(string state, string output, IReadOnlyList<string> written, IReadOnlyList<Diagnostic> diagnostics, string directory, bool quiet, bool verbose)
    {
        if (!quiet)
        {
            _out.WriteLine($"  {state,-11} {output}");
            if (verbose)
            {
                foreach (string file in written)
                {
                    _out.WriteLine("              wrote " + Relative(directory, file));
                }
            }
        }

        Print(diagnostics);
    }

    private void Print(IEnumerable<Diagnostic> diagnostics)
    {
        foreach (Diagnostic diagnostic in diagnostics)
        {
            Print(diagnostic);
        }
    }

    // A message without a file names the tool as its origin, as compilers do.
    private void Print(Diagnostic diagnostic)
    {
        string line = string.IsNullOrEmpty(diagnostic.File) ? "webcondenser : " + diagnostic : diagnostic.ToString();
        if (diagnostic.Severity == DiagnosticSeverity.Info)
        {
            _out.WriteLine(line);
            return;
        }

        if (UseColor)
        {
            Console.ForegroundColor = diagnostic.Severity == DiagnosticSeverity.Error ? ConsoleColor.Red : ConsoleColor.Yellow;
        }

        _error.WriteLine(line);
        if (UseColor)
        {
            Console.ResetColor();
        }
    }
}

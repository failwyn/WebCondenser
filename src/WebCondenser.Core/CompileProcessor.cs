using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using WebCondenser.Internal;

namespace WebCondenser;

public sealed class CompileProcessorOptions
{
    // Full path to Dart Sass's dart.exe; sass.snapshot must sit beside it.
    public string? SassPath { get; set; }

    // Full path to esbuild; needed for script entries and for minified copies.
    public string? EsbuildPath { get; set; }

    // Full path to Lightning CSS; only needed for entries that set autoPrefix.
    public string? LightningCssPath { get; set; }

    // Target for scripts and minified copies when nothing more specific sets one.
    public string? DefaultTarget { get; set; }

    // Compile even when the output is newer than every file it depends on.
    public bool Force { get; set; }

    // Where intermediate files go. Defaults to the user's temp folder.
    public string? TempDirectory { get; set; }

    // Asked about an entry's output file before anything is written; false leaves the entry uncompiled.
    public Func<string, bool>? AllowOutput { get; set; }
}

// Compiles a Sass entry to CSS, or a script entry to JavaScript, and writes a minified copy when the entry asks for one.
public sealed class CompileProcessor
{
    // The "file" member of an embedded source map, which names the temporary output.
    private static readonly Regex TemporaryMapFile = new Regex(@"(%22file%22(?::|%3A)%22(?:(?!%22).)*?)\.tmp(%22)", RegexOptions.CultureInvariant);

    private readonly CompileProcessorOptions _options;
    private readonly BundleProcessor _minifier;

    public CompileProcessor(CompileProcessorOptions? options = null)
    {
        _options = options ?? new CompileProcessorOptions();
        _minifier = new BundleProcessor(new BundleProcessorOptions
        {
            EsbuildPath = _options.EsbuildPath,
            LightningCssPath = _options.LightningCssPath,
            DefaultTarget = _options.DefaultTarget,
            Force = _options.Force,
            TempDirectory = _options.TempDirectory,
            AllowOutput = _options.AllowOutput,
        });
    }

    public CompileResult Process(CompileEntry entry, CancellationToken cancellationToken = default)
    {
        if (entry == null)
        {
            throw new ArgumentNullException(nameof(entry));
        }

        var result = new CompileResult(entry);
        try
        {
            ProcessCore(entry, result, cancellationToken);
        }
        catch (Exception ex) when (FileProblem.Is(ex))
        {
            result.Add(new Diagnostic(DiagnosticSeverity.Error, DiagnosticCodes.WriteFailed, $"{entry.OutputFile}: {ex.Message}", entry.ConfigFile));
        }

        return result;
    }

    // The files a build of the entry writes; none for an entry that cannot be compiled here.
    internal static IReadOnlyList<string> GeneratedFiles(CompileEntry entry)
    {
        var files = new List<string>();
        if (!entry.IsSupported)
        {
            return files;
        }

        files.Add(entry.OutputPath);
        if (entry.MinifiesOutput)
        {
            var min = MinFile(entry);
            files.Add(min);
            if (entry.Minify.Gzip)
            {
                files.Add(min + ".gz");
            }
        }

        return files.Where(f => !string.Equals(f, entry.InputPath, PathUtil.PathComparison)).Distinct(PathUtil.PathComparer).ToList();
    }

    // Deletes an entry's generated files.
    public static IReadOnlyList<string> Clean(CompileEntry entry)
    {
        var deleted = new List<string>();
        foreach (var file in GeneratedFiles(entry))
        {
            if (!File.Exists(file))
            {
                continue;
            }

            File.SetAttributes(file, File.GetAttributes(file) & ~FileAttributes.ReadOnly);
            File.Delete(file);
            deleted.Add(file);
        }

        return deleted;
    }

    private static string MinFile(CompileEntry entry) => Bundle.GetMinFileName(entry.OutputPath);

    private void ProcessCore(CompileEntry entry, CompileResult result, CancellationToken cancellationToken)
    {
        if (!entry.IsSupported)
        {
            result.Add(Warning(entry, DiagnosticCodes.CompilerNotSupported, $"only .scss, .sass, .js, .jsx and .es6 files can be compiled; '{entry.InputFile}' was skipped."));
            return;
        }

        // An entry must not write over its own input.
        string[] written = entry.MinifiesOutput ? [entry.OutputPath, MinFile(entry)] : [entry.OutputPath];
        if (written.Contains(entry.InputPath, PathUtil.PathComparer))
        {
            result.Add(new Diagnostic(
                DiagnosticSeverity.Error,
                DiagnosticCodes.CompileEntryInvalid,
                $"'{entry.InputFile}' would be overwritten by its own output; give outputFile another name.",
                entry.ConfigFile));
            return;
        }

        if (_options.AllowOutput != null && !_options.AllowOutput(entry.OutputPath))
        {
            result.Add(OutputWriter.NotAllowed(entry.OutputFile, entry.OutputPath, entry.ConfigFile));
            return;
        }

        var input = entry.InputPath;
        if (!File.Exists(input))
        {
            result.Add(new Diagnostic(DiagnosticSeverity.Error, DiagnosticCodes.InputNotFound, $"Input file '{entry.InputFile}' was not found.", entry.ConfigFile));
            return;
        }

        if (entry.IsScript)
        {
            ProcessScript(entry, result, cancellationToken);
            return;
        }

        var options = SassOptions.FromEntry(entry, result.DiagnosticList);
        if (!_options.Force && IsUpToDate(entry, options))
        {
            result.UpToDate = true;
        }
        else if (!Compile(entry, options, result, cancellationToken))
        {
            return;
        }

        if (entry.MinifiesOutput)
        {
            Minify(entry, entry.Minify, result, cancellationToken);
        }
    }

    private void ProcessScript(CompileEntry entry, CompileResult result, CancellationToken cancellationToken)
    {
        // Most specific wins: the entry's options.target, then webcondenser.json, then the host's default.
        var target = entry.GetOption("target") ?? ProjectSettings.Load(entry.BaseDirectory).Target ?? _options.DefaultTarget ?? EsbuildSettings.DefaultTarget;
        if (!EsbuildSettings.IsValidTarget(target))
        {
            result.Add(Warning(entry, DiagnosticCodes.OptionNotSupported, $"'{target}' is not a valid target; '{EsbuildSettings.DefaultTarget}' was used."));
            target = EsbuildSettings.DefaultTarget;
        }

        if (!_options.Force && WrittenAfterSettings(entry) is DateTime written && File.GetLastWriteTimeUtc(entry.InputPath) < written)
        {
            result.UpToDate = true;
        }
        else if (!CompileScript(entry, target, result, cancellationToken))
        {
            return;
        }

        if (!entry.MinifiesOutput)
        {
            return;
        }

        // The copy is held to the script's target unless it names its own.
        var minify = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase) { ["target"] = target };
        foreach (var pair in entry.Minify.Values)
        {
            minify[pair.Key] = pair.Value;
        }

        Minify(entry, new MinifySettings(minify), result, cancellationToken);
    }

    private bool CompileScript(CompileEntry entry, string target, CompileResult result, CancellationToken cancellationToken)
    {
        var esbuild = _options.EsbuildPath;
        if (string.IsNullOrEmpty(esbuild) || !File.Exists(esbuild))
        {
            result.Add(new Diagnostic(
                DiagnosticSeverity.Error,
                DiagnosticCodes.EngineMissing,
                string.IsNullOrEmpty(esbuild) ? "esbuild is not available, so nothing was compiled." : $"esbuild was not found at '{esbuild}'.",
                entry.ConfigFile));
            return false;
        }

        var output = entry.OutputPath;
        var sourceMap = entry.SourceMap || (bool.TryParse(entry.GetOption("sourceMap"), out var asked) && asked);
        var temp = TempFile(output, sourceMap, ".js");
        try
        {
            if (!new EsbuildRunner(esbuild!).Transform(entry.InputPath, temp, target, sourceMap, entry.BaseDirectory, result.DiagnosticList, cancellationToken))
            {
                return false;
            }

            result.AddFile(output, OutputWriter.Write(output, OutputWriter.Encode(TextFile.Read(temp), entry.OutputUtf8Identifier), touchWhenUnchanged: true));
            return true;
        }
        finally
        {
            try
            {
                File.Delete(temp);
            }
            catch (Exception ex) when (FileProblem.Is(ex))
            {
            }
        }
    }

    // Beside the output when a source map is written, so the relative paths in the map are right.
    private string TempFile(string output, bool besideOutput, string extension)
    {
        if (besideOutput)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(output)!);
            return output + ".tmp";
        }

        var folder = Path.Combine(_options.TempDirectory ?? Path.GetTempPath(), "WebCondenser");
        Directory.CreateDirectory(folder);
        return Path.Combine(folder, Guid.NewGuid().ToString("N") + extension);
    }

    private bool Compile(CompileEntry entry, SassOptions options, CompileResult result, CancellationToken cancellationToken)
    {
        var dart = _options.SassPath;
        if (string.IsNullOrEmpty(dart) || !File.Exists(dart))
        {
            result.Add(new Diagnostic(
                DiagnosticSeverity.Error,
                DiagnosticCodes.EngineMissing,
                string.IsNullOrEmpty(dart) ? "Sass is not available, so nothing was compiled." : $"Sass was not found at '{dart}'.",
                entry.ConfigFile));
            return false;
        }

        var lightning = options.AutoPrefix == null ? null : _options.LightningCssPath;
        if (options.AutoPrefix != null && (string.IsNullOrEmpty(lightning) || !File.Exists(lightning)))
        {
            result.Add(new Diagnostic(
                DiagnosticSeverity.Error,
                DiagnosticCodes.EngineMissing,
                string.IsNullOrEmpty(lightning)
                    ? $"{entry.OutputFile}: Lightning CSS, which adds the vendor prefixes 'autoPrefix' asks for, is not available, so nothing was compiled."
                    : $"Lightning CSS was not found at '{lightning}'.",
                entry.ConfigFile));
            return false;
        }

        var output = entry.OutputPath;
        var outputDirectory = Path.GetDirectoryName(output)!;
        var temp = TempFile(output, options.SourceMap, ".css");
        var prefixed = temp + ".prefixed";
        try
        {
            var runner = new SassRunner(dart!);
            if (!runner.Compile(entry.InputPath, temp, options.ToArguments(), entry.BaseDirectory, result.DiagnosticList, cancellationToken))
            {
                return false;
            }

            string css;
            if (lightning == null)
            {
                css = TextFile.Read(temp);
                var map = options.SourceMap ? css.LastIndexOf("/*# sourceMappingURL=data:", StringComparison.Ordinal) : -1;
                var end = map < 0 ? -1 : css.IndexOf("*/", map, StringComparison.Ordinal);
                if (end >= 0)
                {
                    css = css.Substring(0, map) + TemporaryMapFile.Replace(css.Substring(map, end + 2 - map), "$1$2", 1);
                }
            }
            else
            {
                var prefixedCss = Prefix(lightning, temp, prefixed, output, options, result, cancellationToken);
                if (prefixedCss == null)
                {
                    return false;
                }

                css = prefixedCss;
            }

            if (options.RelativeUrls && output.EndsWith(".css", StringComparison.OrdinalIgnoreCase))
            {
                css = CssUrlRewriter.Apply(css, CssUrlRewriter.GetEdits(css, Path.GetDirectoryName(entry.InputPath)!, outputDirectory));
            }

            result.AddFile(output, OutputWriter.Write(output, OutputWriter.Encode(css, entry.OutputUtf8Identifier), touchWhenUnchanged: true));
            return true;
        }
        finally
        {
            foreach (var file in new[] { temp, prefixed, prefixed + ".map" })
            {
                try
                {
                    File.Delete(file);
                }
                catch (Exception ex) when (FileProblem.Is(ex))
                {
                }
            }
        }
    }

    // Adds the vendor prefixes to what Sass wrote, then puts back the comments and the way to the Sass files, which Lightning CSS drops.
    private static string? Prefix(string lightning, string temp, string prefixed, string output, SassOptions options, CompileResult result, CancellationToken cancellationToken)
    {
        var compiled = TextFile.Read(temp);
        SourceMap? origin = null;
        var link = compiled.LastIndexOf("/*# sourceMappingURL=data:", StringComparison.Ordinal);
        if (link >= 0)
        {
            try
            {
                origin = options.SourceMap ? SourceMap.Parse(SourceMapLink.DecodeDataUrl(compiled, link), Path.GetDirectoryName(output)!) : null;
            }
            catch (FormatException)
            {
                result.Add(Warning(result.Entry, DiagnosticCodes.EngineWarning, "the source map Sass wrote could not be read, so the prefixed stylesheet has none."));
            }

            // Lightning CSS gets the stylesheet without its map; the two maps are joined here instead.
            compiled = compiled.Substring(0, link);
            File.WriteAllText(temp, compiled, new UTF8Encoding(false));
        }

        var folder = Path.GetDirectoryName(temp)!;
        var runner = new LightningCssRunner(lightning);
        if (!runner.Prefix(Path.GetFileName(temp), Path.GetFileName(prefixed), options.AutoPrefix!, folder, output, result.DiagnosticList, cancellationToken))
        {
            return null;
        }

        var css = TextFile.Read(prefixed);
        var own = css.LastIndexOf("/*# sourceMappingURL=", StringComparison.Ordinal);
        if (own >= 0)
        {
            css = css.Substring(0, own).TrimEnd('\r', '\n') + "\n";
        }

        // Its map says where each rule came from, which is also where each comment belongs.
        var mapFile = prefixed + ".map";
        var step = File.Exists(mapFile) ? SourceMap.Parse(TextFile.Read(mapFile), folder) : new SourceMap();
        css = CssComments.Restore(css, CssComments.Find(compiled), step);
        if (origin == null)
        {
            return css;
        }

        var map = step.Through(origin);
        if (!options.EmbedSources)
        {
            map.Contents = null;
        }

        var json = map.ToJson(Path.GetDirectoryName(output)!, Path.GetFileName(output), null);
        return css + "/*# sourceMappingURL=data:application/json;charset=utf-8;base64," + Convert.ToBase64String(Encoding.UTF8.GetBytes(json)) + " */";
    }

    // The minified copy is an ordinary one-file bundle of the compiled output.
    private void Minify(CompileEntry entry, MinifySettings minify, CompileResult result, CancellationToken cancellationToken)
    {
        var bundle = new Bundle(entry.ConfigFile, entry.OutputFile, [entry.OutputFile], minify)
        {
            Utf8Identifier = entry.OutputUtf8Identifier,
        };

        // A warning in the settings file belongs to the project, not to each entry.
        var settings = ProjectSettings.Load(bundle.BaseDirectory);
        var minified = settings.HasErrors
            ? _minifier.Process(bundle, cancellationToken)
            : _minifier.Process(bundle, settings, cancellationToken);
        result.DiagnosticList.AddRange(minified.Diagnostics);
        foreach (var file in minified.WrittenFiles)
        {
            result.AddFile(file, true);
        }

        foreach (var file in minified.UnchangedFiles)
        {
            result.AddFile(file, false);
        }
    }

    private static bool IsUpToDate(CompileEntry entry, SassOptions options)
    {
        if (WrittenAfterSettings(entry) is not DateTime written)
        {
            return false;
        }

        var loadPaths = options.LoadPaths.Select(p => PathUtil.Resolve(entry.BaseDirectory, p));
        var files = SassDependencies.Resolve(entry.InputPath, loadPaths, out var complete);

        // A reference that could not be followed might hide a newer file.
        return complete && files.All(f => File.GetLastWriteTimeUtc(f) < written);
    }

    // When the output was written, or null when it is missing or older than a file that holds its settings.
    private static DateTime? WrittenAfterSettings(CompileEntry entry)
    {
        var output = entry.OutputPath;
        if (!File.Exists(output))
        {
            return null;
        }

        var written = File.GetLastWriteTimeUtc(output);
        var directory = entry.BaseDirectory;
        string[] settings =
        [
            entry.ConfigFile,
            Path.Combine(directory, CompileConfig.DefaultsFileName),
            Path.Combine(directory, ProjectSettings.FileName),
        ];
        return settings.Any(f => File.Exists(f) && File.GetLastWriteTimeUtc(f) >= written) ? null : written;
    }

    private static Diagnostic Warning(CompileEntry entry, string code, string message) =>
        new Diagnostic(DiagnosticSeverity.Warning, code, $"{entry.OutputFile}: {message}", entry.ConfigFile);
}

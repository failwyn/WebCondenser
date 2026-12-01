using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using WebCondenser.Internal;

namespace WebCondenser;

public sealed class BundleProcessorOptions
{
    // Full path to esbuild; only needed when minifying.
    public string? EsbuildPath { get; set; }

    // Full path to Lightning CSS; only needed for stylesheets that choose it as their minifier.
    public string? LightningCssPath { get; set; }

    // Target used when neither the bundle nor webcondenser.json sets one. Defaults to esnext.
    public string? DefaultTarget { get; set; }

    // Minify even when the outputs are newer than every input.
    public bool Force { get; set; }

    // Also report esbuild warnings, not only errors.
    public bool ReportEngineWarnings { get; set; }

    // Where intermediate files go. Defaults to the user's temp folder.
    public string? TempDirectory { get; set; }

    // Asked about a bundle's output file before anything is written; false leaves the bundle unmade.
    public Func<string, bool>? AllowOutput { get; set; }
}

public sealed class ConfigProcessResult
{
    internal ConfigProcessResult(IReadOnlyList<Diagnostic> configDiagnostics, IReadOnlyList<BundleResult> bundles)
    {
        ConfigDiagnostics = configDiagnostics;
        Bundles = bundles;
    }

    public IReadOnlyList<Diagnostic> ConfigDiagnostics { get; }

    public IReadOnlyList<BundleResult> Bundles { get; }

    public IEnumerable<Diagnostic> AllDiagnostics => ConfigDiagnostics.Concat(Bundles.SelectMany(b => b.Diagnostics));

    public bool Success => !AllDiagnostics.Any(d => d.Severity == DiagnosticSeverity.Error);
}

// Produces a bundle's outputs: the concatenated file, the minified file, its source map and gzip copy.
public sealed class BundleProcessor
{
    private const string CharsetRule = "@charset \"UTF-8\";";
    private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);
    private readonly BundleProcessorOptions _options;
    private readonly InputMemory _inputs;

    public BundleProcessor(BundleProcessorOptions? options = null)
    {
        _options = options ?? new BundleProcessorOptions();
        _inputs = new InputMemory(_options.TempDirectory);
    }

    // Processes every bundle of a project folder.
    public ConfigProcessResult ProcessProject(string projectDirectory, CancellationToken cancellationToken = default) =>
        Run(BundleConfig.LoadProject(projectDirectory), cancellationToken);

    // Processes the bundles of one specific config file.
    public ConfigProcessResult ProcessConfig(string configFile, CancellationToken cancellationToken = default) =>
        Run(BundleConfig.Load(configFile), cancellationToken);

    private ConfigProcessResult Run(BundleConfigResult config, CancellationToken cancellationToken)
    {
        var results = new List<BundleResult>();

        // A broken settings file stops the run.
        if (!config.Settings.HasErrors)
        {
            foreach (Bundle bundle in config.Bundles)
            {
                cancellationToken.ThrowIfCancellationRequested();
                results.Add(Process(bundle, config.Settings, cancellationToken));
            }
        }

        return new ConfigProcessResult(config.AllDiagnostics.ToList(), results);
    }

    public BundleResult Process(Bundle bundle, CancellationToken cancellationToken = default)
    {
        if (bundle == null)
        {
            throw new ArgumentNullException(nameof(bundle));
        }

        ProjectSettings settings = ProjectSettings.Load(bundle.BaseDirectory);
        if (settings.HasErrors)
        {
            var failed = new BundleResult(bundle);
            failed.DiagnosticList.AddRange(settings.Diagnostics);
            return failed;
        }

        BundleResult result = Process(bundle, settings, cancellationToken);
        result.DiagnosticList.InsertRange(0, settings.Diagnostics);
        return result;
    }

    internal BundleResult Process(Bundle bundle, ProjectSettings settings, CancellationToken cancellationToken)
    {
        var result = new BundleResult(bundle);
        try
        {
            ProcessCore(bundle, settings, result, cancellationToken);
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is FormatException)
        {
            result.Add(new Diagnostic(DiagnosticSeverity.Error, DiagnosticCodes.WriteFailed, $"{bundle.OutputFileName}: {ex.Message}", bundle.ConfigFile));
        }

        return result;
    }

    // The files a build of the bundle writes with these inputs; never one of the inputs.
    internal static IReadOnlyList<string> GeneratedFiles(Bundle bundle, IReadOnlyList<string> inputs)
    {
        var files = new List<string>();
        AssetKind kind = bundle.Kind;
        if (kind == AssetKind.Html)
        {
            return files;
        }

        bool minify = bundle.Minify.Enabled && kind != AssetKind.Unknown;
        string output = bundle.OutputFile;
        bool inPlace = inputs.Count == 1 && string.Equals(inputs[0], output, PathUtil.PathComparison);
        if (!inPlace && (!minify || !bundle.OutputIsMinFile))
        {
            files.Add(output);
        }

        if (minify)
        {
            files.Add(bundle.MinFile);
            if (bundle.SourceMap)
            {
                files.Add(bundle.MinFile + ".map");
            }
        }

        if (bundle.Minify.Gzip)
        {
            files.Add((minify ? bundle.MinFile : output) + ".gz");
        }

        return files.Where(f => !inputs.Contains(f, PathUtil.PathComparer)).Distinct(PathUtil.PathComparer).ToList();
    }

    // Deletes a bundle's generated files, never an input.
    public static IReadOnlyList<string> Clean(Bundle bundle) => Clean(bundle, null);

    internal static IReadOnlyList<string> Clean(Bundle bundle, ICollection<Diagnostic>? diagnostics)
    {
        var deleted = new List<string>();

        // Output of an entry that is skipped here could not be made again.
        if (bundle.Kind == AssetKind.Html)
        {
            return deleted;
        }

        var problems = new List<Diagnostic>();
        IReadOnlyList<string> inputs = InputResolver.Resolve(bundle, problems).Files;

        // Without the full input list, a file to delete could be a source.
        if (problems.Any(p => p.Severity == DiagnosticSeverity.Error))
        {
            foreach (Diagnostic problem in problems.Where(p => p.Severity == DiagnosticSeverity.Error))
            {
                diagnostics?.Add(problem);
            }

            return deleted;
        }

        foreach (string file in GeneratedFiles(bundle, inputs))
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

    private void ProcessCore(Bundle bundle, ProjectSettings settings, BundleResult result, CancellationToken cancellationToken)
    {
        AssetKind kind = bundle.Kind;
        if (kind == AssetKind.Html)
        {
            result.Add(Warning(bundle, DiagnosticCodes.HtmlNotSupported, "HTML bundling and minification are not supported; this entry was skipped."));
            return;
        }

        if (_options.AllowOutput != null && !_options.AllowOutput(bundle.OutputFile))
        {
            result.Add(OutputWriter.NotAllowed(bundle.OutputFileName, bundle.OutputFile, bundle.ConfigFile));
            return;
        }

        IReadOnlyList<string> inputs = InputResolver.Resolve(bundle, result.DiagnosticList).Files;

        // A pattern that cannot be read would leave files out of the bundle.
        if (!result.Success)
        {
            return;
        }

        if (inputs.Count == 0)
        {
            result.Add(Warning(bundle, DiagnosticCodes.NoInputs, "none of the input files exist; nothing was written."));
            return;
        }

        bool minify = bundle.Minify.Enabled;
        if (minify && kind == AssetKind.Unknown)
        {
            result.Add(Warning(bundle, DiagnosticCodes.OutputTypeNotSupported, "only .js and .css outputs can be minified; the files were concatenated only."));
            minify = false;
        }

        string outputFile = bundle.OutputFile;
        bool isBundle = inputs.Count > 1 || !string.Equals(inputs[0], outputFile, PathUtil.PathComparison);
        if (isBundle && (!minify || !bundle.OutputIsMinFile))
        {
            Write(outputFile, Encode(bundle, Concatenate(bundle, inputs)), result, touchWhenUnchanged: false);
        }

        if (minify)
        {
            Minify(bundle, inputs, settings, result, cancellationToken);
        }

        if (bundle.Minify.Gzip && result.Success)
        {
            Gzip(minify ? bundle.MinFile : outputFile, result);
        }
    }

    private static string Concatenate(Bundle bundle, IReadOnlyList<string> inputs)
    {
        bool adjust = bundle.Minify.AdjustRelativePaths;
        string outputDirectory = Path.GetDirectoryName(bundle.OutputFile)!;
        var sb = new StringBuilder();
        foreach (string input in inputs)
        {
            string content = ReadText(input);
            if (adjust && input.EndsWith(".css", StringComparison.OrdinalIgnoreCase))
            {
                content = CssUrlRewriter.Apply(content, CssUrlRewriter.GetEdits(content, Path.GetDirectoryName(input)!, outputDirectory));
            }

            if (sb.Length > 0)
            {
                sb.AppendLine();
            }

            sb.Append(content);
        }

        return sb.ToString();
    }

    private void Minify(Bundle bundle, IReadOnlyList<string> inputs, ProjectSettings settings, BundleResult result, CancellationToken cancellationToken)
    {
        string minFile = bundle.MinFile;
        string mapFile = minFile + ".map";

        if (!_options.Force && IsUpToDate(bundle, settings, inputs, minFile, mapFile) && _inputs.Matches(minFile, inputs))
        {
            result.UpToDate = true;
            return;
        }

        bool lightning = CssMinifier.UsesLightningCss(bundle, settings, result.DiagnosticList);
        string? engine = lightning ? _options.LightningCssPath : _options.EsbuildPath;
        if (string.IsNullOrEmpty(engine) || !File.Exists(engine))
        {
            string name = lightning ? "Lightning CSS" : "esbuild";
            result.Add(new Diagnostic(
                DiagnosticSeverity.Error,
                DiagnosticCodes.EngineMissing,
                string.IsNullOrEmpty(engine) ? $"{name} is not available, so nothing was minified." : $"{name} was not found at '{engine}'.",
                bundle.ConfigFile));
            return;
        }

        // Most specific wins: the bundle's minify.target, then webcondenser.json, then the host's default.
        EsbuildSettings esbuildSettings = EsbuildSettings.FromBundle(bundle, settings.Target ?? _options.DefaultTarget, result.DiagnosticList);
        string temp = Path.Combine(_options.TempDirectory ?? Path.GetTempPath(), "WebCondenser", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            var runner = new EsbuildRunner(lightning ? string.Empty : engine!);
            EngineRunResult run = lightning
                ? new LightningCssRunner(engine!).Minify(
                    inputs,
                    temp,
                    CssMinifier.ToBrowsers(esbuildSettings.Target),
                    esbuildSettings.MinifyWhitespace,
                    esbuildSettings.KeepLegalComments,
                    bundle.SourceMap,
                    cancellationToken)
                : runner.Minify(
                    inputs,
                    bundle.BaseDirectory,
                    temp,
                    esbuildSettings,
                    bundle.Kind == AssetKind.Css,
                    bundle.SourceMap,
                    _options.ReportEngineWarnings,
                    cancellationToken);

            result.DiagnosticList.AddRange(run.Diagnostics);
            if (!run.Success)
            {
                // On errors the previous output is kept.
                if (bundle.IgnoreAllErrors)
                {
                    result.Add(Warning(bundle, DiagnosticCodes.ErrorsNotIgnored, "'ignoreAllErrors' is not supported; the errors above must be fixed before this bundle can be minified."));
                }

                return;
            }

            // A target below the scripts' own syntax would put esbuild's helpers in the global scope.
            if (bundle.Kind == AssetKind.JavaScript && esbuildSettings.Target != EsbuildSettings.DefaultTarget)
            {
                List<Diagnostic> lowered = runner.FindInjectedHelpers(inputs, bundle.BaseDirectory, Path.Combine(temp, "probe"), esbuildSettings.Target, cancellationToken);
                if (lowered.Count > 0)
                {
                    result.DiagnosticList.AddRange(lowered);
                    return;
                }
            }

            string content = Join(bundle, inputs, run.Parts, minFile, out SourceMap? map);
            Write(minFile, Encode(bundle, content), result, touchWhenUnchanged: true);
            _inputs.Remember(minFile, inputs);
            if (map != null)
            {
                string json = map.ToJson(Path.GetDirectoryName(mapFile)!, Path.GetFileName(minFile), bundle.SourceMapRootPath);
                Write(mapFile, Utf8.GetBytes(json), result, touchWhenUnchanged: false);
            }
        }
        finally
        {
            try
            {
                Directory.Delete(temp, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    // Joins the minified parts in config order and merges their source maps.
    private static string Join(Bundle bundle, IReadOnlyList<string> inputs, List<string> parts, string minFile, out SourceMap? merged)
    {
        bool css = bundle.Kind == AssetKind.Css;
        bool adjust = css && bundle.Minify.AdjustRelativePaths;
        string outputDirectory = Path.GetDirectoryName(bundle.OutputFile)!;
        merged = bundle.SourceMap ? new SourceMap() : null;
        var sb = new StringBuilder();
        bool charset = false;

        for (int i = 0; i < parts.Count; i++)
        {
            string text = File.ReadAllText(parts[i], Utf8);
            SourceMap? map = merged == null
                ? null
                : SourceMap.Parse(File.ReadAllText(parts[i] + ".map", Utf8), Path.GetDirectoryName(parts[i])!);

            if (css && text.StartsWith(CharsetRule, StringComparison.Ordinal))
            {
                // @charset must come first, so it is re-added once below.
                charset = true;
                if (text.Length > CharsetRule.Length && text[CharsetRule.Length] == '\n')
                {
                    text = text.Substring(CharsetRule.Length + 1);
                    map?.RemoveFirstLine();
                }
                else
                {
                    text = text.Substring(CharsetRule.Length);
                    map?.ApplyEdit(0, 0, CharsetRule.Length, 0);
                }
            }

            if (adjust)
            {
                List<TextEdit> edits = CssUrlRewriter.GetEdits(text, Path.GetDirectoryName(inputs[i])!, outputDirectory);
                if (edits.Count > 0)
                {
                    if (map != null)
                    {
                        ApplyEditsToMap(text, edits, map);
                    }

                    text = CssUrlRewriter.Apply(text, edits);
                }
            }

            if (text.Length > 0 && text[text.Length - 1] != '\n')
            {
                text += "\n";
            }

            sb.Append(text);
            merged?.Append(map!, CountLines(text));
        }

        string content = sb.ToString().TrimEnd();
        if (charset)
        {
            content = CharsetRule + "\n" + content;
            merged?.Lines.Insert(0, new List<Segment>());
        }

        if (merged != null)
        {
            while (merged.Lines.Count > 1 && merged.Lines[merged.Lines.Count - 1].Count == 0)
            {
                merged.Lines.RemoveAt(merged.Lines.Count - 1);
            }

            string url = PathUtil.EscapeUrlPath(Path.GetFileName(minFile) + ".map");
            content += css ? "\n/*# sourceMappingURL=" + url + " */" : "\n//# sourceMappingURL=" + url;
        }

        return content;
    }

    private static void ApplyEditsToMap(string text, List<TextEdit> edits, SourceMap map)
    {
        var lineStarts = new List<int> { 0 };
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] == '\n')
            {
                lineStarts.Add(i + 1);
            }
        }

        // Right to left, so earlier columns stay valid.
        for (int i = edits.Count - 1; i >= 0; i--)
        {
            TextEdit edit = edits[i];
            int line = lineStarts.BinarySearch(edit.Start);
            if (line < 0)
            {
                line = ~line - 1;
            }

            map.ApplyEdit(line, edit.Start - lineStarts[line], edit.Length, edit.NewText.Length);
        }
    }

    private static int CountLines(string text)
    {
        int count = 0;
        foreach (char c in text)
        {
            if (c == '\n')
            {
                count++;
            }
        }

        return count;
    }

    private static bool IsUpToDate(Bundle bundle, ProjectSettings settings, IReadOnlyList<string> inputs, string minFile, string mapFile)
    {
        if (!File.Exists(minFile) || (bundle.SourceMap && !File.Exists(mapFile)))
        {
            return false;
        }

        DateTime output = File.GetLastWriteTimeUtc(minFile);
        if (File.Exists(bundle.ConfigFile) && File.GetLastWriteTimeUtc(bundle.ConfigFile) >= output)
        {
            return false;
        }

        // A changed pin or target also forces a rebuild.
        if (settings.File != null && File.Exists(settings.File) && File.GetLastWriteTimeUtc(settings.File) >= output)
        {
            return false;
        }

        return inputs.All(input => File.GetLastWriteTimeUtc(input) < output);
    }

    private static void Gzip(string source, BundleResult result)
    {
        if (!File.Exists(source))
        {
            return;
        }

        string target = source + ".gz";
        bool sourceChanged = result.WrittenFiles.Contains(source, PathUtil.PathComparer);
        if (!sourceChanged && File.Exists(target) && File.GetLastWriteTimeUtc(target) >= File.GetLastWriteTimeUtc(source))
        {
            return;
        }

        byte[] content = File.ReadAllBytes(source);

        // Runtimes compress to different bytes, so the copy is compared by what it holds.
        if (File.Exists(target) && Holds(target, content))
        {
            File.SetLastWriteTimeUtc(target, DateTime.UtcNow);
            result.AddFile(target, false);
            return;
        }

        using var buffer = new MemoryStream();
        using (var gzip = new GZipStream(buffer, CompressionLevel.Optimal, leaveOpen: true))
        {
            gzip.Write(content, 0, content.Length);
        }

        Write(target, buffer.ToArray(), result, touchWhenUnchanged: true);
    }

    private static bool Holds(string gzipFile, byte[] content)
    {
        try
        {
            using var gzip = new GZipStream(File.OpenRead(gzipFile), CompressionMode.Decompress);
            var buffer = new byte[81920];
            int position = 0;
            int read;
            while ((read = gzip.Read(buffer, 0, buffer.Length)) > 0)
            {
                if (position + read > content.Length)
                {
                    return false;
                }

                for (int i = 0; i < read; i++)
                {
                    if (buffer[i] != content[position + i])
                    {
                        return false;
                    }
                }

                position += read;
            }

            return position == content.Length;
        }
        catch (Exception ex) when (ex is InvalidDataException || ex is IOException)
        {
            return false;
        }
    }

    private static void Write(string file, byte[] content, BundleResult result, bool touchWhenUnchanged) =>
        result.AddFile(file, OutputWriter.Write(file, content, touchWhenUnchanged));

    private static byte[] Encode(Bundle bundle, string text) => OutputWriter.Encode(text, bundle.Utf8Identifier);

    private static string ReadText(string file)
    {
        using var reader = new StreamReader(file, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    private static Diagnostic Warning(Bundle bundle, string code, string message) =>
        new Diagnostic(DiagnosticSeverity.Warning, code, $"{bundle.OutputFileName}: {message}", bundle.ConfigFile);
}

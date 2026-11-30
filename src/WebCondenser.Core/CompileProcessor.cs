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

    // Full path to esbuild; only needed for entries that are also minified.
    public string? EsbuildPath { get; set; }

    // Full path to Lightning CSS; only needed for entries that set autoPrefix.
    public string? LightningCssPath { get; set; }

    // Target for the minified copy when nothing more specific sets one.
    public string? DefaultTarget { get; set; }

    // Compile even when the output is newer than every file it depends on.
    public bool Force { get; set; }

    // Where intermediate files go. Defaults to the user's temp folder.
    public string? TempDirectory { get; set; }
}

// Compiles a Sass entry to CSS and, when the entry asks for it, writes a minified copy.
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
            DefaultTarget = _options.DefaultTarget,
            Force = _options.Force,
            TempDirectory = _options.TempDirectory,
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
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
        {
            result.Add(new Diagnostic(DiagnosticSeverity.Error, DiagnosticCodes.WriteFailed, $"{entry.OutputFile}: {ex.Message}", entry.ConfigFile));
        }

        return result;
    }

    // Deletes an entry's generated files.
    public static IReadOnlyList<string> Clean(CompileEntry entry)
    {
        var deleted = new List<string>();

        // Output of an entry that cannot be compiled here could not be made again.
        if (!entry.IsSass)
        {
            return deleted;
        }

        string min = MinFile(entry);
        foreach (string file in new[] { entry.OutputPath, min, min + ".map", min + ".gz" }.Distinct(PathUtil.PathComparer))
        {
            if (!File.Exists(file) || string.Equals(file, entry.InputPath, PathUtil.PathComparison))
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
        if (!entry.IsSass)
        {
            result.Add(Warning(entry, DiagnosticCodes.CompilerNotSupported, $"only .scss and .sass files can be compiled; '{entry.InputFile}' was skipped."));
            return;
        }

        string input = entry.InputPath;
        if (!File.Exists(input))
        {
            result.Add(new Diagnostic(DiagnosticSeverity.Error, DiagnosticCodes.InputNotFound, $"Input file '{entry.InputFile}' was not found.", entry.ConfigFile));
            return;
        }

        SassOptions options = SassOptions.FromEntry(entry, result.DiagnosticList);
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
            Minify(entry, result, cancellationToken);
        }
    }

    private bool Compile(CompileEntry entry, SassOptions options, CompileResult result, CancellationToken cancellationToken)
    {
        string? dart = _options.SassPath;
        if (string.IsNullOrEmpty(dart) || !File.Exists(dart))
        {
            result.Add(new Diagnostic(
                DiagnosticSeverity.Error,
                DiagnosticCodes.EngineMissing,
                string.IsNullOrEmpty(dart) ? "Sass is not available, so nothing was compiled." : $"Sass was not found at '{dart}'.",
                entry.ConfigFile));
            return false;
        }

        string? lightning = options.AutoPrefix == null ? null : _options.LightningCssPath;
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

        string output = entry.OutputPath;
        string outputDirectory = Path.GetDirectoryName(output)!;

        // Beside the output, so the relative paths in the source map are right.
        string temp;
        if (options.SourceMap)
        {
            Directory.CreateDirectory(outputDirectory);
            temp = output + ".tmp";
        }
        else
        {
            string folder = Path.Combine(_options.TempDirectory ?? Path.GetTempPath(), "WebCondenser");
            Directory.CreateDirectory(folder);
            temp = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".css");
        }

        string prefixed = temp + ".prefixed";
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
                css = ReadText(temp);
                int map = options.SourceMap ? css.LastIndexOf("/*# sourceMappingURL=data:", StringComparison.Ordinal) : -1;
                int end = map < 0 ? -1 : css.IndexOf("*/", map, StringComparison.Ordinal);
                if (end >= 0)
                {
                    css = css.Substring(0, map) + TemporaryMapFile.Replace(css.Substring(map, end + 2 - map), "$1$2", 1);
                }
            }
            else
            {
                string? prefixedCss = Prefix(lightning, temp, prefixed, output, options, result, cancellationToken);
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
            foreach (string file in new[] { temp, prefixed, prefixed + ".map" })
            {
                try
                {
                    File.Delete(file);
                }
                catch (IOException)
                {
                }
                catch (UnauthorizedAccessException)
                {
                }
            }
        }
    }

    // Adds the vendor prefixes to what Sass wrote, then puts back the comments and the way to the Sass files, which Lightning CSS drops.
    private static string? Prefix(string lightning, string temp, string prefixed, string output, SassOptions options, CompileResult result, CancellationToken cancellationToken)
    {
        string compiled = ReadText(temp);
        SourceMap? origin = null;
        int link = compiled.LastIndexOf("/*# sourceMappingURL=data:", StringComparison.Ordinal);
        if (link >= 0)
        {
            try
            {
                origin = options.SourceMap ? SourceMap.Parse(DecodeDataUrl(compiled, link), Path.GetDirectoryName(output)!) : null;
            }
            catch (FormatException)
            {
                result.Add(Warning(result.Entry, DiagnosticCodes.EngineWarning, "the source map Sass wrote could not be read, so the prefixed stylesheet has none."));
            }

            // Lightning CSS gets the stylesheet without its map; the two maps are joined here instead.
            compiled = compiled.Substring(0, link);
            File.WriteAllText(temp, compiled, new UTF8Encoding(false));
        }

        string folder = Path.GetDirectoryName(temp)!;
        var runner = new LightningCssRunner(lightning);
        if (!runner.Prefix(Path.GetFileName(temp), Path.GetFileName(prefixed), options.AutoPrefix!, folder, output, result.DiagnosticList, cancellationToken))
        {
            return null;
        }

        string css = ReadText(prefixed);
        int own = css.LastIndexOf("/*# sourceMappingURL=", StringComparison.Ordinal);
        if (own >= 0)
        {
            css = css.Substring(0, own).TrimEnd('\r', '\n') + "\n";
        }

        // Its map says where each rule came from, which is also where each comment belongs.
        string mapFile = prefixed + ".map";
        SourceMap step = File.Exists(mapFile) ? SourceMap.Parse(ReadText(mapFile), folder) : new SourceMap();
        css = CssComments.Restore(css, CssComments.Find(compiled), step);
        if (origin == null)
        {
            return css;
        }

        SourceMap map = step.Through(origin);
        if (!options.EmbedSources)
        {
            map.Contents = null;
        }

        string json = map.ToJson(Path.GetDirectoryName(output)!, Path.GetFileName(output), null);
        return css + "/*# sourceMappingURL=data:application/json;charset=utf-8;base64," + Convert.ToBase64String(Encoding.UTF8.GetBytes(json)) + " */";
    }

    // The JSON of a source map embedded as a data URL, starting at its comment.
    private static string DecodeDataUrl(string css, int link)
    {
        int comma = css.IndexOf(',', link);
        int end = comma < 0 ? -1 : css.IndexOf("*/", comma, StringComparison.Ordinal);
        if (end < 0)
        {
            throw new FormatException("The embedded source map is not complete.");
        }

        string payload = css.Substring(comma + 1, end - comma - 1).Trim();
        if (css.IndexOf(";base64", link, comma - link, StringComparison.OrdinalIgnoreCase) >= 0)
        {
            return Encoding.UTF8.GetString(Convert.FromBase64String(payload));
        }

        var bytes = new MemoryStream(payload.Length);
        for (int i = 0; i < payload.Length; i++)
        {
            char c = payload[i];
            if (c == '%' && i + 2 < payload.Length && Uri.IsHexDigit(payload[i + 1]) && Uri.IsHexDigit(payload[i + 2]))
            {
                bytes.WriteByte((byte)((Uri.FromHex(payload[i + 1]) << 4) | Uri.FromHex(payload[i + 2])));
                i += 2;
            }
            else
            {
                byte[] plain = Encoding.UTF8.GetBytes(c.ToString());
                bytes.Write(plain, 0, plain.Length);
            }
        }

        return Encoding.UTF8.GetString(bytes.ToArray());
    }

    // The minified copy is an ordinary one-file bundle of the compiled stylesheet.
    private void Minify(CompileEntry entry, CompileResult result, CancellationToken cancellationToken)
    {
        var bundle = new Bundle(entry.ConfigFile, entry.OutputFile, new[] { entry.OutputFile }, entry.Minify)
        {
            Utf8Identifier = entry.OutputUtf8Identifier,
        };

        BundleResult minified = _minifier.Process(bundle, cancellationToken);
        result.DiagnosticList.AddRange(minified.Diagnostics);
        foreach (string file in minified.WrittenFiles)
        {
            result.AddFile(file, true);
        }

        foreach (string file in minified.UnchangedFiles)
        {
            result.AddFile(file, false);
        }
    }

    private static bool IsUpToDate(CompileEntry entry, SassOptions options)
    {
        string output = entry.OutputPath;
        if (!File.Exists(output))
        {
            return false;
        }

        DateTime written = File.GetLastWriteTimeUtc(output);
        string directory = entry.BaseDirectory;
        string[] settings =
        {
            entry.ConfigFile,
            Path.Combine(directory, CompileConfig.DefaultsFileName),
            Path.Combine(directory, ProjectSettings.FileName),
        };
        if (settings.Any(f => File.Exists(f) && File.GetLastWriteTimeUtc(f) >= written))
        {
            return false;
        }

        IEnumerable<string> loadPaths = options.LoadPaths.Select(p => PathUtil.Resolve(directory, p));
        HashSet<string> files = SassDependencies.Resolve(entry.InputPath, loadPaths, out bool complete);

        // A reference that could not be followed might hide a newer file.
        return complete && files.All(f => File.GetLastWriteTimeUtc(f) < written);
    }

    private static string ReadText(string file)
    {
        using var reader = new StreamReader(file, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    private static Diagnostic Warning(CompileEntry entry, string code, string message) =>
        new Diagnostic(DiagnosticSeverity.Warning, code, $"{entry.OutputFile}: {message}", entry.ConfigFile);
}

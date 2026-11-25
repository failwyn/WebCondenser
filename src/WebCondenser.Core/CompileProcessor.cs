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

        try
        {
            var runner = new SassRunner(dart!);
            if (!runner.Compile(entry.InputPath, temp, options.ToArguments(), entry.BaseDirectory, result.DiagnosticList, cancellationToken))
            {
                return false;
            }

            string css = ReadText(temp);
            int map = options.SourceMap ? css.LastIndexOf("/*# sourceMappingURL=data:", StringComparison.Ordinal) : -1;
            int end = map < 0 ? -1 : css.IndexOf("*/", map, StringComparison.Ordinal);
            if (end >= 0)
            {
                css = css.Substring(0, map) + TemporaryMapFile.Replace(css.Substring(map, end + 2 - map), "$1$2", 1);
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
            try
            {
                File.Delete(temp);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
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

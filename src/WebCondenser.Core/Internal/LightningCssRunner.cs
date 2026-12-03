using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace WebCondenser.Internal;

// Runs Lightning CSS to add the vendor prefixes a browser list needs.
internal sealed class LightningCssRunner : IMinifier
{
    // "Unexpected token Semicolon at \\?\C:\folder\site.css:1:15"; the line is counted from zero.
    private static readonly Regex Problem = new Regex(@"^(.+) at .+:(\d+):(\d+)\s*$", RegexOptions.CultureInvariant);

    private readonly string _executable;

    public LightningCssRunner(string executable)
    {
        _executable = executable;
    }

    // Writes the prefixed stylesheet and, beside it, its map as <output>.map. File names are relative to the working folder.
    public bool Prefix(
        string input,
        string output,
        string browsers,
        string workingDirectory,
        string reportedFile,
        List<Diagnostic> diagnostics,
        CancellationToken cancellationToken)
    {
        // Without recovery the program stops at the first rule it does not know.
        var arguments = "--targets " + ProcessRunner.Quote(browsers) + " --error-recovery --sourcemap "
            + ProcessRunner.Quote(input) + " -o " + ProcessRunner.Quote(output);

        ProcessResult process;
        try
        {
            process = ProcessRunner.Run(_executable, arguments, workingDirectory, cancellationToken);
        }
        catch (Exception ex) when (ProcessRunner.IsStartFailure(ex))
        {
            diagnostics.Add(new Diagnostic(DiagnosticSeverity.Error, DiagnosticCodes.EngineFailed, $"Could not run Lightning CSS ({_executable}): {ex.Message}", reportedFile));
            return false;
        }

        var lines = process.Error.Replace("\r\n", "\n").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToArray();
        if (process.ExitCode != 0 || !File.Exists(Path.Combine(workingDirectory, output)))
        {
            var detail = lines.Length > 0 ? string.Join(" ", lines.Take(2)) : $"Lightning CSS exited with code {process.ExitCode}.";
            diagnostics.Add(new Diagnostic(DiagnosticSeverity.Error, DiagnosticCodes.EngineError, $"Vendor prefixes could not be added for '{browsers}': {detail}", reportedFile));
            return false;
        }

        foreach (var line in lines)
        {
            diagnostics.Add(new Diagnostic(DiagnosticSeverity.Warning, DiagnosticCodes.EngineWarning, Describe(line), reportedFile));
        }

        return true;
    }

    // Minifies each stylesheet on its own into <directory>\p<index>.css, with its map beside it when asked, as the esbuild runner does.
    public EngineRunResult Minify(MinifyRequest request, CancellationToken cancellationToken)
    {
        var inputs = request.Inputs;
        var directory = request.OutputDirectory;
        var browsers = CssMinifier.ToBrowsers(request.Settings.Target);
        var minifyWhitespace = request.Settings.MinifyWhitespace;
        var keepBanners = request.Settings.KeepLegalComments;
        var sourceMap = request.SourceMap;
        var result = new EngineRunResult { Success = true };
        var utf8 = new UTF8Encoding(false);
        for (var i = 0; i < inputs.Count; i++)
        {
            var input = inputs[i];
            var source = "in" + i.ToString(CultureInfo.InvariantCulture) + ".css";
            var part = "p" + i.ToString(CultureInfo.InvariantCulture) + ".css";
            result.Parts.Add(Path.Combine(directory, part));

            // The map the stylesheet came with is joined on below; Lightning CSS only sees the styles.
            var original = SourceMapLink.Strip(TextFile.Read(input), Path.GetDirectoryName(input)!, sourceMap, out var origin);
            File.WriteAllText(Path.Combine(directory, source), original, utf8);

            var arguments = (minifyWhitespace ? "--minify " : string.Empty) + "--error-recovery --sourcemap "
                + (browsers == null ? string.Empty : "--targets " + ProcessRunner.Quote(browsers) + " ")
                + source + " -o " + part;
            ProcessResult process;
            try
            {
                process = ProcessRunner.Run(_executable, arguments, directory, cancellationToken);
            }
            catch (Exception ex) when (ProcessRunner.IsStartFailure(ex))
            {
                result.Success = false;
                result.Diagnostics.Add(new Diagnostic(DiagnosticSeverity.Error, DiagnosticCodes.EngineFailed, $"Could not run Lightning CSS ({_executable}): {ex.Message}"));
                return result;
            }

            var lines = process.Error.Replace("\r\n", "\n").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToArray();
            if (process.ExitCode != 0 || !File.Exists(result.Parts[i]))
            {
                var detail = lines.Length > 0 ? string.Join(" ", lines.Take(2)) : $"Lightning CSS exited with code {process.ExitCode}.";
                result.Success = false;
                result.Diagnostics.Add(new Diagnostic(DiagnosticSeverity.Error, DiagnosticCodes.EngineError, "Lightning CSS could not minify this file: " + detail, input));
                continue;
            }

            foreach (var line in lines)
            {
                var match = Problem.Match(line);
                var placed = int.TryParse(match.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var zeroBased);
                int.TryParse(match.Groups[3].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var column);
                result.Diagnostics.Add(new Diagnostic(
                    DiagnosticSeverity.Warning,
                    DiagnosticCodes.EngineWarning,
                    "Lightning CSS: " + (match.Success ? match.Groups[1].Value : line) + ". What it cannot read may be left out.",
                    input,
                    placed ? zeroBased + 1 : 0,
                    placed ? column : 0));
            }

            var css = SourceMapLink.Strip(TextFile.Read(result.Parts[i]), directory, read: false, out _).TrimEnd('\r', '\n');
            var step = SourceMap.Parse(TextFile.Read(result.Parts[i] + ".map"), directory);

            // Lightning CSS keeps only a banner that opens the file; all of them are put at the top instead.
            if (css.StartsWith("/*!", StringComparison.Ordinal) && css.IndexOf("*/", StringComparison.Ordinal) is int close && close > 0)
            {
                var end = close + 2;
                var ownLine = end < css.Length && css[end] == '\n';
                var removed = css.Substring(0, end).Count(c => c == '\n') + (ownLine ? 1 : 0);
                if (!ownLine)
                {
                    step.ApplyEdit(removed, 0, end - (css.LastIndexOf('\n', end - 1) + 1), 0);
                }

                css = css.Substring(ownLine ? end + 1 : end);
                for (var n = 0; n < removed; n++)
                {
                    step.RemoveFirstLine();
                }
            }

            if (keepBanners)
            {
                var banners = string.Concat(CssComments.Find(original)
                    .Select(c => c.Text.Replace("\r\n", "\n"))
                    .Where(t => t.StartsWith("/*!", StringComparison.Ordinal))
                    .Distinct()
                    .Select(t => t + "\n"));
                css = banners + css;
                step.InsertEmptyLines(0, banners.Count(c => c == '\n'));
            }

            File.WriteAllText(result.Parts[i], css, utf8);
            if (sourceMap)
            {
                var map = origin == null ? step : step.Through(origin);
                if (origin == null)
                {
                    map.PointAt(input);
                }

                map.Contents = null;
                File.WriteAllText(result.Parts[i] + ".map", map.ToJson(directory, part, null), utf8);
            }
        }

        return result;
    }

    // The message with its place in the compiled stylesheet, in ordinary line numbers.
    internal static string Describe(string line)
    {
        var match = Problem.Match(line);
        return match.Success && int.TryParse(match.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var zeroBased)
            ? $"Lightning CSS: {match.Groups[1].Value} (line {(zeroBased + 1).ToString(CultureInfo.InvariantCulture)}, column {match.Groups[3].Value} of the compiled stylesheet). What it cannot read may be left out."
            : "Lightning CSS: " + line;
    }
}

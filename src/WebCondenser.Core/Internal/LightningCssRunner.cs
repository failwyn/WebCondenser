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
internal sealed class LightningCssRunner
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
        string arguments = "--targets " + ProcessRunner.Quote(browsers) + " --error-recovery --sourcemap "
            + ProcessRunner.Quote(input) + " -o " + ProcessRunner.Quote(output);

        ProcessResult process;
        try
        {
            process = ProcessRunner.Run(_executable, arguments, workingDirectory, cancellationToken);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception || ex is InvalidOperationException || ex is IOException)
        {
            diagnostics.Add(new Diagnostic(DiagnosticSeverity.Error, DiagnosticCodes.EngineFailed, $"Could not run Lightning CSS ({_executable}): {ex.Message}", reportedFile));
            return false;
        }

        string[] lines = process.Error.Replace("\r\n", "\n").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToArray();
        if (process.ExitCode != 0 || !File.Exists(Path.Combine(workingDirectory, output)))
        {
            string detail = lines.Length > 0 ? string.Join(" ", lines.Take(2)) : $"Lightning CSS exited with code {process.ExitCode}.";
            diagnostics.Add(new Diagnostic(DiagnosticSeverity.Error, DiagnosticCodes.EngineError, $"Vendor prefixes could not be added for '{browsers}': {detail}", reportedFile));
            return false;
        }

        foreach (string line in lines)
        {
            diagnostics.Add(new Diagnostic(DiagnosticSeverity.Warning, DiagnosticCodes.EngineWarning, Describe(line), reportedFile));
        }

        return true;
    }

    // Minifies each stylesheet on its own into <directory>\p<index>.css, with its map beside it when asked, as the esbuild runner does.
    public EngineRunResult Minify(
        IReadOnlyList<string> inputs,
        string directory,
        string? browsers,
        bool minifyWhitespace,
        bool keepBanners,
        bool sourceMap,
        CancellationToken cancellationToken)
    {
        var result = new EngineRunResult { Success = true };
        var utf8 = new UTF8Encoding(false);
        for (int i = 0; i < inputs.Count; i++)
        {
            string input = inputs[i];
            string source = "in" + i.ToString(CultureInfo.InvariantCulture) + ".css";
            string part = "p" + i.ToString(CultureInfo.InvariantCulture) + ".css";
            result.Parts.Add(Path.Combine(directory, part));

            // The map the stylesheet came with is joined on below; Lightning CSS only sees the styles.
            string original = SourceMapLink.Strip(ReadText(input), Path.GetDirectoryName(input)!, sourceMap, out SourceMap? origin);
            File.WriteAllText(Path.Combine(directory, source), original, utf8);

            string arguments = (minifyWhitespace ? "--minify " : string.Empty) + "--error-recovery --sourcemap "
                + (browsers == null ? string.Empty : "--targets " + ProcessRunner.Quote(browsers) + " ")
                + source + " -o " + part;
            ProcessResult process;
            try
            {
                process = ProcessRunner.Run(_executable, arguments, directory, cancellationToken);
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception || ex is InvalidOperationException || ex is IOException)
            {
                result.Success = false;
                result.Diagnostics.Add(new Diagnostic(DiagnosticSeverity.Error, DiagnosticCodes.EngineFailed, $"Could not run Lightning CSS ({_executable}): {ex.Message}"));
                return result;
            }

            string[] lines = process.Error.Replace("\r\n", "\n").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToArray();
            if (process.ExitCode != 0 || !File.Exists(result.Parts[i]))
            {
                string detail = lines.Length > 0 ? string.Join(" ", lines.Take(2)) : $"Lightning CSS exited with code {process.ExitCode}.";
                result.Success = false;
                result.Diagnostics.Add(new Diagnostic(DiagnosticSeverity.Error, DiagnosticCodes.EngineError, "Lightning CSS could not minify this file: " + detail, input));
                continue;
            }

            foreach (string line in lines)
            {
                Match match = Problem.Match(line);
                bool placed = int.TryParse(match.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int zeroBased);
                int.TryParse(match.Groups[3].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int column);
                result.Diagnostics.Add(new Diagnostic(
                    DiagnosticSeverity.Warning,
                    DiagnosticCodes.EngineWarning,
                    "Lightning CSS: " + (match.Success ? match.Groups[1].Value : line) + ". What it cannot read may be left out.",
                    input,
                    placed ? zeroBased + 1 : 0,
                    placed ? column : 0));
            }

            string css = SourceMapLink.Strip(ReadText(result.Parts[i]), directory, read: false, out _).TrimEnd('\r', '\n');
            SourceMap step = SourceMap.Parse(ReadText(result.Parts[i] + ".map"), directory);

            // Lightning CSS keeps only a banner that opens the file; all of them are put at the top instead.
            if (css.StartsWith("/*!", StringComparison.Ordinal) && css.IndexOf("*/", StringComparison.Ordinal) is int close && close > 0)
            {
                int end = close + 2;
                bool ownLine = end < css.Length && css[end] == '\n';
                int removed = css.Substring(0, end).Count(c => c == '\n') + (ownLine ? 1 : 0);
                if (!ownLine)
                {
                    step.ApplyEdit(removed, 0, end - (css.LastIndexOf('\n', end - 1) + 1), 0);
                }

                css = css.Substring(ownLine ? end + 1 : end);
                for (int n = 0; n < removed; n++)
                {
                    step.RemoveFirstLine();
                }
            }

            if (keepBanners)
            {
                string banners = string.Concat(CssComments.Find(original)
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
                SourceMap map = origin == null ? step : step.Through(origin);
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

    private static string ReadText(string file)
    {
        using var reader = new StreamReader(file, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    // The message with its place in the compiled stylesheet, in ordinary line numbers.
    internal static string Describe(string line)
    {
        Match match = Problem.Match(line);
        return match.Success && int.TryParse(match.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int zeroBased)
            ? $"Lightning CSS: {match.Groups[1].Value} (line {(zeroBased + 1).ToString(CultureInfo.InvariantCulture)}, column {match.Groups[3].Value} of the compiled stylesheet). What it cannot read may be left out."
            : "Lightning CSS: " + line;
    }
}

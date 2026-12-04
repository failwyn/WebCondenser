using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace WebCondenser.Internal;

internal sealed class EngineRunResult
{
    public List<Diagnostic> Diagnostics { get; } = [];

    // One minified file per input, in input order.
    public List<string> Parts { get; } = [];

    public bool Success { get; set; }
}

// Minifies each input on its own, or compiles one script; esbuild never bundles them.
internal sealed class EsbuildRunner : IMinifier
{
    // Windows rejects command lines longer than 32,767 characters.
    private const int MaxCommandLine = 30000;

    private static readonly Regex Header = new Regex(@"^\S+ \[(ERROR|WARNING)\] (.*)$", RegexOptions.CultureInvariant);
    private static readonly Regex Location = new Regex(@"^\s{4}(.+):(\d+):(\d+):$", RegexOptions.CultureInvariant);

    // A helper esbuild adds at the top of an un-minified file, such as "var __defProp = ...".
    private static readonly Regex HelperDeclaration = new Regex(@"^var (__[A-Za-z]+) = ", RegexOptions.Multiline | RegexOptions.CultureInvariant);

    private readonly string _executable;

    public EsbuildRunner(string executable)
    {
        _executable = executable;
    }

    public string GetVersion(CancellationToken cancellationToken)
    {
        var result = ProcessRunner.Run(_executable, "--version", null, cancellationToken);
        return result.Output.Trim();
    }

    public EngineRunResult Minify(MinifyRequest request, CancellationToken cancellationToken)
    {
        var flags = new List<string>(request.Settings.ToArguments());
        if (request.SourceMap)
        {
            flags.Add("--sourcemap=external");
            flags.Add("--sources-content=false");
        }

        var result = Execute(request.Inputs, request.WorkingDirectory, request.OutputDirectory, flags, request.Css, request.ReportWarnings, cancellationToken);

        // A target below the scripts' own syntax would put esbuild's helpers in the global scope.
        var target = request.Settings.Target;
        if (result.Success && !request.Css && target != EsbuildSettings.DefaultTarget)
        {
            var lowered = FindInjectedHelpers(request.Inputs, request.WorkingDirectory, Path.Combine(request.OutputDirectory, "probe"), target, cancellationToken);
            result.Diagnostics.AddRange(lowered);
            result.Success = lowered.Count == 0;
        }

        return result;
    }

    // Rewrites one script as plain JavaScript, its JSX included, without bundling what it imports.
    public bool Transform(
        string input,
        string output,
        string target,
        bool sourceMap,
        string workingDirectory,
        List<Diagnostic> diagnostics,
        CancellationToken cancellationToken)
    {
        var relative = PathUtil.GetRelativePath(workingDirectory, input) ?? input;
        var path = relative.StartsWith("../", StringComparison.Ordinal) ? input : relative.Replace('/', Path.DirectorySeparatorChar);

        // A name that starts with a dash would be read as an option.
        if (path.StartsWith("-", StringComparison.Ordinal))
        {
            path = "." + Path.DirectorySeparatorChar + path;
        }

        var common = new StringBuilder();
        common.Append(' ').Append(ProcessRunner.Quote("--loader:" + Path.GetExtension(input) + "=jsx"));
        common.Append(" --target=").Append(target).Append(" --charset=utf8");
        if (sourceMap)
        {
            common.Append(" --sourcemap=inline");
        }

        common.Append(" --log-level=error --log-limit=0 --color=false ");
        common.Append(ProcessRunner.Quote("--outfile=" + output));

        var result = new EngineRunResult { Success = true };
        Run(new StringBuilder(ProcessRunner.Quote(path)), common, workingDirectory, result, cancellationToken);
        if (result.Success && !File.Exists(output))
        {
            result.Success = false;
            result.Diagnostics.Add(new Diagnostic(DiagnosticSeverity.Error, DiagnosticCodes.EngineFailed, "esbuild did not produce the expected output."));
        }

        diagnostics.AddRange(result.Diagnostics);
        return result.Success;
    }

    // Finds inputs esbuild would rewrite with global helper functions because the target is too low.
    private List<Diagnostic> FindInjectedHelpers(
        IReadOnlyList<string> inputs,
        string workingDirectory,
        string probeDirectory,
        string target,
        CancellationToken cancellationToken)
    {
        var found = new List<Diagnostic>();
        string[] flags = ["--target=" + target, "--charset=utf8"];
        var probe = Execute(inputs, workingDirectory, probeDirectory, flags, css: false, reportWarnings: false, cancellationToken);
        if (!probe.Success)
        {
            return found;
        }

        for (var i = 0; i < inputs.Count; i++)
        {
            var output = File.ReadAllText(probe.Parts[i]);
            var source = File.ReadAllText(inputs[i]);
            var helpers = HelperDeclaration.Matches(output)
                .Cast<Match>()
                .Select(m => m.Groups[1].Value)
                .Where(name => source.IndexOf(name, StringComparison.Ordinal) < 0)
                .Distinct()
                .ToList();
            if (helpers.Count > 0)
            {
                found.Add(new Diagnostic(
                    DiagnosticSeverity.Error,
                    DiagnosticCodes.TargetTooLow,
                    $"This file uses syntax newer than the target '{target}'. Rewriting it would add helper functions to the global scope ({string.Join(", ", helpers)}). Raise the target.",
                    inputs[i]));
            }
        }

        return found;
    }

    private EngineRunResult Execute(
        IReadOnlyList<string> inputs,
        string workingDirectory,
        string outputDirectory,
        IEnumerable<string> flags,
        bool css,
        bool reportWarnings,
        CancellationToken cancellationToken)
    {
        var result = new EngineRunResult { Success = true };
        var partExtension = css ? ".css" : ".js";

        var common = new StringBuilder();
        foreach (var argument in flags)
        {
            common.Append(' ').Append(argument);
        }

        // Other extensions still load as script or style.
        foreach (var extension in inputs
            .Select(Path.GetExtension)
            .Where(e => e.Length > 1 && !string.Equals(e, partExtension, StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase))
        {
            common.Append(' ').Append(ProcessRunner.Quote("--loader:" + extension + "=" + (css ? "css" : "js")));
        }

        common.Append(" --log-level=").Append(reportWarnings ? "warning" : "error");
        common.Append(" --log-limit=0 --color=false ");
        common.Append(ProcessRunner.Quote("--outdir=" + outputDirectory));

        // Each entry is named p<index>, which names its output file.
        var batch = new StringBuilder();
        for (var i = 0; i < inputs.Count; i++)
        {
            var input = inputs[i];
            var relative = PathUtil.GetRelativePath(workingDirectory, input) ?? input;
            var path = relative.StartsWith("../", StringComparison.Ordinal) ? input : relative.Replace('/', Path.DirectorySeparatorChar);
            var entry = ProcessRunner.Quote("p" + i.ToString(CultureInfo.InvariantCulture) + "=" + path);

            if (batch.Length > 0 && batch.Length + entry.Length + common.Length + _executable.Length > MaxCommandLine)
            {
                Run(batch, common, workingDirectory, result, cancellationToken);
                batch.Clear();
            }

            batch.Append(batch.Length > 0 ? " " : string.Empty).Append(entry);
            result.Parts.Add(Path.Combine(outputDirectory, "p" + i.ToString(CultureInfo.InvariantCulture) + partExtension));
        }

        if (batch.Length > 0)
        {
            Run(batch, common, workingDirectory, result, cancellationToken);
        }

        if (result.Success && result.Parts.Any(p => !File.Exists(p)))
        {
            result.Success = false;
            result.Diagnostics.Add(new Diagnostic(DiagnosticSeverity.Error, DiagnosticCodes.EngineFailed, "esbuild did not produce the expected output."));
        }

        return result;
    }

    private void Run(StringBuilder entries, StringBuilder common, string workingDirectory, EngineRunResult result, CancellationToken cancellationToken)
    {
        ProcessResult process;
        try
        {
            process = ProcessRunner.Run(_executable, entries.ToString() + common, workingDirectory, cancellationToken);
        }
        catch (Exception ex) when (ProcessRunner.IsStartFailure(ex))
        {
            result.Success = false;
            result.Diagnostics.Add(new Diagnostic(DiagnosticSeverity.Error, DiagnosticCodes.EngineFailed, $"Could not run esbuild ({_executable}): {ex.Message}"));
            return;
        }

        var errorsBefore = result.Diagnostics.Count(d => d.Severity == DiagnosticSeverity.Error);
        ParseLog(process.Error, workingDirectory, result.Diagnostics);
        if (process.ExitCode == 0)
        {
            return;
        }

        result.Success = false;
        if (result.Diagnostics.Count(d => d.Severity == DiagnosticSeverity.Error) == errorsBefore)
        {
            var detail = process.Error.Trim();
            result.Diagnostics.Add(new Diagnostic(
                DiagnosticSeverity.Error,
                DiagnosticCodes.EngineFailed,
                detail.Length > 0 ? "esbuild failed: " + detail : $"esbuild exited with code {process.ExitCode}."));
        }
    }

    // esbuild prints "<mark> [ERROR] message", a blank line, then "    file:line:column:".
    internal static void ParseLog(string log, string workingDirectory, List<Diagnostic> diagnostics)
    {
        var lines = log.Replace("\r\n", "\n").Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var header = Header.Match(lines[i]);
            if (!header.Success)
            {
                continue;
            }

            var isError = header.Groups[1].Value == "ERROR";
            string? file = null;
            int line = 0, column = 0;

            // The location, when there is one, follows within the next couple of lines.
            for (var k = i + 1; k < lines.Length && k <= i + 2; k++)
            {
                if (Header.IsMatch(lines[k]))
                {
                    break;
                }

                var location = Location.Match(lines[k]);
                if (!location.Success)
                {
                    continue;
                }

                file = ResolvePath(workingDirectory, location.Groups[1].Value);
                line = int.Parse(location.Groups[2].Value, CultureInfo.InvariantCulture);
                column = int.Parse(location.Groups[3].Value, CultureInfo.InvariantCulture) + 1;
                break;
            }

            diagnostics.Add(new Diagnostic(
                isError ? DiagnosticSeverity.Error : DiagnosticSeverity.Warning,
                isError ? DiagnosticCodes.EngineError : DiagnosticCodes.EngineWarning,
                header.Groups[2].Value,
                file,
                line,
                column));
        }
    }

    private static string ResolvePath(string workingDirectory, string path)
    {
        try
        {
            return Path.GetFullPath(Path.Combine(workingDirectory, path));
        }
        catch (Exception ex) when (FileProblem.IsBadPath(ex))
        {
            return path;
        }
    }
}

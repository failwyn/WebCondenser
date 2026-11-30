using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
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

    // The message with its place in the compiled stylesheet, in ordinary line numbers.
    internal static string Describe(string line)
    {
        Match match = Problem.Match(line);
        return match.Success && int.TryParse(match.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int zeroBased)
            ? $"Lightning CSS: {match.Groups[1].Value} (line {(zeroBased + 1).ToString(CultureInfo.InvariantCulture)}, column {match.Groups[3].Value} of the compiled stylesheet). What it cannot read may be left out."
            : "Lightning CSS: " + line;
    }
}

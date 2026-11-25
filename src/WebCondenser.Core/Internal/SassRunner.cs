using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace WebCondenser.Internal;

// Runs Dart Sass: the Dart runtime with the Sass snapshot that sits beside it.
internal sealed class SassRunner
{
    // "  path\file.scss 3:10  root stylesheet"
    private static readonly Regex Location = new Regex(@"^\s+(.+?) (\d+):(\d+)\s{2,}\S", RegexOptions.CultureInvariant);

    private readonly string _dart;
    private readonly string _snapshot;

    public SassRunner(string dartPath)
    {
        _dart = dartPath;
        _snapshot = Path.Combine(Path.GetDirectoryName(dartPath) ?? string.Empty, "sass.snapshot");
    }

    public string GetVersion(CancellationToken cancellationToken) =>
        ProcessRunner.Run(_dart, ProcessRunner.Quote(_snapshot) + " --version", null, cancellationToken).Output.Trim();

    // Compiles one file. Returns true on success; otherwise the problems are added to diagnostics.
    public bool Compile(
        string input,
        string output,
        IEnumerable<string> arguments,
        string workingDirectory,
        List<Diagnostic> diagnostics,
        CancellationToken cancellationToken)
    {
        var command = new StringBuilder(ProcessRunner.Quote(_snapshot));
        foreach (string argument in arguments)
        {
            command.Append(' ').Append(ProcessRunner.Quote(argument));
        }

        command.Append(' ').Append(ProcessRunner.Quote(input)).Append(' ').Append(ProcessRunner.Quote(output));

        ProcessResult process;
        try
        {
            process = ProcessRunner.Run(_dart, command.ToString(), workingDirectory, cancellationToken);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception || ex is InvalidOperationException || ex is IOException)
        {
            diagnostics.Add(new Diagnostic(DiagnosticSeverity.Error, DiagnosticCodes.EngineFailed, $"Could not run Sass ({_dart}): {ex.Message}", input));
            return false;
        }

        if (process.ExitCode == 0)
        {
            return true;
        }

        diagnostics.Add(ParseError(process.Error, workingDirectory, input, process.ExitCode));
        return false;
    }

    // Sass prints "Error: message", a code excerpt, then one "file line:column" line per stack frame.
    internal static Diagnostic ParseError(string log, string workingDirectory, string input, int exitCode)
    {
        string[] lines = log.Replace("\r\n", "\n").Split('\n');
        string? message = null;
        string file = input;
        int line = 0, column = 0;

        foreach (string text in lines)
        {
            if (message == null)
            {
                if (text.StartsWith("Error: ", StringComparison.Ordinal))
                {
                    message = text.Substring(7).Trim();
                }

                continue;
            }

            Match match = Location.Match(text);
            if (match.Success)
            {
                file = Resolve(workingDirectory, match.Groups[1].Value);
                line = int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture);
                column = int.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture);
                break;
            }
        }

        if (message == null)
        {
            string detail = log.Trim();
            message = detail.Length > 0 ? detail : $"Sass exited with code {exitCode}.";
        }

        return new Diagnostic(DiagnosticSeverity.Error, DiagnosticCodes.EngineError, message, file, line, column);
    }

    private static string Resolve(string workingDirectory, string path)
    {
        try
        {
            return Path.GetFullPath(Path.Combine(workingDirectory, path));
        }
        catch (ArgumentException)
        {
            return path;
        }
        catch (NotSupportedException)
        {
            return path;
        }
    }
}

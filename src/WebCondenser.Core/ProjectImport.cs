using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using WebCondenser.Internal;

namespace WebCondenser;

public enum ImportedFileAction
{
    // Rename the old file to <name>.bak.
    Backup,

    // Leave the old file in place; it is ignored from then on.
    Keep,

    Delete,
}

public sealed class ImportOptions
{
    // bundleconfig.json -> "bundles".
    public bool Bundles { get; set; } = true;

    // compilerconfig.json -> "compile", compilerconfig.json.defaults -> "compileDefaults". Off by default.
    public bool Compile { get; set; }

    public ImportedFileAction OldFiles { get; set; } = ImportedFileAction.Backup;
}

public sealed class ImportResult
{
    internal ImportResult(string targetFile, IReadOnlyList<string> importedFiles, IReadOnlyList<Diagnostic> diagnostics)
    {
        TargetFile = targetFile;
        ImportedFiles = importedFiles;
        Diagnostics = diagnostics;
    }

    public string TargetFile { get; }

    // The old files whose content now lives in webcondenser.json.
    public IReadOnlyList<string> ImportedFiles { get; }

    public IReadOnlyList<Diagnostic> Diagnostics { get; }

    public bool Changed => ImportedFiles.Count > 0;

    public bool Success => !Diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error);
}

// Moves bundleconfig.json and compilerconfig.json into webcondenser.json, keeping comments and layout.
public static class ProjectImport
{
    private const string Indent = "  ";
    private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);

    public static ImportResult Import(string projectDirectory, ImportOptions? options = null)
    {
        options ??= new ImportOptions();
        string directory = Path.GetFullPath(projectDirectory);
        string target = Path.Combine(directory, ProjectSettings.FileName);
        var diagnostics = new List<Diagnostic>();
        var imported = new List<string>();

        try
        {
            string? targetText = File.Exists(target) ? ReadText(target) : null;
            ProjectSettings? existing = targetText == null ? null : ProjectSettings.Parse(targetText, target);
            if (existing != null && existing.HasErrors)
            {
                diagnostics.AddRange(existing.Diagnostics);
                return new ImportResult(target, imported, diagnostics);
            }

            var candidates = new List<Section>();
            if (options.Bundles)
            {
                candidates.Add(new Section("bundles", Path.Combine(directory, BundleConfig.DefaultFileName), '[', existing?.DefinesBundles == true));
            }

            if (options.Compile)
            {
                candidates.Add(new Section("compile", Path.Combine(directory, "compilerconfig.json"), '[', existing?.DefinesCompile == true));
                candidates.Add(new Section("compileDefaults", Path.Combine(directory, "compilerconfig.json.defaults"), '{', existing?.DefinesCompileDefaults == true));
            }

            var sections = new List<Section>();
            string? newline = targetText == null ? null : DetectNewline(targetText);
            foreach (Section section in candidates.Where(s => File.Exists(s.SourceFile)))
            {
                if (section.AlreadyDefined)
                {
                    diagnostics.Add(new Diagnostic(
                        DiagnosticSeverity.Warning,
                        DiagnosticCodes.ImportSkipped,
                        $"{ProjectSettings.FileName} already has a '{section.Property}' section, so {Path.GetFileName(section.SourceFile)} was not imported.",
                        section.SourceFile));
                    continue;
                }

                string text = ReadText(section.SourceFile);
                if (!TryExtract(text, section, diagnostics))
                {
                    continue;
                }

                newline ??= DetectNewline(text);
                sections.Add(section);
            }

            if (sections.Count == 0)
            {
                return new ImportResult(target, imported, diagnostics);
            }

            newline ??= Environment.NewLine;
            string blocks = string.Join("," + newline, sections.Select(s => Format(s, newline)));
            string result = targetText == null
                ? "{" + newline + blocks + newline + "}" + newline
                : Insert(targetText, blocks, newline);

            // Check that the result reads back before writing it.
            ProjectSettings check = ProjectSettings.Parse(result, target);
            if (check.HasErrors)
            {
                diagnostics.AddRange(check.Diagnostics);
                return new ImportResult(target, imported, diagnostics);
            }

            File.WriteAllText(target, result, Utf8);
            foreach (Section section in sections)
            {
                imported.Add(section.SourceFile);
                Retire(section.SourceFile, options.OldFiles);
            }
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
        {
            diagnostics.Add(new Diagnostic(DiagnosticSeverity.Error, DiagnosticCodes.WriteFailed, ex.Message, target));
        }

        return new ImportResult(target, imported, diagnostics);
    }

    // Splits an old file into the comments above its value and the value itself.
    private static bool TryExtract(string text, Section section, List<Diagnostic> diagnostics)
    {
        string name = Path.GetFileName(section.SourceFile);
        try
        {
            object? parsed = Json.Parse(text);
            bool rightShape = section.Open == '[' ? parsed.AsArray() != null : parsed.AsObject() != null;
            if (!rightShape)
            {
                diagnostics.Add(new Diagnostic(
                    DiagnosticSeverity.Error,
                    DiagnosticCodes.ConfigInvalid,
                    $"{name} does not contain {(section.Open == '[' ? "an array" : "an object")} and was not imported.",
                    section.SourceFile));
                return false;
            }
        }
        catch (JsonParseException ex)
        {
            diagnostics.Add(new Diagnostic(DiagnosticSeverity.Error, DiagnosticCodes.ConfigInvalid, $"{name} was not imported: {ex.Message}", section.SourceFile, ex.Line, ex.Column));
            return false;
        }

        int start = JsonText.SkipTrivia(text, 0);
        int end = JsonText.FindClose(text, start, out _);
        if (start >= text.Length || text[start] != section.Open || end < 0)
        {
            diagnostics.Add(new Diagnostic(DiagnosticSeverity.Error, DiagnosticCodes.ConfigInvalid, $"{name} could not be read and was not imported.", section.SourceFile));
            return false;
        }

        section.Leading = text.Substring(0, start).TrimStart((char)0xFEFF).Trim();
        section.Value = text.Substring(start, end - start + 1);
        return true;
    }

    private static string Format(Section section, string newline)
    {
        var sb = new StringBuilder();
        foreach (string line in SplitLines(section.Leading))
        {
            sb.Append(Indent).Append(line.Trim()).Append(newline);
        }

        sb.Append(Indent).Append('"').Append(section.Property).Append("\": ");
        string[] lines = SplitLines(section.Value);
        for (int i = 0; i < lines.Length; i++)
        {
            if (i > 0)
            {
                sb.Append(newline);
                if (lines[i].Length > 0)
                {
                    sb.Append(Indent);
                }
            }

            sb.Append(lines[i]);
        }

        return sb.ToString();
    }

    // Appends the new members to the existing root object.
    private static string Insert(string targetText, string blocks, string newline)
    {
        int open = JsonText.SkipTrivia(targetText, 0);
        int close = JsonText.FindClose(targetText, open, out int last);
        bool needsComma = last != open && targetText[last] != ',';

        string head = targetText.Substring(0, last + 1);
        string between = targetText.Substring(last + 1, close - last - 1).TrimEnd();
        return head + (needsComma ? "," : string.Empty) + between + newline + blocks + newline + targetText.Substring(close);
    }

    private static void Retire(string file, ImportedFileAction action)
    {
        switch (action)
        {
            case ImportedFileAction.Delete:
                File.Delete(file);
                break;

            case ImportedFileAction.Backup:
                string backup = file + ".bak";
                for (int i = 1; File.Exists(backup); i++)
                {
                    backup = file + ".bak" + i;
                }

                File.Move(file, backup);
                break;
        }
    }

    private static string[] SplitLines(string text) =>
        text.Length == 0 ? Array.Empty<string>() : text.Replace("\r\n", "\n").Split('\n');

    private static string DetectNewline(string text) => text.IndexOf("\r\n", StringComparison.Ordinal) >= 0 ? "\r\n" : "\n";

    private static string ReadText(string file)
    {
        using var reader = new StreamReader(file, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    private sealed class Section
    {
        public Section(string property, string sourceFile, char open, bool alreadyDefined)
        {
            Property = property;
            SourceFile = sourceFile;
            Open = open;
            AlreadyDefined = alreadyDefined;
        }

        public string Property { get; }

        public string SourceFile { get; }

        public char Open { get; }

        public bool AlreadyDefined { get; }

        public string Leading { get; set; } = string.Empty;

        public string Value { get; set; } = string.Empty;
    }
}

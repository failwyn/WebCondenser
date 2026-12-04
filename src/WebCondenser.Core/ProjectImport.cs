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

    // compilerconfig.json -> "compile", compilerconfig.json.defaults -> "compileDefaults".
    public bool Compile { get; set; } = true;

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

    // The only parts of compilerconfig.json.defaults that are read: group and members.
    private static readonly KeyValuePair<string, string[]>[] UsedDefaults =
    [
        new KeyValuePair<string, string[]>("compilers", ["sass", "babel"]),
        new KeyValuePair<string, string[]>("minifiers", ["css", "javascript"]),
    ];

    public static ImportResult Import(string projectDirectory, ImportOptions? options = null)
    {
        options ??= new ImportOptions();
        var directory = Path.GetFullPath(projectDirectory);
        var target = Path.Combine(directory, ProjectSettings.FileName);
        var diagnostics = new List<Diagnostic>();
        var imported = new List<string>();

        try
        {
            var targetText = File.Exists(target) ? TextFile.Read(target) : null;
            var existing = targetText == null ? null : ProjectSettings.Parse(targetText, target);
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
            var newline = targetText == null ? null : DetectNewline(targetText);
            foreach (var section in candidates.Where(s => File.Exists(s.SourceFile)))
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

                var text = TextFile.Read(section.SourceFile);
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
            var blocks = string.Join("," + newline, sections.Select(s => Format(s, newline)));
            var result = targetText == null
                ? "{" + newline + blocks + newline + "}" + newline
                : Insert(targetText, blocks, newline);

            // Check that the result reads back before writing it.
            var check = ProjectSettings.Parse(result, target);
            if (check.HasErrors)
            {
                diagnostics.AddRange(check.Diagnostics);
                return new ImportResult(target, imported, diagnostics);
            }

            File.WriteAllText(target, result, Utf8);
            foreach (var section in sections)
            {
                imported.Add(section.SourceFile);
                Retire(section.SourceFile, options.OldFiles);
                if (section.LeftOut.Count > 0)
                {
                    diagnostics.Add(new Diagnostic(
                        DiagnosticSeverity.Info,
                        DiagnosticCodes.ImportLeftOut,
                        $"Not imported from {Path.GetFileName(section.SourceFile)} because WebCondenser does not use them: {string.Join(", ", section.LeftOut)}.",
                        target));
                }

                if (section.Scripts.Count > 0)
                {
                    var one = section.Scripts.Count == 1;
                    diagnostics.Add(new Diagnostic(
                        DiagnosticSeverity.Warning,
                        DiagnosticCodes.ScriptsNoLongerEs5,
                        $"Web Compiler turned {(one ? "this script" : "these scripts")} into ES5, through Babel: {string.Join(", ", section.Scripts)}. WebCondenser compiles {(one ? "it" : "them")} with esbuild, which rewrites JSX and leaves the rest of the syntax as written. Syntax newer than ES5 now stays in the output, where Internet Explorer and other engines that only know ES5 cannot run it. A \"target\" can ask for older syntax, as far back as es2015.",
                        target));
                }
            }

            CheckProjectFiles(directory, imported, diagnostics);
        }
        catch (Exception ex) when (FileProblem.Is(ex))
        {
            diagnostics.Add(new Diagnostic(DiagnosticSeverity.Error, DiagnosticCodes.WriteFailed, ex.Message, target));
        }

        return new ImportResult(target, imported, diagnostics);
    }

    // Splits an old file into the comments above its value and the value itself.
    private static bool TryExtract(string text, Section section, List<Diagnostic> diagnostics)
    {
        var name = Path.GetFileName(section.SourceFile);
        object? parsed;
        try
        {
            parsed = Json.Parse(text);
            var rightShape = section.Open == '[' ? parsed.AsArray() != null : parsed.AsObject() != null;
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

        var start = JsonText.SkipTrivia(text, 0);
        var end = JsonText.FindClose(text, start, out _);
        if (start >= text.Length || text[start] != section.Open || end < 0)
        {
            diagnostics.Add(new Diagnostic(DiagnosticSeverity.Error, DiagnosticCodes.ConfigInvalid, $"{name} could not be read and was not imported.", section.SourceFile));
            return false;
        }

        section.Leading = text.Substring(0, start).TrimStart((char)0xFEFF).Trim();
        section.Value = text.Substring(start, end - start + 1);
        if (section.Property == "compileDefaults")
        {
            KeepUsedDefaults(text, start, parsed.AsObject()!, section);
        }
        else if (section.Property == "compile")
        {
            section.Scripts.AddRange(parsed.AsArray()!
                .Select(e => e.AsObject()?.GetString("inputFile"))
                .OfType<string>()
                .Where(CompileEntry.IsScriptFile));
        }

        return true;
    }

    // Cuts the defaults down to the parts that are read, each as it was written.
    private static void KeepUsedDefaults(string text, int open, Dictionary<string, object?> root, Section section)
    {
        var kept = new List<string>();
        foreach (var group in root)
        {
            var used = UsedDefaults.FirstOrDefault(u => string.Equals(u.Key, group.Key, StringComparison.OrdinalIgnoreCase)).Value;
            var members = group.Value.AsObject();
            if (used == null || members == null)
            {
                section.LeftOut.Add(group.Key);
                continue;
            }

            section.LeftOut.AddRange(members.Keys
                .Where(k => !used.Contains(k, StringComparer.OrdinalIgnoreCase))
                .Select(k => group.Key + "." + k));

            if (!JsonText.FindMember(text, open, group.Key, out var groupName, out var groupOpen, out _))
            {
                continue;
            }

            // In the order the file has them.
            var found = new SortedDictionary<int, int>();
            foreach (var name in used.Where(members.ContainsKey))
            {
                if (JsonText.FindMember(text, groupOpen, name, out var memberName, out _, out var memberEnd))
                {
                    found[memberName] = memberEnd;
                }
            }

            if (found.Count > 0)
            {
                var outer = JsonText.LineIndent(text, groupName) ?? Indent;
                var inner = JsonText.LineIndent(text, found.Keys.First());
                if (inner == null || inner.Length <= outer.Length)
                {
                    inner = outer + outer;
                }

                var written = found.Select(m => text.Substring(m.Key, m.Value - m.Key + 1));
                kept.Add(outer + Json.Quote(group.Key) + ": {\n" + inner + string.Join(",\n" + inner, written) + "\n" + outer + "}");
            }
        }

        // Nothing to cut: the section stays exactly as written.
        if (section.LeftOut.Count > 0)
        {
            section.Value = kept.Count == 0 ? "{}" : "{\n" + string.Join(",\n", kept) + "\n}";
        }
    }

    private static string Format(Section section, string newline)
    {
        var sb = new StringBuilder();
        foreach (var line in SplitLines(section.Leading))
        {
            sb.Append(Indent).Append(line.Trim()).Append(newline);
        }

        sb.Append(Indent).Append('"').Append(section.Property).Append("\": ");
        var lines = SplitLines(section.Value);
        for (var i = 0; i < lines.Length; i++)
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
        var open = JsonText.SkipTrivia(targetText, 0);
        var close = JsonText.FindClose(targetText, open, out var last);
        var needsComma = last != open && targetText[last] != ',';

        var head = targetText.Substring(0, last + 1);
        var between = targetText.Substring(last + 1, close - last - 1).TrimEnd();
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
                var backup = file + ".bak";
                for (var i = 1; File.Exists(backup); i++)
                {
                    backup = file + ".bak" + i;
                }

                File.Move(file, backup);
                break;
        }
    }

    // Says which project files beside the config still name a file that was imported.
    private static void CheckProjectFiles(string directory, List<string> imported, List<Diagnostic> diagnostics)
    {
        var names = imported.Select(f => Path.GetFileName(f)).ToList();
        try
        {
            foreach (var project in Directory.GetFiles(directory).Where(f => f.EndsWith("proj", StringComparison.OrdinalIgnoreCase)).OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
            {
                var text = TextFile.Read(project);
                var named = names.Where(n => Mentions(text, n)).ToList();
                if (named.Count > 0)
                {
                    diagnostics.Add(new Diagnostic(
                        DiagnosticSeverity.Warning,
                        DiagnosticCodes.ProjectFileOutdated,
                        $"{Path.GetFileName(project)} still refers to {string.Join(", ", named)}. Refer to {ProjectSettings.FileName} there instead so that it is handled the same way, for example kept out of the published site.",
                        project));
                }
            }
        }
        catch (Exception ex) when (FileProblem.Is(ex))
        {
        }
    }

    // True when the text names the file itself, not a longer name or one in another folder.
    private static bool Mentions(string text, string fileName)
    {
        for (var i = text.IndexOf(fileName, StringComparison.OrdinalIgnoreCase); i >= 0; i = text.IndexOf(fileName, i + 1, StringComparison.OrdinalIgnoreCase))
        {
            var before = i == 0 ? ' ' : text[i - 1];
            var after = i + fileName.Length;
            var startsHere = !IsNameCharacter(before) && before != '\\' && before != '/';
            if (startsHere && (after >= text.Length || !IsNameCharacter(text[after])))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsNameCharacter(char c) => char.IsLetterOrDigit(c) || c == '.' || c == '_' || c == '-';

    private static string[] SplitLines(string text) =>
        text.Length == 0 ? [] : text.Replace("\r\n", "\n").Split('\n');

    private static string DetectNewline(string text) => text.IndexOf("\r\n", StringComparison.Ordinal) >= 0 ? "\r\n" : "\n";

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

        // Parts of the old file that were not carried over.
        public List<string> LeftOut { get; } = [];

        // The script inputs of the compile list.
        public List<string> Scripts { get; } = [];
    }
}

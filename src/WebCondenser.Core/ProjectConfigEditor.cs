using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using WebCondenser.Internal;

namespace WebCondenser;

// Starts a webcondenser.json and adds entries to a project's config, keeping what is already written.
public static class ProjectConfigEditor
{
    private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);

    // Writes a starter webcondenser.json with empty compile and bundle lists.
    public static ProjectFileEdit Create(string projectDirectory)
    {
        string directory = Path.GetFullPath(projectDirectory);
        string file = Path.Combine(directory, ProjectSettings.FileName);
        var diagnostics = new List<Diagnostic>();
        try
        {
            if (File.Exists(file))
            {
                diagnostics.Add(new Diagnostic(DiagnosticSeverity.Info, DiagnosticCodes.AlreadyPresent, $"{ProjectSettings.FileName} is already there; nothing was changed.", file));
                return new ProjectFileEdit(file, false, diagnostics);
            }

            // Empty lists in a new file would switch the old files off.
            string[] old = new[] { BundleConfig.DefaultFileName, CompileConfig.DefaultFileName }
                .Where(name => File.Exists(Path.Combine(directory, name)))
                .ToArray();
            if (old.Length > 0)
            {
                diagnostics.Add(new Diagnostic(
                    DiagnosticSeverity.Error,
                    DiagnosticCodes.ImportInstead,
                    $"This project uses {string.Join(" and ", old)}. Import {(old.Length == 1 ? "it" : "them")} into {ProjectSettings.FileName} instead of starting a new one.",
                    file));
                return new ProjectFileEdit(file, false, diagnostics);
            }

            File.WriteAllText(file, Starter(Environment.NewLine), Utf8);
            return new ProjectFileEdit(file, true, diagnostics);
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
        {
            diagnostics.Add(new Diagnostic(DiagnosticSeverity.Error, DiagnosticCodes.WriteFailed, ex.Message, file));
            return new ProjectFileEdit(file, false, diagnostics);
        }
    }

    // Adds a Sass file to the compile list, in whichever file holds that list. The stylesheet goes beside it unless outputFile names another place.
    public static ProjectFileEdit AddCompileEntry(string projectDirectory, string inputFile, string? outputFile = null)
    {
        string directory = Path.GetFullPath(projectDirectory);
        string file = Path.Combine(directory, ProjectSettings.FileName);
        var diagnostics = new List<Diagnostic>();
        try
        {
            string input = Path.GetFullPath(Path.Combine(directory, inputFile));
            string name = Path.GetFileName(input);
            string extension = Path.GetExtension(input);
            string? problem =
                !extension.Equals(".scss", StringComparison.OrdinalIgnoreCase) && !extension.Equals(".sass", StringComparison.OrdinalIgnoreCase)
                    ? $"only .scss and .sass files can be compiled; '{name}' was not added."
                : name.StartsWith("_", StringComparison.Ordinal)
                    ? $"'{name}' is a partial; it is compiled through the files that use it."
                : !File.Exists(input)
                    ? $"'{input}' was not found."
                : null;
            string? relativeInput = problem == null ? Relative(directory, input) : null;
            string? relativeOutput = relativeInput == null
                ? null
                : outputFile == null ? Path.ChangeExtension(relativeInput, ".css") : Relative(directory, Path.GetFullPath(Path.Combine(directory, outputFile)));
            if (problem == null && (relativeInput == null || relativeOutput == null))
            {
                problem = $"'{name}' and its stylesheet must be inside the project folder '{directory}'.";
            }

            if (problem != null)
            {
                diagnostics.Add(new Diagnostic(DiagnosticSeverity.Error, DiagnosticCodes.CompileEntryInvalid, problem, input));
                return new ProjectFileEdit(file, false, diagnostics);
            }

            CompileConfigResult current = CompileConfig.LoadProject(directory);
            if (!current.Success)
            {
                return new ProjectFileEdit(current.SourceFile ?? file, false, current.AllDiagnostics.ToList());
            }

            // The old file stays in charge until it is imported.
            string legacy = Path.Combine(directory, CompileConfig.DefaultFileName);
            bool inLegacy = !current.Settings.DefinesCompile && File.Exists(legacy);
            file = inLegacy ? legacy : file;
            if (current.Entries.Any(e => string.Equals(e.InputPath, input, StringComparison.OrdinalIgnoreCase)))
            {
                diagnostics.Add(new Diagnostic(DiagnosticSeverity.Info, DiagnosticCodes.AlreadyPresent, $"{relativeInput} is already in the compile list.", file));
                return new ProjectFileEdit(file, false, diagnostics);
            }

            string item = "{ \"inputFile\": " + Json.Quote(relativeInput!) + ", \"outputFile\": " + Json.Quote(relativeOutput!) + " }";
            return Write(file, "compile", inLegacy, diagnostics, (text, list, newline) => JsonText.AddItem(text, list, item, newline), item);
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is NotSupportedException)
        {
            diagnostics.Add(new Diagnostic(DiagnosticSeverity.Error, DiagnosticCodes.WriteFailed, ex.Message, file));
            return new ProjectFileEdit(file, false, diagnostics);
        }
    }

    // Adds a script or stylesheet to the bundle that writes outputFile, starting that bundle when there is none.
    public static ProjectFileEdit AddBundleInput(string projectDirectory, string inputFile, string outputFile)
    {
        string directory = Path.GetFullPath(projectDirectory);
        string file = Path.Combine(directory, ProjectSettings.FileName);
        var diagnostics = new List<Diagnostic>();
        try
        {
            string input = Path.GetFullPath(Path.Combine(directory, inputFile));
            string output = Path.GetFullPath(Path.Combine(directory, outputFile));
            string name = Path.GetFileName(input);
            AssetKind kind = KindOf(input);
            string? relativeInput = Relative(directory, input);
            string? relativeOutput = Relative(directory, output);
            string? problem =
                kind == AssetKind.Unknown
                    ? $"only .js and .css files can be bundled; '{name}' was not added."
                : !File.Exists(input)
                    ? $"'{input}' was not found."
                : relativeInput == null || relativeOutput == null
                    ? $"'{name}' and its bundle must be inside the project folder '{directory}'."
                : !Path.GetExtension(output).Equals(kind == AssetKind.Css ? ".css" : ".js", StringComparison.OrdinalIgnoreCase)
                    ? $"'{name}' cannot go into '{Path.GetFileName(output)}'; give the bundle a name ending in {(kind == AssetKind.Css ? ".css" : ".js")}."
                : string.Equals(input, output, StringComparison.OrdinalIgnoreCase) || string.Equals(input, Bundle.GetMinFileName(output), StringComparison.OrdinalIgnoreCase)
                    ? $"'{name}' would be the bundle's own output; give the bundle another name."
                : null;
            if (problem != null)
            {
                diagnostics.Add(new Diagnostic(DiagnosticSeverity.Error, DiagnosticCodes.BundleInvalid, problem, input));
                return new ProjectFileEdit(file, false, diagnostics);
            }

            BundleConfigResult current = BundleConfig.LoadProject(directory);
            if (!current.Success)
            {
                return new ProjectFileEdit(current.SourceFile ?? file, false, current.AllDiagnostics.ToList());
            }

            // The old file stays in charge until it is imported.
            string legacy = Path.Combine(directory, BundleConfig.DefaultFileName);
            bool inLegacy = !current.Settings.DefinesBundles && File.Exists(legacy);
            file = inLegacy ? legacy : file;

            int index = current.Bundles.ToList().FindIndex(b => string.Equals(b.OutputFile, output, StringComparison.OrdinalIgnoreCase));
            if (index >= 0 && InputResolver.Resolve(current.Bundles[index]).Files.Contains(input, StringComparer.OrdinalIgnoreCase))
            {
                diagnostics.Add(new Diagnostic(DiagnosticSeverity.Info, DiagnosticCodes.AlreadyPresent, $"{relativeInput} is already in {relativeOutput}.", file));
                return new ProjectFileEdit(file, false, diagnostics);
            }

            string quoted = Json.Quote(relativeInput!);
            string bundle = "{\n  \"outputFileName\": " + Json.Quote(relativeOutput!) + ",\n  \"inputFiles\": [\n    " + quoted + "\n  ]\n}";
            return Write(file, "bundles", inLegacy, diagnostics, (text, list, newline) =>
            {
                if (index < 0)
                {
                    return JsonText.AddItem(text, list, bundle, newline);
                }

                if (!JsonText.FindElement(text, list, index, out int entry, out _) || text[entry] != '{')
                {
                    return text;
                }

                return JsonText.FindMember(text, entry, "inputFiles", out _, out int inputs, out _) && text[inputs] == '['
                    ? JsonText.AddItem(text, inputs, quoted, newline)
                    : JsonText.SetMember(text, entry, "inputFiles", "[\n  " + quoted + "\n]", newline);
            }, bundle);
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is NotSupportedException)
        {
            diagnostics.Add(new Diagnostic(DiagnosticSeverity.Error, DiagnosticCodes.WriteFailed, ex.Message, file));
            return new ProjectFileEdit(file, false, diagnostics);
        }
    }

    // Changes the list named section, or the old file's root list, and writes the file when the result reads back.
    private static ProjectFileEdit Write(string file, string section, bool inLegacy, List<Diagnostic> diagnostics, Func<string, int, string, string> change, string firstItem)
    {
        string? original = File.Exists(file) ? ReadText(file) : null;
        string newline = original == null ? Environment.NewLine : JsonText.NewlineOf(original);
        string list = "[\n  " + JsonText.Indent(firstItem, "  ", "\n") + "\n]";
        string text;
        if (original == null)
        {
            text = "{" + newline + "  " + Json.Quote(section) + ": " + JsonText.Indent(list, "  ", newline) + newline + "}" + newline;
        }
        else
        {
            int root = JsonText.SkipTrivia(original, 0);
            int open = root;
            bool hasList = inLegacy || (JsonText.FindMember(original, root, section, out _, out open, out _) && original[open] == '[');
            text = hasList ? change(original, open, newline) : JsonText.SetMember(original, root, section, list, newline);
        }

        ProjectSettings? parsed = inLegacy ? null : ProjectSettings.Parse(text, file);
        bool reads = parsed == null
            ? Reads(text)
            : !parsed.HasErrors && (section == "compile" ? parsed.DefinesCompile : parsed.DefinesBundles);
        if (!reads || text == original)
        {
            diagnostics.Add(new Diagnostic(DiagnosticSeverity.Error, DiagnosticCodes.ConfigInvalid, $"{Path.GetFileName(file)} could not be updated; add the entry by hand.", file));
            return new ProjectFileEdit(file, false, diagnostics);
        }

        File.WriteAllText(file, text, Utf8);
        return new ProjectFileEdit(file, true, diagnostics);
    }

    private static AssetKind KindOf(string file)
    {
        switch (Path.GetExtension(file).ToUpperInvariant())
        {
            case ".JS":
            case ".MJS":
            case ".CJS": return AssetKind.JavaScript;
            case ".CSS": return AssetKind.Css;
            default: return AssetKind.Unknown;
        }
    }

    private static string Starter(string newline) => string.Join(newline, new[]
    {
        "{",
        "  // Sass files to compile, each to one stylesheet.",
        "  \"compile\": [",
        "    // { \"inputFile\": \"Styles/site.scss\", \"outputFile\": \"wwwroot/css/site.css\" }",
        "  ],",
        string.Empty,
        "  // Files to join into one and minify, in the order listed.",
        "  \"bundles\": [",
        "    // { \"outputFileName\": \"wwwroot/js/site.min.js\", \"inputFiles\": [ \"wwwroot/js/one.js\", \"wwwroot/js/two.js\" ] }",
        "  ]",
        "}",
        string.Empty,
    });

    // The path below the folder, written with forward slashes; null when it is not below it.
    private static string? Relative(string directory, string path)
    {
        string prefix = directory.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? path.Substring(prefix.Length).Replace('\\', '/') : null;
    }

    private static bool Reads(string text)
    {
        try
        {
            return Json.Parse(text).AsArray() != null;
        }
        catch (JsonParseException)
        {
            return false;
        }
    }

    private static string ReadText(string file)
    {
        using var reader = new StreamReader(file, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }
}

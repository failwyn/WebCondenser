using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using WebCondenser.Internal;

namespace WebCondenser;

public sealed class CompileConfigResult
{
    internal CompileConfigResult(IReadOnlyList<CompileEntry> entries, IReadOnlyList<Diagnostic> diagnostics, string? sourceFile, ProjectSettings settings)
    {
        Entries = entries;
        Diagnostics = diagnostics;
        SourceFile = sourceFile;
        Settings = settings;
    }

    public IReadOnlyList<CompileEntry> Entries { get; }

    // Problems with the compile list; settings problems are on Settings.
    public IReadOnlyList<Diagnostic> Diagnostics { get; }

    // The file the entries were read from; null when the project has none.
    public string? SourceFile { get; }

    public ProjectSettings Settings { get; }

    public IEnumerable<Diagnostic> AllDiagnostics => Diagnostics.Concat(Settings.Diagnostics);

    public bool Success => !AllDiagnostics.Any(d => d.Severity == DiagnosticSeverity.Error);
}

// Reads the compile list, from webcondenser.json or from compilerconfig.json.
public static class CompileConfig
{
    public const string DefaultFileName = "compilerconfig.json";
    public const string DefaultsFileName = "compilerconfig.json.defaults";

    // Entries from webcondenser.json when it lists them, otherwise from compilerconfig.json.
    public static CompileConfigResult LoadProject(string projectDirectory)
    {
        string directory = Path.GetFullPath(projectDirectory);
        ProjectSettings settings = ProjectSettings.Load(directory);
        string legacy = Path.Combine(directory, DefaultFileName);
        var diagnostics = new List<Diagnostic>();

        if (settings.File != null && settings.CompileEntries != null)
        {
            if (File.Exists(legacy))
            {
                diagnostics.Add(new Diagnostic(
                    DiagnosticSeverity.Warning,
                    DiagnosticCodes.ConfigIgnored,
                    $"{DefaultFileName} is ignored because {ProjectSettings.FileName} lists the compile entries.",
                    legacy));
            }

            Dictionary<string, object?>? defaults = ReadDefaults(directory, settings, diagnostics);
            return new CompileConfigResult(ReadEntries(settings.CompileEntries, settings.File, defaults, diagnostics), diagnostics, settings.File, settings);
        }

        return File.Exists(legacy)
            ? Load(legacy, settings)
            : new CompileConfigResult(Array.Empty<CompileEntry>(), diagnostics, null, settings);
    }

    // Reads one compilerconfig.json.
    public static CompileConfigResult Load(string configFile)
    {
        configFile = Path.GetFullPath(configFile);
        return Load(configFile, ProjectSettings.Load(Path.GetDirectoryName(configFile)!));
    }

    private static CompileConfigResult Load(string configFile, ProjectSettings settings)
    {
        var diagnostics = new List<Diagnostic>();
        object? root;
        try
        {
            root = Json.Parse(ReadText(configFile));
        }
        catch (JsonParseException ex)
        {
            diagnostics.Add(new Diagnostic(DiagnosticSeverity.Error, DiagnosticCodes.ConfigInvalid, ex.Message, configFile, ex.Line, ex.Column));
            return new CompileConfigResult(Array.Empty<CompileEntry>(), diagnostics, configFile, settings);
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
        {
            diagnostics.Add(new Diagnostic(DiagnosticSeverity.Error, DiagnosticCodes.ConfigInvalid, ex.Message, configFile));
            return new CompileConfigResult(Array.Empty<CompileEntry>(), diagnostics, configFile, settings);
        }

        List<object?>? entries = root.AsArray();
        if (entries == null)
        {
            diagnostics.Add(new Diagnostic(DiagnosticSeverity.Error, DiagnosticCodes.ConfigInvalid, "The file must contain an array of compile entries.", configFile));
            return new CompileConfigResult(Array.Empty<CompileEntry>(), diagnostics, configFile, settings);
        }

        Dictionary<string, object?>? defaults = ReadDefaults(Path.GetDirectoryName(configFile)!, settings, diagnostics);
        return new CompileConfigResult(ReadEntries(entries, configFile, defaults, diagnostics), diagnostics, configFile, settings);
    }

    // "compileDefaults" from webcondenser.json, or else compilerconfig.json.defaults.
    private static Dictionary<string, object?>? ReadDefaults(string directory, ProjectSettings settings, List<Diagnostic> diagnostics)
    {
        if (settings.CompileDefaults != null)
        {
            return settings.CompileDefaults;
        }

        string file = Path.Combine(directory, DefaultsFileName);
        if (!File.Exists(file))
        {
            return null;
        }

        try
        {
            return Json.Parse(ReadText(file)).AsObject();
        }
        catch (JsonParseException ex)
        {
            diagnostics.Add(new Diagnostic(DiagnosticSeverity.Error, DiagnosticCodes.ConfigInvalid, ex.Message, file, ex.Line, ex.Column));
            return null;
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
        {
            diagnostics.Add(new Diagnostic(DiagnosticSeverity.Error, DiagnosticCodes.ConfigInvalid, ex.Message, file));
            return null;
        }
    }

    private static List<CompileEntry> ReadEntries(List<object?> entries, string configFile, Dictionary<string, object?>? defaults, List<Diagnostic> diagnostics)
    {
        Dictionary<string, object?>? sassDefaults = defaults?.Get("compilers").AsObject()?.Get("sass").AsObject();
        Dictionary<string, object?>? cssMinifier = defaults?.Get("minifiers").AsObject()?.Get("css").AsObject();

        var result = new List<CompileEntry>();
        for (int i = 0; i < entries.Count; i++)
        {
            Dictionary<string, object?>? entry = entries[i].AsObject();
            string? input = entry?.GetString("inputFile");
            string? output = entry?.GetString("outputFile");
            if (entry == null || string.IsNullOrWhiteSpace(input) || string.IsNullOrWhiteSpace(output))
            {
                diagnostics.Add(new Diagnostic(
                    DiagnosticSeverity.Error,
                    DiagnosticCodes.CompileEntryInvalid,
                    $"Compile entry {i + 1} needs both inputFile and outputFile.",
                    configFile));
                continue;
            }

            string? unusable = new[] { input!, output! }.FirstOrDefault(n => !PathUtil.IsUsableName(n));
            if (unusable != null)
            {
                diagnostics.Add(new Diagnostic(
                    DiagnosticSeverity.Error,
                    DiagnosticCodes.CompileEntryInvalid,
                    $"Compile entry {i + 1}: '{PathUtil.Printable(unusable)}' cannot be used as a file name.",
                    configFile));
                continue;
            }

            // The entry's own minify settings win; the defaults fill in what it leaves out.
            var minify = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            if (cssMinifier != null && output!.EndsWith(".css", StringComparison.OrdinalIgnoreCase))
            {
                foreach (KeyValuePair<string, object?> pair in cssMinifier)
                {
                    minify[pair.Key] = pair.Value;
                }
            }

            foreach (KeyValuePair<string, object?> pair in entry.Get("minify").AsObject() ?? new Dictionary<string, object?>())
            {
                minify[pair.Key] = pair.Value;
            }

            result.Add(new CompileEntry(
                configFile,
                input!,
                output!,
                new MinifySettings(minify),
                entry.Get("options").AsObject(),
                sassDefaults,
                sourceMap: AsBool(entry.Get("sourceMap"), false),
                includeInProject: AsBool(entry.Get("includeInProject"), true),
                outputUtf8Identifier: AsBool(entry.Get("outputUTF8Identifier"), true)));
        }

        return result;
    }

    private static bool AsBool(object? value, bool defaultValue)
    {
        if (value is bool b)
        {
            return b;
        }

        return value is string s && bool.TryParse(s, out bool parsed) ? parsed : defaultValue;
    }

    private static string ReadText(string file)
    {
        using var reader = new StreamReader(file, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }
}

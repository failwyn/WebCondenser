using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using WebCondenser.Internal;

namespace WebCondenser;

public sealed class BundleConfigResult
{
    internal BundleConfigResult(IReadOnlyList<Bundle> bundles, IReadOnlyList<Diagnostic> diagnostics, string? sourceFile, ProjectSettings settings)
    {
        Bundles = bundles;
        Diagnostics = diagnostics;
        SourceFile = sourceFile;
        Settings = settings;
    }

    public IReadOnlyList<Bundle> Bundles { get; }

    // Problems with the bundle list; settings problems are on Settings.
    public IReadOnlyList<Diagnostic> Diagnostics { get; }

    // The file the bundles were read from; null when the project has none.
    public string? SourceFile { get; }

    public ProjectSettings Settings { get; }

    public IEnumerable<Diagnostic> AllDiagnostics => Diagnostics.Concat(Settings.Diagnostics);

    public bool Success => !AllDiagnostics.Any(d => d.Severity == DiagnosticSeverity.Error);
}

// Reads the bundle list, from webcondenser.json or from bundleconfig.json.
public static class BundleConfig
{
    public const string DefaultFileName = "bundleconfig.json";

    // Bundles from webcondenser.json when it lists them, otherwise from bundleconfig.json.
    public static BundleConfigResult LoadProject(string projectDirectory)
    {
        string directory = Path.GetFullPath(projectDirectory);
        ProjectSettings settings = ProjectSettings.Load(directory);
        string legacy = Path.Combine(directory, DefaultFileName);

        if (settings.File != null && settings.BundleEntries != null)
        {
            var diagnostics = new List<Diagnostic>();
            if (File.Exists(legacy))
            {
                diagnostics.Add(new Diagnostic(
                    DiagnosticSeverity.Warning,
                    DiagnosticCodes.ConfigIgnored,
                    $"{DefaultFileName} is ignored because {ProjectSettings.FileName} lists the bundles.",
                    legacy));
            }

            return new BundleConfigResult(ReadEntries(settings.BundleEntries, settings.File, diagnostics), diagnostics, settings.File, settings);
        }

        return File.Exists(legacy)
            ? Load(legacy, settings)
            : new BundleConfigResult(Array.Empty<Bundle>(), Array.Empty<Diagnostic>(), null, settings);
    }

    // Reads one bundleconfig.json or webcondenser.json.
    public static BundleConfigResult Load(string configFile)
    {
        configFile = Path.GetFullPath(configFile);
        ProjectSettings settings = ProjectSettings.Load(Path.GetDirectoryName(configFile)!);
        if (!string.Equals(Path.GetFileName(configFile), ProjectSettings.FileName, StringComparison.OrdinalIgnoreCase))
        {
            return Load(configFile, settings);
        }

        var diagnostics = new List<Diagnostic>();
        if (settings.File == null)
        {
            diagnostics.Add(new Diagnostic(DiagnosticSeverity.Error, DiagnosticCodes.ConfigInvalid, "The file was not found.", configFile));
        }

        IReadOnlyList<Bundle> bundles = settings.BundleEntries == null
            ? Array.Empty<Bundle>()
            : ReadEntries(settings.BundleEntries, configFile, diagnostics);
        return new BundleConfigResult(bundles, diagnostics, configFile, settings);
    }

    public static BundleConfigResult Parse(string json, string configFile)
    {
        configFile = Path.GetFullPath(configFile);
        return Parse(json, configFile, ProjectSettings.Load(Path.GetDirectoryName(configFile)!));
    }

    private static BundleConfigResult Load(string configFile, ProjectSettings settings)
    {
        string json;
        try
        {
            using var reader = new StreamReader(configFile, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            json = reader.ReadToEnd();
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
        {
            return new BundleConfigResult(
                Array.Empty<Bundle>(),
                new[] { new Diagnostic(DiagnosticSeverity.Error, DiagnosticCodes.ConfigInvalid, ex.Message, configFile) },
                configFile,
                settings);
        }

        return Parse(json, configFile, settings);
    }

    private static BundleConfigResult Parse(string json, string configFile, ProjectSettings settings)
    {
        var diagnostics = new List<Diagnostic>();

        object? root;
        try
        {
            root = Json.Parse(json);
        }
        catch (JsonParseException ex)
        {
            diagnostics.Add(new Diagnostic(DiagnosticSeverity.Error, DiagnosticCodes.ConfigInvalid, ex.Message, configFile, ex.Line, ex.Column));
            return new BundleConfigResult(Array.Empty<Bundle>(), diagnostics, configFile, settings);
        }

        List<object?>? entries = root.AsArray();
        if (entries == null)
        {
            diagnostics.Add(new Diagnostic(DiagnosticSeverity.Error, DiagnosticCodes.ConfigInvalid, "The file must contain an array of bundles.", configFile));
            return new BundleConfigResult(Array.Empty<Bundle>(), diagnostics, configFile, settings);
        }

        return new BundleConfigResult(ReadEntries(entries, configFile, diagnostics), diagnostics, configFile, settings);
    }

    private static List<Bundle> ReadEntries(List<object?> entries, string configFile, List<Diagnostic> diagnostics)
    {
        var bundles = new List<Bundle>();
        for (int i = 0; i < entries.Count; i++)
        {
            Dictionary<string, object?>? entry = entries[i].AsObject();
            string? output = entry?.GetString("outputFileName");
            if (entry == null || string.IsNullOrWhiteSpace(output))
            {
                diagnostics.Add(new Diagnostic(
                    DiagnosticSeverity.Error,
                    DiagnosticCodes.BundleInvalid,
                    $"Bundle {i + 1} has no outputFileName.",
                    configFile));
                continue;
            }

            List<string> inputs = (entry.Get("inputFiles").AsArray() ?? new List<object?>())
                .OfType<string>()
                .Where(s => s.Length > 0)
                .ToList();

            string? unusable = new[] { output! }.Concat(inputs).FirstOrDefault(n => !PathUtil.IsUsableName(n));
            if (unusable != null)
            {
                diagnostics.Add(new Diagnostic(
                    DiagnosticSeverity.Error,
                    DiagnosticCodes.BundleInvalid,
                    $"Bundle {i + 1}: '{PathUtil.Printable(unusable)}' cannot be used as a file name.",
                    configFile));
                continue;
            }

            bundles.Add(new Bundle(
                configFile,
                output!,
                inputs,
                new MinifySettings(entry.Get("minify").AsObject()),
                sourceMap: AsBool(entry.Get("sourceMap"), false),
                sourceMapRootPath: entry.GetString("sourceMapRootPath"),
                ignoreAllErrors: AsBool(entry.Get("ignoreAllErrors"), false),
                includeInProject: AsBool(entry.Get("includeInProject"), true)));
        }

        return bundles;
    }

    private static bool AsBool(object? value, bool defaultValue)
    {
        if (value is bool b)
        {
            return b;
        }

        return value is string s && bool.TryParse(s, out bool parsed) ? parsed : defaultValue;
    }
}

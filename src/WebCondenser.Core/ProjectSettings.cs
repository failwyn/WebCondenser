using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using WebCondenser.Engines;
using WebCondenser.Internal;

namespace WebCondenser;

// Optional webcondenser.json: engine pins, default target, and bundle and compile entries.
public sealed class ProjectSettings
{
    public const string FileName = "webcondenser.json";

    private static readonly string[] KnownEngines = { "esbuild", "sass", "lightningcss" };

    private readonly Dictionary<string, string> _engines = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    private readonly List<Diagnostic> _diagnostics = new List<Diagnostic>();

    private ProjectSettings(string? file)
    {
        File = file;
    }

    // Null when the project has no settings file.
    public string? File { get; }

    public IReadOnlyDictionary<string, string> Engines => _engines;

    // Default esbuild target for bundles that do not set minify.target.
    public string? Target { get; private set; }

    // What minifies stylesheets that do not set minify.engine: "esbuild" or "lightningcss".
    public string? CssMinifier { get; private set; }

    // True when the file lists the bundles itself.
    public bool DefinesBundles => BundleEntries != null;

    // True when the file lists the compile entries itself.
    public bool DefinesCompile => CompileEntries != null;

    public bool DefinesCompileDefaults => CompileDefaults != null;

    public IReadOnlyList<Diagnostic> Diagnostics => _diagnostics;

    public bool HasErrors => _diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error);

    internal List<object?>? BundleEntries { get; private set; }

    internal List<object?>? CompileEntries { get; private set; }

    internal Dictionary<string, object?>? CompileDefaults { get; private set; }

    // Checks the shape only; esbuild decides whether it knows the names.
    public static bool IsValidTarget(string target) => EsbuildSettings.IsValidTarget(target);

    public string? GetEngineVersion(EngineKind kind) =>
        _engines.TryGetValue(EngineManifest.DirectoryName(kind), out string? version) ? version : null;

    public static ProjectSettings Load(string directory)
    {
        string file = Path.Combine(Path.GetFullPath(directory), FileName);
        if (!System.IO.File.Exists(file))
        {
            return new ProjectSettings(null);
        }

        try
        {
            using var reader = new StreamReader(file, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            return Parse(reader.ReadToEnd(), file);
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
        {
            var settings = new ProjectSettings(file);
            settings.Error(ex.Message);
            return settings;
        }
    }

    public static ProjectSettings Parse(string json, string file)
    {
        var settings = new ProjectSettings(Path.GetFullPath(file));

        Dictionary<string, object?>? root;
        try
        {
            root = Json.Parse(json).AsObject();
        }
        catch (JsonParseException ex)
        {
            settings._diagnostics.Add(new Diagnostic(DiagnosticSeverity.Error, DiagnosticCodes.SettingsInvalid, ex.Message, settings.File, ex.Line, ex.Column));
            return settings;
        }

        if (root == null)
        {
            settings.Error("The file must contain an object.");
            return settings;
        }

        if (root.TryGetValue("engines", out object? enginesValue) && enginesValue != null)
        {
            Dictionary<string, object?>? engines = enginesValue.AsObject();
            if (engines == null)
            {
                settings.Error("'engines' must be an object such as { \"esbuild\": \"0.28.2\" }.");
            }
            else
            {
                foreach (KeyValuePair<string, object?> engine in engines)
                {
                    if (!KnownEngines.Contains(engine.Key, StringComparer.OrdinalIgnoreCase))
                    {
                        settings._diagnostics.Add(new Diagnostic(
                            DiagnosticSeverity.Warning,
                            DiagnosticCodes.SettingsInvalid,
                            $"Unknown engine '{engine.Key}' was ignored.",
                            settings.File));
                    }
                    else if (engine.Value is string version && EngineManifest.IsValidVersion(version))
                    {
                        settings._engines[engine.Key] = version;
                    }
                    else
                    {
                        settings.Error($"The version for '{engine.Key}' must be an exact version such as \"0.28.2\".");
                    }
                }
            }
        }

        if (root.TryGetValue("target", out object? targetValue) && targetValue != null)
        {
            if (targetValue is string target && EsbuildSettings.IsValidTarget(target))
            {
                settings.Target = target;
            }
            else
            {
                settings.Error("'target' must be a value such as \"es2017\".");
            }
        }

        if (root.TryGetValue("cssMinifier", out object? minifier) && minifier != null)
        {
            if (minifier is string name && Internal.CssMinifier.IsKnown(name))
            {
                settings.CssMinifier = name;
            }
            else
            {
                settings.Error("'cssMinifier' must be \"esbuild\" or \"lightningcss\".");
            }
        }

        if (root.TryGetValue("bundles", out object? bundles) && bundles != null)
        {
            settings.BundleEntries = bundles.AsArray();
            if (settings.BundleEntries == null)
            {
                settings.Error($"'bundles' must be an array, in the same format as {BundleConfig.DefaultFileName}.");
            }
        }

        if (root.TryGetValue("compile", out object? compile) && compile != null)
        {
            settings.CompileEntries = compile.AsArray();
            if (settings.CompileEntries == null)
            {
                settings.Error("'compile' must be an array, in the same format as compilerconfig.json.");
            }
        }

        if (root.TryGetValue("compileDefaults", out object? defaults) && defaults != null)
        {
            settings.CompileDefaults = defaults.AsObject();
            if (settings.CompileDefaults == null)
            {
                settings.Error("'compileDefaults' must be an object, in the same format as compilerconfig.json.defaults.");
            }
        }

        return settings;
    }

    private void Error(string message) =>
        _diagnostics.Add(new Diagnostic(DiagnosticSeverity.Error, DiagnosticCodes.SettingsInvalid, message, File));
}

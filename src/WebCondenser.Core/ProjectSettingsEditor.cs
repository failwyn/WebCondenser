using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using WebCondenser.Engines;
using WebCondenser.Internal;

namespace WebCondenser;

// The settings of webcondenser.json a host lets the user choose; null means not set.
public sealed class ProjectSettingsValues
{
    public string? EsbuildVersion { get; set; }

    public string? SassVersion { get; set; }

    public string? LightningCssVersion { get; set; }

    public string? Target { get; set; }

    // "esbuild" or "lightningcss"; null leaves the choice to the default, esbuild.
    public string? CssMinifier { get; set; }
}

public sealed class ProjectFileEdit
{
    internal ProjectFileEdit(string file, bool changed, IReadOnlyList<Diagnostic> diagnostics)
    {
        File = file;
        Changed = changed;
        Diagnostics = diagnostics;
    }

    public string File { get; }

    // False when the file already said the same.
    public bool Changed { get; }

    public IReadOnlyList<Diagnostic> Diagnostics { get; }

    public bool Success => !Diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error);
}

// Writes the engine pins, default target and CSS minifier into webcondenser.json, leaving the rest of the file as written.
public static class ProjectSettingsEditor
{
    private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);

    public static ProjectSettingsValues Read(ProjectSettings settings) => new ProjectSettingsValues
    {
        EsbuildVersion = settings.GetEngineVersion(EngineKind.Esbuild),
        SassVersion = settings.GetEngineVersion(EngineKind.Sass),
        LightningCssVersion = settings.GetEngineVersion(EngineKind.LightningCss),
        Target = settings.Target,
        CssMinifier = settings.CssMinifier,
    };

    public static ProjectFileEdit Save(string projectDirectory, ProjectSettingsValues values)
    {
        string file = Path.Combine(Path.GetFullPath(projectDirectory), ProjectSettings.FileName);
        var diagnostics = new List<Diagnostic>();
        string? esbuild = Clean(values.EsbuildVersion);
        string? sass = Clean(values.SassVersion);
        string? lightning = Clean(values.LightningCssVersion);
        string? target = Clean(values.Target);
        string? minifier = Clean(values.CssMinifier);

        foreach (string? version in new[] { esbuild, sass, lightning })
        {
            if (version != null && !EngineManifest.IsValidVersion(version))
            {
                diagnostics.Add(Error(file, $"'{version}' is not an exact version such as 0.28.2."));
            }
        }

        if (target != null && !ProjectSettings.IsValidTarget(target))
        {
            diagnostics.Add(Error(file, $"'{target}' is not a target; use for example es2020 or chrome100,firefox100."));
        }

        if (minifier != null && !CssMinifier.IsKnown(minifier))
        {
            diagnostics.Add(Error(file, $"'{minifier}' is not a minifier; use esbuild or lightningcss."));
        }

        if (diagnostics.Count > 0)
        {
            return new ProjectFileEdit(file, false, diagnostics);
        }

        try
        {
            string? original = File.Exists(file) ? ReadText(file) : null;
            if (original == null && esbuild == null && sass == null && lightning == null && target == null && minifier == null)
            {
                return new ProjectFileEdit(file, false, diagnostics);
            }

            if (original != null)
            {
                ProjectSettings existing = ProjectSettings.Parse(original, file);
                if (existing.HasErrors)
                {
                    return new ProjectFileEdit(file, false, existing.Diagnostics);
                }
            }

            string newline = original == null ? Environment.NewLine : JsonText.NewlineOf(original);
            string text = original ?? "{" + newline + "}" + newline;

            text = JsonText.SetMember(text, JsonText.SkipTrivia(text, 0), "target", target == null ? null : Json.Quote(target), newline, addFirst: true);
            text = JsonText.SetMember(text, JsonText.SkipTrivia(text, 0), "cssMinifier", minifier == null ? null : Json.Quote(minifier), newline, addFirst: true);
            text = SetEngine(text, "esbuild", esbuild, newline);
            text = SetEngine(text, "sass", sass, newline);
            text = SetEngine(text, "lightningcss", lightning, newline);
            if (text == original)
            {
                return new ProjectFileEdit(file, false, diagnostics);
            }

            // Check that the result reads back as asked before writing it.
            ProjectSettings check = ProjectSettings.Parse(text, file);
            bool asAsked = check.GetEngineVersion(EngineKind.Esbuild) == esbuild && check.GetEngineVersion(EngineKind.Sass) == sass
                && check.GetEngineVersion(EngineKind.LightningCss) == lightning && check.Target == target && check.CssMinifier == minifier;
            if (check.HasErrors || !asAsked)
            {
                diagnostics.AddRange(check.Diagnostics);
                diagnostics.Add(Error(file, $"{ProjectSettings.FileName} could not be updated; change it by hand."));
                return new ProjectFileEdit(file, false, diagnostics);
            }

            File.WriteAllText(file, text, Utf8);
            return new ProjectFileEdit(file, true, diagnostics);
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
        {
            diagnostics.Add(new Diagnostic(DiagnosticSeverity.Error, DiagnosticCodes.WriteFailed, ex.Message, file));
            return new ProjectFileEdit(file, false, diagnostics);
        }
    }

    private static string SetEngine(string text, string name, string? version, string newline)
    {
        int root = JsonText.SkipTrivia(text, 0);
        string? value = version == null ? null : Json.Quote(version);
        if (!JsonText.FindMember(text, root, "engines", out _, out int engines, out _) || text[engines] != '{')
        {
            return value == null ? text : JsonText.SetMember(text, root, "engines", "{ " + Json.Quote(name) + ": " + value + " }", newline, addFirst: true);
        }

        text = JsonText.SetMember(text, engines, name, value, newline);
        return JsonText.IsEmptyObject(text, engines) ? JsonText.SetMember(text, root, "engines", null, newline) : text;
    }

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value!.Trim();

    private static Diagnostic Error(string file, string message) =>
        new Diagnostic(DiagnosticSeverity.Error, DiagnosticCodes.SettingsInvalid, message, file);

    private static string ReadText(string file)
    {
        using var reader = new StreamReader(file, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }
}

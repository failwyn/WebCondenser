using System;
using System.Collections.Generic;
using System.Linq;

namespace WebCondenser.Internal;

// The Sass options of a compile entry, as command-line flags.
internal sealed class SassOptions
{
    private static readonly char[] ListSeparators = { ';', ',' };

    public bool SourceMap { get; private set; }

    public bool AbsoluteSourceMapUrls { get; private set; }

    public bool EmbedSources { get; private set; } = true;

    public bool QuietDeps { get; private set; } = true;

    public bool Compressed { get; private set; }

    public bool RelativeUrls { get; private set; } = true;

    public List<string> LoadPaths { get; } = new List<string>();

    public static SassOptions FromEntry(CompileEntry entry, ICollection<Diagnostic>? diagnostics)
    {
        var options = new SassOptions
        {
            SourceMap = entry.SourceMap || IsTrue(entry.GetOption("sourceMap"), false),
            EmbedSources = IsTrue(entry.GetOption("embedSources"), true),
            AbsoluteSourceMapUrls = string.Equals(entry.GetOption("sourceMapUrls"), "absolute", StringComparison.OrdinalIgnoreCase),
        };

        // Only the entry itself can turn these two off.
        options.QuietDeps = !entry.Options.ContainsKey("quietDeps") || IsTrue(entry.GetOption("quietDeps"), true);
        options.RelativeUrls = !entry.Options.ContainsKey("relativeUrls") || IsTrue(entry.GetOption("relativeUrls"), true);

        string? style = entry.GetOption("style");
        if (string.Equals(style, "compressed", StringComparison.OrdinalIgnoreCase))
        {
            options.Compressed = true;
        }
        else if (!string.IsNullOrEmpty(style) && !string.Equals(style, "expanded", StringComparison.OrdinalIgnoreCase))
        {
            Warn(entry, diagnostics, $"style '{style}' is not supported; 'expanded' was used.");
        }

        options.LoadPaths.AddRange((entry.GetOption("loadPaths") ?? string.Empty)
            .Split(ListSeparators, StringSplitOptions.RemoveEmptyEntries)
            .Select(p => p.Trim())
            .Where(p => p.Length > 0));

        if (!string.IsNullOrWhiteSpace(entry.GetOption("autoPrefix")))
        {
            Warn(entry, diagnostics, "the 'autoPrefix' option is not supported; no vendor prefixes were added.");
        }

        return options;
    }

    public IEnumerable<string> ToArguments()
    {
        if (SourceMap)
        {
            yield return "--embed-source-map";
            yield return "--source-map-urls=" + (AbsoluteSourceMapUrls ? "absolute" : "relative");
            if (EmbedSources)
            {
                yield return "--embed-sources";
            }
        }
        else
        {
            yield return "--no-source-map";
        }

        yield return "--quiet";
        if (QuietDeps)
        {
            yield return "--quiet-deps";
        }

        yield return "--style=" + (Compressed ? "compressed" : "expanded");
        foreach (string path in LoadPaths)
        {
            yield return "--load-path=" + path;
        }

        yield return "--no-error-css";
        yield return "--no-color";
        yield return "--no-unicode";
    }

    private static bool IsTrue(string? value, bool defaultValue) =>
        bool.TryParse(value, out bool parsed) ? parsed : defaultValue;

    private static void Warn(CompileEntry entry, ICollection<Diagnostic>? diagnostics, string message) =>
        diagnostics?.Add(new Diagnostic(
            DiagnosticSeverity.Warning,
            DiagnosticCodes.OptionNotSupported,
            $"{entry.OutputFile}: {message}",
            entry.ConfigFile));
}

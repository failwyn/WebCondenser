using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace WebCondenser.Internal;

// Translates a bundle's "minify" options into esbuild flags.
internal sealed class EsbuildSettings
{
    // esnext leaves the author's syntax as written; a lower target makes esbuild rewrite it.
    public const string DefaultTarget = "esnext";

    private static readonly Regex TargetPattern = new Regex(@"^[A-Za-z0-9.]+(,[A-Za-z0-9.]+)*\z", RegexOptions.CultureInvariant);

    public bool MinifyWhitespace { get; private set; } = true;

    public bool MinifyIdentifiers { get; private set; } = true;

    public bool MinifySyntax { get; private set; } = true;

    public bool EscapeNonAscii { get; private set; }

    public bool KeepLegalComments { get; private set; } = true;

    public string Target { get; private set; } = DefaultTarget;

    public static bool IsValidTarget(string target) => TargetPattern.IsMatch(target);

    public static EsbuildSettings FromBundle(Bundle bundle, string? defaultTarget, ICollection<Diagnostic>? diagnostics)
    {
        MinifySettings minify = bundle.Minify;
        var settings = new EsbuildSettings();

        string target = minify.GetString("target") ?? defaultTarget ?? DefaultTarget;
        if (IsValidTarget(target))
        {
            settings.Target = target;
        }
        else
        {
            Warn(bundle, diagnostics, $"'{target}' is not a valid target; '{DefaultTarget}' was used.");
        }

        string outputMode = minify.GetString("outputMode") ?? "singleLine";
        if (string.Equals(outputMode, "multipleLines", StringComparison.OrdinalIgnoreCase))
        {
            settings.MinifyWhitespace = false;
            if (minify.Has("indent") || minify.Has("indentSize"))
            {
                Warn(bundle, diagnostics, "The 'indent' and 'indentSize' options are not supported; output is indented with two spaces.");
            }
        }

        if (bundle.Kind == AssetKind.Css)
        {
            // Class names and custom properties are never renamed.
            settings.MinifyIdentifiers = false;

            string commentMode = minify.GetString("commentMode") ?? "important";
            if (string.Equals(commentMode, "none", StringComparison.OrdinalIgnoreCase))
            {
                settings.KeepLegalComments = false;
            }
            else if (!string.Equals(commentMode, "important", StringComparison.OrdinalIgnoreCase))
            {
                Warn(bundle, diagnostics, $"commentMode '{commentMode}' is not supported; only important (/*! */) comments are kept.");
            }

            if (minify.Has("colorNames"))
            {
                Warn(bundle, diagnostics, "The 'colorNames' option is not supported; the shortest form of each color is used.");
            }
        }
        else
        {
            settings.MinifyIdentifiers = minify.GetBool("renameLocals", true);
            settings.EscapeNonAscii = minify.GetBool("alwaysEscapeNonAscii", false);
            settings.KeepLegalComments = minify.GetBool("preserveImportantComments", true);
        }

        return settings;
    }

    public IEnumerable<string> ToArguments()
    {
        if (MinifyWhitespace)
        {
            yield return "--minify-whitespace";
        }

        if (MinifyIdentifiers)
        {
            yield return "--minify-identifiers";
        }

        if (MinifySyntax)
        {
            yield return "--minify-syntax";
        }

        yield return "--target=" + Target;
        yield return "--charset=" + (EscapeNonAscii ? "ascii" : "utf8");
        yield return "--legal-comments=" + (KeepLegalComments ? "inline" : "none");
    }

    private static void Warn(Bundle bundle, ICollection<Diagnostic>? diagnostics, string message) =>
        diagnostics?.Add(new Diagnostic(
            DiagnosticSeverity.Warning,
            DiagnosticCodes.OptionNotSupported,
            $"{bundle.OutputFileName}: {message}",
            bundle.ConfigFile));
}

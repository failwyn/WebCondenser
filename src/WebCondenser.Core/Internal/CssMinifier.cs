using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace WebCondenser.Internal;

// Which program minifies a stylesheet: esbuild unless the bundle or the project asks for Lightning CSS.
internal static class CssMinifier
{
    public const string Esbuild = "esbuild";
    public const string LightningCss = "lightningcss";

    private static readonly Regex Browser = new Regex(@"^(chrome|edge|firefox|safari|ios|opera|ie)(\d+(?:\.\d+)*)$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    public static bool IsKnown(string name) =>
        string.Equals(name, Esbuild, StringComparison.OrdinalIgnoreCase) || string.Equals(name, LightningCss, StringComparison.OrdinalIgnoreCase);

    // The bundle's own "engine" wins over the project's "cssMinifier"; scripts always go to esbuild.
    public static bool UsesLightningCss(Bundle bundle, ProjectSettings settings, ICollection<Diagnostic>? diagnostics)
    {
        string? own = bundle.Minify.GetString("engine");
        string choice = own ?? settings.CssMinifier ?? Esbuild;
        if (!IsKnown(choice))
        {
            Warn(bundle, diagnostics, $"minify engine '{choice}' is not known; esbuild was used.");
            return false;
        }

        if (!string.Equals(choice, LightningCss, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (bundle.Kind != AssetKind.Css)
        {
            if (own != null)
            {
                Warn(bundle, diagnostics, "Lightning CSS minifies stylesheets only; esbuild was used.");
            }

            return false;
        }

        return true;
    }

    // A target such as chrome100,safari15 as the browser list Lightning CSS reads; null when it names no browser.
    public static string? ToBrowsers(string target)
    {
        string[] browsers = target.Split(',')
            .Select(t => Browser.Match(t.Trim()))
            .Where(m => m.Success)
            .Select(m => (m.Groups[1].Value.Equals("ios", StringComparison.OrdinalIgnoreCase) ? "ios_saf" : m.Groups[1].Value.ToLowerInvariant()) + " " + m.Groups[2].Value)
            .ToArray();
        return browsers.Length == 0 ? null : string.Join(", ", browsers);
    }

    private static void Warn(Bundle bundle, ICollection<Diagnostic>? diagnostics, string message) =>
        diagnostics?.Add(new Diagnostic(DiagnosticSeverity.Warning, DiagnosticCodes.OptionNotSupported, $"{bundle.OutputFileName}: {message}", bundle.ConfigFile));
}

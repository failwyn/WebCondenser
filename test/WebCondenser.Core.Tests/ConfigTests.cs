using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using WebCondenser.Internal;

namespace WebCondenser.Tests;

[TestClass]
public class ConfigTests
{
    private static string ConfigPath => Path.Combine(Path.GetTempPath(), "wc-config", "bundleconfig.json");

    [TestMethod]
    public void Reads_a_typical_config()
    {
        const string Json = @"[
  // JS
  {
    ""outputFileName"": ""wwwroot/lib/all.js"",
    ""inputFiles"": [
      // in required order
      ""wwwroot/lib/a.js"",
      ""wwwroot/lib/b.js"",
    ],
    ""minify"": { ""enabled"": true, ""commentMode"": ""none"" },
    ""ignoreAllErrors"": true
  },
  {
    ""outputFileName"": ""wwwroot/css/site.min.css"",
    ""inputFiles"": [ ""wwwroot/css/site.css"" ],
    ""sourceMap"": true,
    ""sourceMapRootPath"": ""/src/""
  }
]";

        BundleConfigResult result = BundleConfig.Parse(Json, ConfigPath);

        Assert.IsTrue(result.Success);
        Assert.HasCount(2, result.Bundles);

        Bundle js = result.Bundles[0];
        Assert.AreEqual(AssetKind.JavaScript, js.Kind);
        Assert.HasCount(2, js.InputFiles);
        Assert.IsTrue(js.IgnoreAllErrors);
        Assert.IsFalse(js.SourceMap);
        Assert.IsFalse(js.OutputIsMinFile);
        Assert.AreEqual("none", js.Minify.GetString("commentMode"));
        Assert.AreEqual(Path.Combine(Path.GetDirectoryName(ConfigPath)!, "wwwroot", "lib", "all.min.js"), js.MinFile);

        Bundle css = result.Bundles[1];
        Assert.AreEqual(AssetKind.Css, css.Kind);
        Assert.IsTrue(css.Minify.Enabled, "minification is on unless turned off");
        Assert.IsTrue(css.IncludeInProject);
        Assert.IsTrue(css.SourceMap);
        Assert.AreEqual("/src/", css.SourceMapRootPath);
        Assert.IsTrue(css.OutputIsMinFile);
        Assert.AreEqual(css.OutputFile, css.MinFile);
    }

    [TestMethod]
    public void Minify_stays_enabled_when_only_other_options_are_set()
    {
        BundleConfigResult result = BundleConfig.Parse(@"[{ ""outputFileName"": ""a.js"", ""inputFiles"": [""b.js""], ""minify"": { ""renameLocals"": false } }]", ConfigPath);

        Assert.IsTrue(result.Bundles[0].Minify.Enabled);
        Assert.IsFalse(result.Bundles[0].Minify.GetBool("renameLocals", true));
    }

    [TestMethod]
    public void A_bundle_without_an_output_is_an_error_but_the_rest_load()
    {
        BundleConfigResult result = BundleConfig.Parse(@"[{ ""inputFiles"": [""a.js""] }, { ""outputFileName"": ""ok.js"", ""inputFiles"": [""a.js""] }]", ConfigPath);

        Assert.IsFalse(result.Success);
        Assert.HasCount(1, result.Bundles);
        Assert.AreEqual(DiagnosticCodes.BundleInvalid, result.Diagnostics.Single().Code);
    }

    [TestMethod]
    public void Broken_json_is_reported_with_its_position()
    {
        BundleConfigResult result = BundleConfig.Parse("[\n  { \"outputFileName\": }\n]", ConfigPath);

        Diagnostic error = result.Diagnostics.Single();
        Assert.AreEqual(DiagnosticSeverity.Error, error.Severity);
        Assert.AreEqual(DiagnosticCodes.ConfigInvalid, error.Code);
        Assert.AreEqual(2, error.Line);
        StringAssert.EndsWith(error.File, "bundleconfig.json");
    }

    [TestMethod]
    public void A_config_that_is_not_an_array_is_an_error()
    {
        Assert.IsFalse(BundleConfig.Parse(@"{ ""outputFileName"": ""a.js"" }", ConfigPath).Success);
    }

    [TestMethod]
    public void A_missing_config_file_is_an_error()
    {
        Assert.IsFalse(BundleConfig.Load(Path.Combine(Path.GetTempPath(), "wc-config", "nope", "bundleconfig.json")).Success);
    }

    [TestMethod]
    [DataRow("site.js", "site.min.js")]
    [DataRow("site.min.js", "site.min.js")]
    [DataRow("Site.MIN.css", "Site.MIN.css")]
    [DataRow("a.b.css", "a.b.min.css")]
    [DataRow("noext", "noext.min")]
    public void Min_file_names(string file, string expected)
    {
        Assert.AreEqual(expected, Bundle.GetMinFileName(file));
    }

    [TestMethod]
    public void Diagnostics_format_like_msbuild()
    {
        var diagnostic = new Diagnostic(DiagnosticSeverity.Error, "WC2001", "Unexpected \"=\"", @"C:\app\js\bad.js", 2, 9);

        Assert.AreEqual(@"C:\app\js\bad.js(2,9): error WC2001: Unexpected ""=""", diagnostic.ToString());
    }

    [TestMethod]
    public void Default_options_map_to_full_minification()
    {
        var diagnostics = new List<Diagnostic>();
        EsbuildSettings settings = EsbuildSettings.FromBundle(new Bundle(ConfigPath, "a.js", new[] { "b.js" }), null, diagnostics);

        CollectionAssert.AreEqual(
            new[] { "--minify-whitespace", "--minify-identifiers", "--minify-syntax", "--target=esnext", "--charset=utf8", "--legal-comments=inline" },
            settings.ToArguments().ToArray());
        Assert.IsEmpty(diagnostics);
    }

    [TestMethod]
    public void Script_options_are_translated()
    {
        var minify = new MinifySettings(new Dictionary<string, object?>
        {
            ["renameLocals"] = false,
            ["alwaysEscapeNonAscii"] = true,
            ["preserveImportantComments"] = false,
            ["outputMode"] = "multipleLines",
            ["target"] = "es2020",
            ["commentMode"] = "none",
            ["termSemicolons"] = true,
            ["evalTreatment"] = "makeAllSafe",
        });
        var diagnostics = new List<Diagnostic>();

        EsbuildSettings settings = EsbuildSettings.FromBundle(new Bundle(ConfigPath, "a.js", new[] { "b.js" }, minify), null, diagnostics);

        CollectionAssert.AreEqual(
            new[] { "--minify-syntax", "--target=es2020", "--charset=ascii", "--legal-comments=none" },
            settings.ToArguments().ToArray());
        Assert.IsEmpty(diagnostics, "options that need no action are accepted quietly");
    }

    [TestMethod]
    public void Stylesheet_options_are_translated()
    {
        var minify = new MinifySettings(new Dictionary<string, object?> { ["commentMode"] = "none" });

        EsbuildSettings settings = EsbuildSettings.FromBundle(new Bundle(ConfigPath, "a.css", new[] { "b.css" }, minify), "es2019", null);

        CollectionAssert.AreEqual(
            new[] { "--minify-whitespace", "--minify-syntax", "--target=es2019", "--charset=utf8", "--legal-comments=none" },
            settings.ToArguments().ToArray());
    }

    [TestMethod]
    public void Options_that_cannot_be_honoured_produce_warnings()
    {
        var minify = new MinifySettings(new Dictionary<string, object?>
        {
            ["commentMode"] = "all",
            ["colorNames"] = "strict",
            ["outputMode"] = "multipleLines",
            ["indentSize"] = 4L,
            ["target"] = "es2017 --bundle",
        });
        var diagnostics = new List<Diagnostic>();

        EsbuildSettings settings = EsbuildSettings.FromBundle(new Bundle(ConfigPath, "a.css", new[] { "b.css" }, minify), null, diagnostics);

        Assert.HasCount(4, diagnostics);
        Assert.IsTrue(diagnostics.All(d => d.Severity == DiagnosticSeverity.Warning && d.Code == DiagnosticCodes.OptionNotSupported));
        Assert.AreEqual("esnext", settings.Target, "a target that could smuggle in extra flags is rejected");
    }
}

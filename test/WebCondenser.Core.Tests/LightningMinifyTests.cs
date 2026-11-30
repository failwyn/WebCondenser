using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using WebCondenser.Engines;
using WebCondenser.Internal;

namespace WebCondenser.Tests;

[TestClass]
public class LightningMinifyTests
{
    private const string First = ".a { color: #ff0000; }\n/*! licence of the first */\n.b {\n  margin: 0px;\n}\n";
    private const string Second = "/* plain comment */\n.c { color: blue; }\n";

    private static readonly string ConfigFile = Path.Combine(Path.GetTempPath(), "wc-minifier", "bundleconfig.json");

    private static ProjectSettings Settings(string json) => ProjectSettings.Parse(json, Path.Combine(Path.GetTempPath(), "wc-minifier", "webcondenser.json"));

    private static Bundle NewBundle(string output, string? engine = null, string config = "") =>
        new Bundle(
            config.Length > 0 ? config : ConfigFile,
            output,
            new[] { "a" + Path.GetExtension(output) },
            new MinifySettings(engine == null ? null : new Dictionary<string, object?> { ["engine"] = engine }));

    private static BundleProcessor NewProcessor(bool withLightning = true) => new BundleProcessor(new BundleProcessorOptions
    {
        EsbuildPath = TestEngine.EsbuildPath,
        LightningCssPath = withLightning ? TestEngine.LightningCssPath : null,
        Force = true,
    });

    private static string Problems(BundleResult result) => string.Join(Environment.NewLine, result.Diagnostics.Select(d => d.ToString()));

    [TestMethod]
    public void A_bundles_own_engine_wins_over_the_projects_and_scripts_stay_with_esbuild()
    {
        ProjectSettings lightning = Settings("{ \"cssMinifier\": \"LightningCSS\" }");
        ProjectSettings none = Settings("{ }");
        var warnings = new List<Diagnostic>();

        Assert.IsTrue(CssMinifier.UsesLightningCss(NewBundle("out/a.min.css"), lightning, warnings));
        Assert.IsFalse(CssMinifier.UsesLightningCss(NewBundle("out/a.min.css", "esbuild"), lightning, warnings));
        Assert.IsTrue(CssMinifier.UsesLightningCss(NewBundle("out/a.min.css", "lightningcss"), none, warnings));
        Assert.IsFalse(CssMinifier.UsesLightningCss(NewBundle("out/a.min.css"), none, warnings));
        Assert.IsFalse(CssMinifier.UsesLightningCss(NewBundle("out/a.min.js"), lightning, warnings), "the project's choice is about stylesheets");
        Assert.IsEmpty(warnings);

        Assert.IsFalse(CssMinifier.UsesLightningCss(NewBundle("out/a.min.js", "lightningcss"), none, warnings));
        Assert.IsFalse(CssMinifier.UsesLightningCss(NewBundle("out/a.min.css", "sass"), none, warnings));
        Assert.HasCount(2, warnings);
        Assert.IsTrue(warnings.All(w => w.Severity == DiagnosticSeverity.Warning && w.Code == DiagnosticCodes.OptionNotSupported));

        Assert.IsTrue(Settings("{ \"cssMinifier\": \"sass\" }").HasErrors);
        Assert.IsTrue(Settings("{ \"cssMinifier\": 3 }").HasErrors);
    }

    [TestMethod]
    [DataRow("chrome100,safari15.4,ios15", "chrome 100, safari 15.4, ios_saf 15")]
    [DataRow("es2020,Firefox100", "firefox 100")]
    [DataRow("esnext", null)]
    [DataRow("es2019,node18", null)]
    public void A_target_becomes_the_browser_list_lightning_css_reads(string target, string? expected)
    {
        Assert.AreEqual(expected, CssMinifier.ToBrowsers(target));
    }

    [TestMethod]
    public void Each_engine_is_needed_only_by_what_it_minifies()
    {
        using var styles = new TempDir();
        styles.Write("webcondenser.json", "{ \"cssMinifier\": \"lightningcss\", \"bundles\": [ { \"outputFileName\": \"out/a.min.css\", \"inputFiles\": [ \"a.css\" ] } ] }");
        using var mixed = new TempDir();
        mixed.Write("webcondenser.json", "{ \"cssMinifier\": \"lightningcss\", \"bundles\": [ { \"outputFileName\": \"out/a.min.css\", \"inputFiles\": [ \"a.css\" ] }, { \"outputFileName\": \"out/a.min.js\", \"inputFiles\": [ \"a.js\" ] }, { \"outputFileName\": \"out/b.min.css\", \"inputFiles\": [ \"b.css\" ], \"minify\": { \"engine\": \"esbuild\" } } ] }");
        using var compiled = new TempDir();
        compiled.Write("compilerconfig.json", "[ { \"inputFile\": \"a.scss\", \"outputFile\": \"a.css\" } ]");
        compiled.Write("compilerconfig.json.defaults", "{ \"minifiers\": { \"css\": { \"enabled\": true, \"engine\": \"lightningcss\" } } }");
        using var plain = new TempDir();
        plain.Write("bundleconfig.json", "[ { \"outputFileName\": \"out/a.min.css\", \"inputFiles\": [ \"a.css\" ] } ]");

        CollectionAssert.AreEqual(new[] { EngineKind.LightningCss }, ProjectProcessor.RequiredEngines(styles.Path).ToArray());
        CollectionAssert.AreEqual(new[] { EngineKind.Esbuild, EngineKind.LightningCss }, ProjectProcessor.RequiredEngines(mixed.Path).ToArray());
        CollectionAssert.AreEqual(new[] { EngineKind.Sass, EngineKind.LightningCss }, ProjectProcessor.RequiredEngines(compiled.Path).ToArray());
        CollectionAssert.AreEqual(new[] { EngineKind.Esbuild }, ProjectProcessor.RequiredEngines(plain.Path).ToArray());
    }

    [TestMethod]
    [TestCategory("Integration")]
    public void A_stylesheet_bundle_is_minified_by_the_engine_it_names()
    {
        using var temp = new TempDir();
        temp.Write("css/first.css", First);
        temp.Write("css/second.css", Second);
        string config = temp.File("bundleconfig.json");
        Bundle byLightning = new Bundle(config, "out/lightning.min.css", new[] { "css/first.css", "css/second.css" },
            new MinifySettings(new Dictionary<string, object?> { ["engine"] = "lightningcss" }), sourceMap: true);
        Bundle byEsbuild = new Bundle(config, "out/esbuild.min.css", new[] { "css/first.css", "css/second.css" }, sourceMap: true);

        BundleResult lightning = NewProcessor().Process(byLightning);
        BundleResult esbuild = NewProcessor().Process(byEsbuild);

        Assert.IsEmpty(lightning.Diagnostics, Problems(lightning));
        Assert.IsEmpty(esbuild.Diagnostics, Problems(esbuild));
        string fromLightning = temp.Read("out/lightning.min.css").Replace("\r\n", "\n");
        string fromEsbuild = temp.Read("out/esbuild.min.css").Replace("\r\n", "\n");
        StringAssert.StartsWith(fromLightning, "/*! licence of the first */\n.a{color:red}.b{margin:0}\n.c{color:#00f}\n/*# sourceMappingURL=lightning.min.css.map */");
        StringAssert.Contains(fromEsbuild, ".a{color:red}/*! licence of the first */.b{margin:0}", "esbuild leaves the banner where it stood");
        Assert.DoesNotContain("plain comment", fromLightning);

        SourceMap map = SourceMap.Parse(temp.Read("out/lightning.min.css.map"), temp.File("out"));
        CollectionAssert.AreEqual(new[] { temp.File("css/first.css"), temp.File("css/second.css") }, map.Sources);
        StringAssert.Contains(temp.Read("out/lightning.min.css.map"), "\"sources\":[\"../css/first.css\",\"../css/second.css\"]");
        Assert.DoesNotContain("sourcesContent", temp.Read("out/lightning.min.css.map"));
        Assert.IsTrue(map.TryLookup(1, fromLightning.Split('\n')[1].IndexOf(".b{", StringComparison.Ordinal), out Segment second));
        Assert.AreEqual(0, second.Source);
        Assert.AreEqual(2, second.SrcLine, ".b is on the third line of the first file");
        Assert.IsTrue(map.TryLookup(2, 0, out Segment third));
        Assert.AreEqual(1, third.Source);
        Assert.AreEqual(1, third.SrcLine);
    }

    [TestMethod]
    [TestCategory("Integration")]
    public void The_project_can_make_lightning_css_the_norm_and_one_bundle_can_opt_out()
    {
        using var temp = new TempDir();
        temp.Write("css/first.css", First);
        temp.Write("webcondenser.json", "{ \"cssMinifier\": \"lightningcss\", \"bundles\": [ " +
            "{ \"outputFileName\": \"out/norm.min.css\", \"inputFiles\": [ \"css/first.css\" ] }, " +
            "{ \"outputFileName\": \"out/optout.min.css\", \"inputFiles\": [ \"css/first.css\" ], \"minify\": { \"engine\": \"esbuild\" } }, " +
            "{ \"outputFileName\": \"out/quiet.min.css\", \"inputFiles\": [ \"css/first.css\" ], \"minify\": { \"commentMode\": \"none\" } } ] }");

        ConfigProcessResult result = NewProcessor().ProcessProject(temp.Path);

        Assert.IsEmpty(result.AllDiagnostics.ToList(), string.Join(Environment.NewLine, result.AllDiagnostics.Select(d => d.ToString())));
        StringAssert.StartsWith(temp.Read("out/norm.min.css"), "/*! licence of the first */\n.a{color:red}.b{margin:0}");
        StringAssert.Contains(temp.Read("out/optout.min.css"), ".a{color:red}/*! licence of the first */.b{margin:0}");
        Assert.AreEqual(".a{color:red}.b{margin:0}", temp.Read("out/quiet.min.css").Trim(), "no banners when the bundle asks for none");
    }

    [TestMethod]
    [TestCategory("Integration")]
    public void A_bundle_of_a_compiled_stylesheet_still_leads_to_the_sass_file()
    {
        using var temp = new TempDir();
        temp.Write("scss/site.scss", ".a {\n  color: red;\n}\n.b {\n  margin: 0;\n}\n");
        var compiler = new CompileProcessor(new CompileProcessorOptions { SassPath = TestEngine.SassPath, EsbuildPath = TestEngine.EsbuildPath, LightningCssPath = TestEngine.LightningCssPath, Force = true });
        var entry = new CompileEntry(
            temp.File("compilerconfig.json"),
            "scss/site.scss",
            "css/site.css",
            new MinifySettings(new Dictionary<string, object?> { ["enabled"] = true, ["engine"] = "lightningcss" }),
            new Dictionary<string, object?> { ["sourceMap"] = true });

        CompileResult compiled = compiler.Process(entry);
        BundleResult bundled = NewProcessor().Process(new Bundle(temp.File("bundleconfig.json"), "out/all.min.css", new[] { "css/site.css" },
            new MinifySettings(new Dictionary<string, object?> { ["engine"] = "lightningcss" }), sourceMap: true));

        Assert.IsEmpty(compiled.Diagnostics, string.Join(Environment.NewLine, compiled.Diagnostics.Select(d => d.ToString())));
        Assert.IsEmpty(bundled.Diagnostics, Problems(bundled));
        Assert.AreEqual(".a{color:red}.b{margin:0}", temp.Read("css/site.min.css").Trim(), "the minified copy of a compiled stylesheet takes the engine too");
        Assert.DoesNotContain("sourceMappingURL=data", temp.Read("out/all.min.css"));
        SourceMap map = SourceMap.Parse(temp.Read("out/all.min.css.map"), temp.File("out"));
        CollectionAssert.Contains(map.Sources, temp.File("scss/site.scss"));
        Assert.IsTrue(map.TryLookup(0, temp.Read("out/all.min.css").IndexOf(".b{", StringComparison.Ordinal), out Segment rule));
        Assert.AreEqual(temp.File("scss/site.scss"), map.Sources[rule.Source]);
        Assert.AreEqual(3, rule.SrcLine);
    }

    [TestMethod]
    [TestCategory("Integration")]
    public void What_lightning_css_cannot_read_is_reported_against_the_file_and_line()
    {
        using var temp = new TempDir();
        string input = temp.Write("css/old.css", ".a { color: red; }\n.ie {\n  *zoom: 1;\n  margin: 0;\n}\n");
        var bundle = new Bundle(temp.File("bundleconfig.json"), "out/old.min.css", new[] { "css/old.css" }, new MinifySettings(new Dictionary<string, object?> { ["engine"] = "lightningcss" }));

        BundleResult result = NewProcessor().Process(bundle);

        Assert.IsTrue(result.Success, Problems(result));
        Diagnostic warning = result.Diagnostics.Single();
        Assert.AreEqual(DiagnosticCodes.EngineWarning, warning.Code);
        Assert.AreEqual(input, warning.File);
        Assert.AreEqual(3, warning.Line);
        Assert.AreEqual(".a{color:red}.ie{margin:0}", temp.Read("out/old.min.css").Trim());
    }

    [TestMethod]
    [TestCategory("Integration")]
    public void Without_lightning_css_a_bundle_that_names_it_is_not_minified()
    {
        using var temp = new TempDir();
        temp.Write("css/first.css", First);
        var bundle = new Bundle(temp.File("bundleconfig.json"), "out/a.min.css", new[] { "css/first.css" }, new MinifySettings(new Dictionary<string, object?> { ["engine"] = "lightningcss" }));

        BundleResult result = NewProcessor(withLightning: false).Process(bundle);

        Assert.IsFalse(result.Success);
        Assert.AreEqual(DiagnosticCodes.EngineMissing, result.Diagnostics.Single().Code);
        StringAssert.Contains(result.Diagnostics.Single().Message, "Lightning CSS is not available");
        Assert.IsFalse(temp.Exists("out/a.min.css"));
    }
}

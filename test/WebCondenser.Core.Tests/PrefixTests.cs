using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using WebCondenser.Engines;
using WebCondenser.Internal;

namespace WebCondenser.Tests;

[TestClass]
public class PrefixTests
{
    private const string Site = "@use 'parts/colors' as c;\n.a {\n  color: c.$brand;\n  user-select: none;\n}\n.b {\n  display: flex;\n}\n";
    private const string Colors = "$brand: #336699;\n";
    private const string OldBrowsers = "chrome 30, firefox 20, safari 6, ie 10";
    private const string MapPrefix = "/*# sourceMappingURL=data:application/json;charset=utf-8;base64,";

    private static string Rid => System.Runtime.InteropServices.RuntimeInformation.OSArchitecture == System.Runtime.InteropServices.Architecture.Arm64
        ? "win-arm64"
        : "win-x64";

    private static CompileProcessor NewProcessor() => new CompileProcessor(new CompileProcessorOptions
    {
        SassPath = TestEngine.SassPath,
        EsbuildPath = TestEngine.EsbuildPath,
        LightningCssPath = TestEngine.LightningCssPath,
        Force = true,
    });

    private static CompileEntry NewEntry(TempDir temp, string output, Dictionary<string, object?> options, bool minify = false) =>
        new CompileEntry(
            temp.File("compilerconfig.json"),
            "scss/site.scss",
            output,
            new MinifySettings(new Dictionary<string, object?> { ["enabled"] = minify }),
            options,
            outputUtf8Identifier: false);

    private static TempDir NewProject(string site = Site)
    {
        var temp = new TempDir();
        temp.Write("scss/site.scss", site);
        temp.Write("scss/parts/_colors.scss", Colors);
        return temp;
    }

    private static string Problems(CompileResult result) => string.Join(Environment.NewLine, result.Diagnostics.Select(d => d.ToString()));

    private static string EmbeddedMap(string css)
    {
        var start = css.LastIndexOf(MapPrefix, StringComparison.Ordinal);
        Assert.IsTrue(start >= 0, "no embedded source map");
        var encoded = css.Substring(start + MapPrefix.Length);
        return Encoding.UTF8.GetString(Convert.FromBase64String(encoded.Substring(0, encoded.LastIndexOf(" */", StringComparison.Ordinal))));
    }

    [TestMethod]
    public void Lightning_css_is_only_needed_by_a_project_that_asks_for_prefixes()
    {
        using var plain = new TempDir();
        plain.Write("webcondenser.json", "{ \"compile\": [ { \"inputFile\": \"a.scss\", \"outputFile\": \"a.css\" } ] }");
        using var entry = new TempDir();
        entry.Write("webcondenser.json", "{ \"compile\": [ { \"inputFile\": \"a.scss\", \"outputFile\": \"a.css\", \"options\": { \"autoPrefix\": \"last 2 versions\" } } ] }");
        using var defaults = new TempDir();
        defaults.Write("compilerconfig.json", "[ { \"inputFile\": \"a.scss\", \"outputFile\": \"a.css\", \"minify\": { \"enabled\": false } } ]");
        defaults.Write("compilerconfig.json.defaults", "{ \"compilers\": { \"sass\": { \"autoPrefix\": \"> 5%\" } } }");
        using var blank = new TempDir();
        blank.Write("compilerconfig.json", "[ { \"inputFile\": \"a.scss\", \"outputFile\": \"a.css\" } ]");
        blank.Write("compilerconfig.json.defaults", "{ \"compilers\": { \"sass\": { \"autoPrefix\": \"\" } } }");

        CollectionAssert.DoesNotContain(ProjectProcessor.RequiredEngines(plain.Path).ToList(), EngineKind.LightningCss);
        CollectionAssert.Contains(ProjectProcessor.RequiredEngines(entry.Path).ToList(), EngineKind.LightningCss);
        CollectionAssert.AreEqual(new[] { EngineKind.Sass, EngineKind.LightningCss }, ProjectProcessor.RequiredEngines(defaults.Path).ToArray());
        CollectionAssert.DoesNotContain(ProjectProcessor.RequiredEngines(blank.Path).ToList(), EngineKind.LightningCss);
    }

    [TestMethod]
    public void The_engine_is_known_by_name_package_and_program()
    {
        Assert.AreEqual("lightningcss", EngineInfo.Of(EngineKind.LightningCss).Name);
        Assert.AreEqual("lightningcss.exe", EngineInfo.Of(EngineKind.LightningCss).Executable);
        Assert.AreEqual("lightningcss-cli-win32-x64-msvc", EngineInfo.Of(EngineKind.LightningCss).PackageName("win-x64"));
        Assert.AreEqual("lightningcss-cli-win32-arm64-msvc", EngineInfo.Of(EngineKind.LightningCss).PackageName("win-arm64"));
        Assert.AreEqual("@esbuild/win32-arm64", EngineInfo.Of(EngineKind.Esbuild).PackageName("win-arm64"));
        Assert.AreEqual("sass-embedded-win32-x64", EngineInfo.Of(EngineKind.Sass).PackageName("win-x64"));
        Assert.ThrowsExactly<EngineResolutionException>(() => EngineInfo.Of(EngineKind.LightningCss).PackageName("linux-x64"));
        Assert.IsNotNull(EngineManifest.Default.Find(EngineKind.LightningCss, EngineInfo.Of(EngineKind.LightningCss).DefaultVersion, Rid));

        using var temp = new TempDir();
        temp.Write("webcondenser.json", "{ \"engines\": { \"lightningcss\": \"1.30.2\" } }");
        var settings = ProjectSettings.Load(temp.Path);
        Assert.IsEmpty(settings.Diagnostics);
        Assert.AreEqual("1.30.2", settings.GetEngineVersion(EngineKind.LightningCss));

        var options = EngineResolverOptions.From(name => name == EngineResolverOptions.LightningCssPathVariable ? @"D:\tools\lightningcss.exe" : null);
        Assert.AreEqual(@"D:\tools\lightningcss.exe", options.ExplicitPaths[EngineKind.LightningCss]);
    }

    [TestMethod]
    public void A_message_from_lightning_css_gets_ordinary_line_numbers()
    {
        StringAssert.StartsWith(
            LightningCssRunner.Describe(@"Unexpected token Semicolon at \\?\C:\work\site.css.tmp:1:15"),
            "Lightning CSS: Unexpected token Semicolon (line 2, column 15 of the compiled stylesheet).");
        StringAssert.StartsWith(
            LightningCssRunner.Describe(@"Unknown at rule: @unknown-rule at \\?\C:\work\site.css.tmp:4:1"),
            "Lightning CSS: Unknown at rule: @unknown-rule (line 5, column 1");
        Assert.AreEqual("Lightning CSS: something else", LightningCssRunner.Describe("something else"));
    }

    [TestMethod]
    [TestCategory("Integration")]
    public void Without_lightning_css_a_stylesheet_that_asks_for_prefixes_is_not_written()
    {
        using var temp = NewProject();
        var processor = new CompileProcessor(new CompileProcessorOptions { SassPath = TestEngine.SassPath, Force = true });

        var result = processor.Process(NewEntry(temp, "css/site.css", new Dictionary<string, object?> { ["autoPrefix"] = OldBrowsers }));

        Assert.IsFalse(result.Success);
        Assert.AreEqual(DiagnosticCodes.EngineMissing, result.Diagnostics.Single().Code);
        Assert.IsFalse(temp.Exists("css/site.css"));
    }

    [TestMethod]
    [TestCategory("Integration")]
    public void Prefixes_are_added_for_the_browsers_asked_for_and_reach_the_minified_copy()
    {
        using var temp = NewProject();

        var result = NewProcessor().Process(NewEntry(temp, "css/site.css", new Dictionary<string, object?> { ["autoPrefix"] = OldBrowsers }, minify: true));

        Assert.IsEmpty(result.Diagnostics, Problems(result));
        var css = temp.Read("css/site.css");
        foreach (var expected in new[] { "-webkit-user-select: none", "-moz-user-select: none", "-ms-user-select: none", "user-select: none", "display: -webkit-box", "display: -ms-flexbox", "display: flex" })
        {
            StringAssert.Contains(css, expected);
        }

        Assert.DoesNotContain("sourceMappingURL", css);
        StringAssert.Contains(temp.Read("css/site.min.css"), "-webkit-user-select:none");
        CollectionAssert.AreEquivalent(new[] { "site.css", "site.min.css" }, Directory.GetFiles(temp.File("css")).Select(Path.GetFileName).ToArray(), "no temporary file is left behind");
    }

    [TestMethod]
    [TestCategory("Integration")]
    public void The_source_map_of_a_prefixed_stylesheet_still_leads_to_the_sass_file()
    {
        using var temp = NewProject();
        var options = new Dictionary<string, object?> { ["autoPrefix"] = OldBrowsers, ["sourceMap"] = true, ["relativeUrls"] = false };

        var result = NewProcessor().Process(NewEntry(temp, "wwwroot/css/site.css", options));

        Assert.IsEmpty(result.Diagnostics, Problems(result));
        var css = temp.Read("wwwroot/css/site.css");
        StringAssert.EndsWith(css, " */");
        var json = EmbeddedMap(css);
        StringAssert.Contains(json, "\"file\":\"site.css\"");
        StringAssert.Contains(json, "\"../../scss/site.scss\"");
        StringAssert.Contains(json, "\"sourcesContent\":[");
        Assert.DoesNotContain(".tmp", json);

        var map = SourceMap.Parse(json, temp.File("wwwroot/css"));
        CollectionAssert.Contains(map.Sources, temp.File("scss/site.scss"));
        var line = Array.FindIndex(css.Replace("\r\n", "\n").Split('\n'), l => l.StartsWith(".b", StringComparison.Ordinal));
        Assert.IsTrue(map.TryLookup(line, 0, out var rule), "the second rule is mapped");
        Assert.AreEqual(temp.File("scss/site.scss"), map.Sources[rule.Source]);
        Assert.AreEqual(5, rule.SrcLine, "it comes from the sixth line of the Sass file");
        CollectionAssert.AreEquivalent(new[] { "site.css" }, Directory.GetFiles(temp.File("wwwroot/css")).Select(Path.GetFileName).ToArray());

        options["embedSources"] = false;
        NewProcessor().Process(NewEntry(temp, "wwwroot/css/site.css", options));
        Assert.DoesNotContain("sourcesContent", EmbeddedMap(temp.Read("wwwroot/css/site.css")));
    }

    [TestMethod]
    [TestCategory("Integration")]
    public void What_lightning_css_cannot_read_is_reported_and_the_rest_is_written()
    {
        using var temp = NewProject(".a {\n  #{'*zoom'}: 1;\n  user-select: none;\n}\n");

        var result = NewProcessor().Process(NewEntry(temp, "css/site.css", new Dictionary<string, object?> { ["autoPrefix"] = OldBrowsers }));

        Assert.IsTrue(result.Success, Problems(result));
        var warning = result.Diagnostics.Single();
        Assert.AreEqual(DiagnosticSeverity.Warning, warning.Severity);
        Assert.AreEqual(DiagnosticCodes.EngineWarning, warning.Code);
        Assert.AreEqual(temp.File("css/site.css"), warning.File);
        StringAssert.StartsWith(warning.Message, "Lightning CSS: ");
        var css = temp.Read("css/site.css");
        Assert.DoesNotContain("zoom", css);
        StringAssert.Contains(css, "-webkit-user-select: none");
    }

    [TestMethod]
    [TestCategory("Integration")]
    public void A_browser_list_that_cannot_be_read_is_an_error_and_nothing_is_written()
    {
        using var temp = NewProject();

        var result = NewProcessor().Process(NewEntry(temp, "css/site.css", new Dictionary<string, object?> { ["autoPrefix"] = "no such browser 3" }));

        Assert.IsFalse(result.Success, temp.Exists("css/site.css") ? temp.Read("css/site.css") : "nothing written");
        var error = result.Diagnostics.Single();
        Assert.AreEqual(DiagnosticCodes.EngineError, error.Code);
        StringAssert.Contains(error.Message, "no such browser 3");
        Assert.IsFalse(temp.Exists("css/site.css"));
    }

    [TestMethod]
    public void Comments_are_found_with_their_place_and_whether_they_sit_inside_a_rule()
    {
        const string Css = "/*! banner */\n.a { color: red; }\n/* between\n   rules */\n.b {\n  /* inside */\n  content: \"/* not a comment */\";\n  background: url(data:x/*y*/z);\n}\n@media print {\n  /* in media */\n  .c { margin: 0; /* trailing */ }\n}\n";

        var comments = CssComments.Find(Css);

        CollectionAssert.AreEqual(
            new[] { "/*! banner */", "/* between\n   rules */", "/* inside */", "/* in media */", "/* trailing */" },
            comments.Select(c => c.Text).ToArray());
        CollectionAssert.AreEqual(new[] { false, false, true, false, true }, comments.Select(c => c.InsideRule).ToArray());
        CollectionAssert.AreEqual(new[] { 0, 2, 5, 10, 11 }, comments.Select(c => c.Line).ToArray());
        Assert.AreEqual(3, comments[1].EndLine);
        Assert.AreEqual(2, comments[2].Column);
    }

    [TestMethod]
    public void A_map_can_be_carried_on_through_the_map_before_it_and_make_room_for_new_lines()
    {
        var folder = Path.Combine(Path.GetTempPath(), "wc-map");
        var origin = SourceMap.Parse("{\"version\":3,\"sources\":[\"a.scss\",\"b.scss\"],\"sourcesContent\":[\"aa\",\"bb\"],\"names\":[],\"mappings\":\"AAAA;ACEA;\"}", folder);
        var step = SourceMap.Parse("{\"version\":3,\"sources\":[\"step.css\"],\"names\":[],\"mappings\":\"AACA;AADA;AAIA\"}", folder);

        step.InsertEmptyLines(1, 2);
        var joined = step.Through(origin);
        var json = joined.ToJson(folder, "out.css", null);

        StringAssert.Contains(json, "\"sources\":[\"a.scss\",\"b.scss\"]");
        StringAssert.Contains(json, "\"sourcesContent\":[\"aa\",\"bb\"]");
        Assert.HasCount(5, joined.Lines);
        Assert.IsTrue(joined.TryLookup(0, 0, out var first));
        Assert.AreEqual(1, first.Source, "line 2 of the step file came from b.scss");
        Assert.AreEqual(2, first.SrcLine);
        Assert.IsEmpty(joined.Lines[1]);
        Assert.IsEmpty(joined.Lines[2]);
        Assert.IsTrue(joined.TryLookup(3, 0, out var second));
        Assert.AreEqual(0, second.Source);
        Assert.IsFalse(joined.TryLookup(4, 0, out _), "a line the first map says nothing about maps to nothing");
    }

    [TestMethod]
    [TestCategory("Integration")]
    public void Comments_are_put_back_in_front_of_the_rules_they_stood_before()
    {
        const string Scss = "/*! banner one */\n.a {\n  color: red;\n  user-select: none;\n}\n/* between rules */\n.b {\n  /* inside a rule */\n  display: flex;\n}\n@media (min-width: 10px) {\n  /* inside media */\n  .c { appearance: none; }\n}\n.empty { }\n/*! banner two */\n.d { color: blue; }\n";
        using var temp = NewProject(Scss);
        var options = new Dictionary<string, object?> { ["autoPrefix"] = OldBrowsers, ["sourceMap"] = true, ["relativeUrls"] = false };

        var result = NewProcessor().Process(NewEntry(temp, "css/site.css", options, minify: true));

        Assert.IsEmpty(result.Diagnostics, Problems(result));
        var css = temp.Read("css/site.css").Replace("\r\n", "\n");
        string[] order =
        [
            "/*! banner one */", ".a {", "-webkit-user-select: none", "/* between rules */", ".b {", "/* inside a rule */", "display: flex",
            "@media (min-width: 10px) {", "/* inside media */", ".c {", "/*! banner two */", ".d {", "/*# sourceMappingURL=",
        ];
        var at = -1;
        foreach (var expected in order)
        {
            var found = css.IndexOf(expected, at + 1, StringComparison.Ordinal);
            Assert.IsTrue(found > at, $"'{expected}' is missing or out of place in:\n{css.Substring(0, css.IndexOf("/*# sourceMappingURL=", StringComparison.Ordinal))}");
            at = found;
        }

        foreach (var once in new[] { "/*! banner one */", "/* between rules */", "/* inside a rule */", "/* inside media */", "/*! banner two */" })
        {
            Assert.AreEqual(css.IndexOf(once, StringComparison.Ordinal), css.LastIndexOf(once, StringComparison.Ordinal), once + " appears more than once");
        }

        StringAssert.Contains(css, "  /* inside a rule */\n", "a comment inside a rule is indented with its declarations");

        var map = SourceMap.Parse(EmbeddedMap(css), temp.File("css"));
        var line = Array.FindIndex(css.Split('\n'), l => l.StartsWith(".d {", StringComparison.Ordinal));
        Assert.IsTrue(map.TryLookup(line, 0, out var rule), "the map kept in step with the added lines");
        Assert.AreEqual(16, rule.SrcLine);
        Assert.AreEqual(temp.File("scss/site.scss"), map.Sources[rule.Source]);

        var minified = temp.Read("css/site.min.css");
        StringAssert.Contains(minified, "/*! banner one */");
        StringAssert.Contains(minified, "/*! banner two */");
        Assert.DoesNotContain("between rules", minified);
    }
}

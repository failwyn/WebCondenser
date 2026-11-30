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
        int start = css.LastIndexOf(MapPrefix, StringComparison.Ordinal);
        Assert.IsTrue(start >= 0, "no embedded source map");
        string encoded = css.Substring(start + MapPrefix.Length);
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
        Assert.AreEqual("lightningcss", EngineManifest.DirectoryName(EngineKind.LightningCss));
        Assert.AreEqual("lightningcss.exe", EngineManifest.ExecutablePath(EngineKind.LightningCss));
        Assert.AreEqual("lightningcss-cli-win32-x64-msvc", EngineManifest.PackageName(EngineKind.LightningCss, "win-x64"));
        Assert.AreEqual("lightningcss-cli-win32-arm64-msvc", EngineManifest.PackageName(EngineKind.LightningCss, "win-arm64"));
        Assert.AreEqual("@esbuild/win32-arm64", EngineManifest.PackageName(EngineKind.Esbuild, "win-arm64"));
        Assert.AreEqual("sass-embedded-win32-x64", EngineManifest.PackageName(EngineKind.Sass, "win-x64"));
        Assert.ThrowsExactly<EngineResolutionException>(() => EngineManifest.PackageName(EngineKind.LightningCss, "linux-x64"));
        Assert.IsNotNull(EngineManifest.Default.Find(EngineKind.LightningCss, EngineManifest.DefaultVersion(EngineKind.LightningCss), Rid));

        using var temp = new TempDir();
        temp.Write("webcondenser.json", "{ \"engines\": { \"lightningcss\": \"1.30.2\" } }");
        ProjectSettings settings = ProjectSettings.Load(temp.Path);
        Assert.IsEmpty(settings.Diagnostics);
        Assert.AreEqual("1.30.2", settings.GetEngineVersion(EngineKind.LightningCss));

        EngineResolverOptions options = EngineResolverOptions.From(name => name == EngineResolverOptions.LightningCssPathVariable ? @"D:\tools\lightningcss.exe" : null);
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
        using TempDir temp = NewProject();
        var processor = new CompileProcessor(new CompileProcessorOptions { SassPath = TestEngine.SassPath, Force = true });

        CompileResult result = processor.Process(NewEntry(temp, "css/site.css", new Dictionary<string, object?> { ["autoPrefix"] = OldBrowsers }));

        Assert.IsFalse(result.Success);
        Assert.AreEqual(DiagnosticCodes.EngineMissing, result.Diagnostics.Single().Code);
        Assert.IsFalse(temp.Exists("css/site.css"));
    }

    [TestMethod]
    [TestCategory("Integration")]
    public void Prefixes_are_added_for_the_browsers_asked_for_and_reach_the_minified_copy()
    {
        using TempDir temp = NewProject();

        CompileResult result = NewProcessor().Process(NewEntry(temp, "css/site.css", new Dictionary<string, object?> { ["autoPrefix"] = OldBrowsers }, minify: true));

        Assert.IsEmpty(result.Diagnostics, Problems(result));
        string css = temp.Read("css/site.css");
        foreach (string expected in new[] { "-webkit-user-select: none", "-moz-user-select: none", "-ms-user-select: none", "user-select: none", "display: -webkit-box", "display: -ms-flexbox", "display: flex" })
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
        using TempDir temp = NewProject();
        var options = new Dictionary<string, object?> { ["autoPrefix"] = OldBrowsers, ["sourceMap"] = true, ["relativeUrls"] = false };

        CompileResult result = NewProcessor().Process(NewEntry(temp, "wwwroot/css/site.css", options));

        Assert.IsEmpty(result.Diagnostics, Problems(result));
        string css = temp.Read("wwwroot/css/site.css");
        StringAssert.EndsWith(css, " */");
        string json = EmbeddedMap(css);
        StringAssert.Contains(json, "\"file\":\"site.css\"");
        StringAssert.Contains(json, "\"../../scss/site.scss\"");
        StringAssert.Contains(json, "\"sourcesContent\":[");
        Assert.DoesNotContain(".tmp", json);

        SourceMap map = SourceMap.Parse(json, temp.File("wwwroot/css"));
        CollectionAssert.Contains(map.Sources, temp.File("scss/site.scss"));
        int line = Array.FindIndex(css.Replace("\r\n", "\n").Split('\n'), l => l.StartsWith(".b", StringComparison.Ordinal));
        Assert.IsTrue(map.TryLookup(line, 0, out Segment rule), "the second rule is mapped");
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
        using TempDir temp = NewProject(".a {\n  #{'*zoom'}: 1;\n  user-select: none;\n}\n");

        CompileResult result = NewProcessor().Process(NewEntry(temp, "css/site.css", new Dictionary<string, object?> { ["autoPrefix"] = OldBrowsers }));

        Assert.IsTrue(result.Success, Problems(result));
        Diagnostic warning = result.Diagnostics.Single();
        Assert.AreEqual(DiagnosticSeverity.Warning, warning.Severity);
        Assert.AreEqual(DiagnosticCodes.EngineWarning, warning.Code);
        Assert.AreEqual(temp.File("css/site.css"), warning.File);
        StringAssert.StartsWith(warning.Message, "Lightning CSS: ");
        string css = temp.Read("css/site.css");
        Assert.DoesNotContain("zoom", css);
        StringAssert.Contains(css, "-webkit-user-select: none");
    }

    [TestMethod]
    [TestCategory("Integration")]
    public void A_browser_list_that_cannot_be_read_is_an_error_and_nothing_is_written()
    {
        using TempDir temp = NewProject();

        CompileResult result = NewProcessor().Process(NewEntry(temp, "css/site.css", new Dictionary<string, object?> { ["autoPrefix"] = "no such browser 3" }));

        Assert.IsFalse(result.Success, temp.Exists("css/site.css") ? temp.Read("css/site.css") : "nothing written");
        Diagnostic error = result.Diagnostics.Single();
        Assert.AreEqual(DiagnosticCodes.EngineError, error.Code);
        StringAssert.Contains(error.Message, "no such browser 3");
        Assert.IsFalse(temp.Exists("css/site.css"));
    }

    [TestMethod]
    public void Comments_are_found_with_their_place_and_whether_they_sit_inside_a_rule()
    {
        const string Css = "/*! banner */\n.a { color: red; }\n/* between\n   rules */\n.b {\n  /* inside */\n  content: \"/* not a comment */\";\n  background: url(data:x/*y*/z);\n}\n@media print {\n  /* in media */\n  .c { margin: 0; /* trailing */ }\n}\n";

        List<CssComment> comments = CssComments.Find(Css);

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
        string folder = Path.Combine(Path.GetTempPath(), "wc-map");
        SourceMap origin = SourceMap.Parse("{\"version\":3,\"sources\":[\"a.scss\",\"b.scss\"],\"sourcesContent\":[\"aa\",\"bb\"],\"names\":[],\"mappings\":\"AAAA;ACEA;\"}", folder);
        SourceMap step = SourceMap.Parse("{\"version\":3,\"sources\":[\"step.css\"],\"names\":[],\"mappings\":\"AACA;AADA;AAIA\"}", folder);

        step.InsertEmptyLines(1, 2);
        SourceMap joined = step.Through(origin);
        string json = joined.ToJson(folder, "out.css", null);

        StringAssert.Contains(json, "\"sources\":[\"a.scss\",\"b.scss\"]");
        StringAssert.Contains(json, "\"sourcesContent\":[\"aa\",\"bb\"]");
        Assert.HasCount(5, joined.Lines);
        Assert.IsTrue(joined.TryLookup(0, 0, out Segment first));
        Assert.AreEqual(1, first.Source, "line 2 of the step file came from b.scss");
        Assert.AreEqual(2, first.SrcLine);
        Assert.IsEmpty(joined.Lines[1]);
        Assert.IsEmpty(joined.Lines[2]);
        Assert.IsTrue(joined.TryLookup(3, 0, out Segment second));
        Assert.AreEqual(0, second.Source);
        Assert.IsFalse(joined.TryLookup(4, 0, out _), "a line the first map says nothing about maps to nothing");
    }

    [TestMethod]
    [TestCategory("Integration")]
    public void Comments_are_put_back_in_front_of_the_rules_they_stood_before()
    {
        const string Scss = "/*! banner one */\n.a {\n  color: red;\n  user-select: none;\n}\n/* between rules */\n.b {\n  /* inside a rule */\n  display: flex;\n}\n@media (min-width: 10px) {\n  /* inside media */\n  .c { appearance: none; }\n}\n.empty { }\n/*! banner two */\n.d { color: blue; }\n";
        using TempDir temp = NewProject(Scss);
        var options = new Dictionary<string, object?> { ["autoPrefix"] = OldBrowsers, ["sourceMap"] = true, ["relativeUrls"] = false };

        CompileResult result = NewProcessor().Process(NewEntry(temp, "css/site.css", options, minify: true));

        Assert.IsEmpty(result.Diagnostics, Problems(result));
        string css = temp.Read("css/site.css").Replace("\r\n", "\n");
        string[] order =
        {
            "/*! banner one */", ".a {", "-webkit-user-select: none", "/* between rules */", ".b {", "/* inside a rule */", "display: flex",
            "@media (min-width: 10px) {", "/* inside media */", ".c {", "/*! banner two */", ".d {", "/*# sourceMappingURL=",
        };
        int at = -1;
        foreach (string expected in order)
        {
            int found = css.IndexOf(expected, at + 1, StringComparison.Ordinal);
            Assert.IsTrue(found > at, $"'{expected}' is missing or out of place in:\n{css.Substring(0, css.IndexOf("/*# sourceMappingURL=", StringComparison.Ordinal))}");
            at = found;
        }

        foreach (string once in new[] { "/*! banner one */", "/* between rules */", "/* inside a rule */", "/* inside media */", "/*! banner two */" })
        {
            Assert.AreEqual(css.IndexOf(once, StringComparison.Ordinal), css.LastIndexOf(once, StringComparison.Ordinal), once + " appears more than once");
        }

        StringAssert.Contains(css, "  /* inside a rule */\n", "a comment inside a rule is indented with its declarations");

        SourceMap map = SourceMap.Parse(EmbeddedMap(css), temp.File("css"));
        int line = Array.FindIndex(css.Split('\n'), l => l.StartsWith(".d {", StringComparison.Ordinal));
        Assert.IsTrue(map.TryLookup(line, 0, out Segment rule), "the map kept in step with the added lines");
        Assert.AreEqual(16, rule.SrcLine);
        Assert.AreEqual(temp.File("scss/site.scss"), map.Sources[rule.Source]);

        string minified = temp.Read("css/site.min.css");
        StringAssert.Contains(minified, "/*! banner one */");
        StringAssert.Contains(minified, "/*! banner two */");
        Assert.DoesNotContain("between rules", minified);
    }
}

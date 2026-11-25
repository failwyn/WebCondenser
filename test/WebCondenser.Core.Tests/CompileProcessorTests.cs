using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using WebCondenser.Engines;
using WebCondenser.Internal;

namespace WebCondenser.Tests;

// These run the real Dart Sass.
[TestClass]
[TestCategory("Integration")]
public class CompileProcessorTests
{
    private const string Site = "@use 'parts/colors' as c;\n.a {\n  color: c.$brand;\n  background: url('img/a.png');\n}\n";
    private const string Colors = "$brand: #336699;\n";
    private const string MapPrefix = "/*# sourceMappingURL=data:application/json;charset=utf-8,";

    private static CompileProcessor NewProcessor(bool force = false) =>
        new CompileProcessor(new CompileProcessorOptions { SassPath = TestEngine.SassPath, EsbuildPath = TestEngine.EsbuildPath, Force = force });

    private static CompileEntry NewEntry(TempDir temp, string input, string output, Dictionary<string, object?>? options = null, Dictionary<string, object?>? minify = null, bool utf8Identifier = true)
    {
        minify ??= new Dictionary<string, object?> { ["enabled"] = false };
        return new CompileEntry(temp.File("compilerconfig.json"), input, output, new MinifySettings(minify), options, outputUtf8Identifier: utf8Identifier);
    }

    private static TempDir NewProject()
    {
        var temp = new TempDir();
        temp.Write("scss/site.scss", Site);
        temp.Write("scss/parts/_colors.scss", Colors);
        return temp;
    }

    private static void AssertNoProblems(CompileResult result) =>
        Assert.IsEmpty(result.Diagnostics, string.Join(Environment.NewLine, result.Diagnostics.Select(d => d.ToString())));

    private static bool HasByteOrderMark(string file)
    {
        byte[] bytes = File.ReadAllBytes(file);
        return bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
    }

    private static string EmbeddedMap(string css)
    {
        int start = css.LastIndexOf(MapPrefix, StringComparison.Ordinal);
        Assert.IsTrue(start >= 0, "no embedded source map");
        string encoded = css.Substring(start + MapPrefix.Length);
        return Uri.UnescapeDataString(encoded.Substring(0, encoded.LastIndexOf(" */", StringComparison.Ordinal)));
    }

    [TestMethod]
    public void A_stylesheet_is_compiled_with_its_partials()
    {
        using TempDir temp = NewProject();

        CompileResult result = NewProcessor().Process(NewEntry(temp, "scss/site.scss", "scss/site.css"));

        AssertNoProblems(result);
        Assert.AreEqual(".a {\n  color: #336699;\n  background: url(\"img/a.png\");\n}\n", temp.Read("scss/site.css"));
        Assert.IsTrue(HasByteOrderMark(temp.File("scss/site.css")), "the byte order mark is on unless turned off");
        CollectionAssert.AreEqual(new[] { temp.File("scss/site.css") }, result.WrittenFiles.ToArray());
        Assert.IsFalse(temp.Exists("scss/site.min.css"));
    }

    [TestMethod]
    public void The_byte_order_mark_can_be_turned_off()
    {
        using TempDir temp = NewProject();

        NewProcessor().Process(NewEntry(temp, "scss/site.scss", "scss/site.css", utf8Identifier: false));

        Assert.IsFalse(HasByteOrderMark(temp.File("scss/site.css")));
    }

    [TestMethod]
    public void Urls_are_repointed_when_the_output_is_in_another_folder()
    {
        using TempDir temp = NewProject();

        NewProcessor().Process(NewEntry(temp, "scss/site.scss", "wwwroot/css/site.css"));
        NewProcessor().Process(NewEntry(temp, "scss/site.scss", "wwwroot/css/kept.css", new Dictionary<string, object?> { ["relativeUrls"] = false }));

        StringAssert.Contains(temp.Read("wwwroot/css/site.css"), "url(\"../../scss/img/a.png\")");
        StringAssert.Contains(temp.Read("wwwroot/css/kept.css"), "url(\"img/a.png\")");
    }

    [TestMethod]
    public void A_source_map_is_embedded_with_relative_paths_and_the_sources()
    {
        using TempDir temp = NewProject();
        var options = new Dictionary<string, object?> { ["sourceMap"] = true, ["relativeUrls"] = false };

        CompileResult result = NewProcessor().Process(NewEntry(temp, "scss/site.scss", "wwwroot/css/site.css", options));

        AssertNoProblems(result);
        string css = temp.Read("wwwroot/css/site.css");
        StringAssert.EndsWith(css, " */");
        string map = EmbeddedMap(css);
        StringAssert.Contains(map, "\"sources\":[\"../../scss/site.scss\",\"../../scss/parts/_colors.scss\"]");
        StringAssert.Contains(map, "\"file\":\"site.css\"");
        StringAssert.Contains(map, "\"sourcesContent\":[");
        Assert.DoesNotContain(".tmp", map);
        Assert.IsFalse(temp.Exists("wwwroot/css/site.css.tmp"));
        Assert.IsFalse(temp.Exists("wwwroot/css/site.css.map"));
    }

    [TestMethod]
    public void Sources_can_be_left_out_of_the_map()
    {
        using TempDir temp = NewProject();
        var options = new Dictionary<string, object?> { ["sourceMap"] = true, ["embedSources"] = false, ["sourceMapUrls"] = "absolute" };

        NewProcessor().Process(NewEntry(temp, "scss/site.scss", "scss/site.css", options));

        string map = EmbeddedMap(temp.Read("scss/site.css"));
        Assert.DoesNotContain("sourcesContent", map);
        StringAssert.Contains(map, "file:///");
    }

    [TestMethod]
    public void An_error_names_the_partial_and_keeps_the_last_good_output()
    {
        using TempDir temp = NewProject();
        var options = new Dictionary<string, object?> { ["sourceMap"] = true };
        CompileEntry entry = NewEntry(temp, "scss/site.scss", "scss/site.css", options);
        AssertNoProblems(NewProcessor().Process(entry));
        string before = temp.Read("scss/site.css");

        string partial = temp.Write("scss/parts/_colors.scss", "$brand: 1px + 1em;\n");
        CompileResult result = NewProcessor(force: true).Process(entry);

        Assert.IsFalse(result.Success);
        Diagnostic error = result.Diagnostics.Single();
        Assert.AreEqual(DiagnosticCodes.EngineError, error.Code);
        Assert.AreEqual(partial, error.File);
        Assert.AreEqual(1, error.Line);
        StringAssert.Contains(error.Message, "incompatible units");
        Assert.AreEqual(before, temp.Read("scss/site.css"));
        Assert.IsEmpty(result.WrittenFiles);
        Assert.IsFalse(temp.Exists("scss/site.css.tmp"));
    }

    [TestMethod]
    public void A_minified_copy_is_written_when_the_entry_asks_for_it()
    {
        using TempDir temp = NewProject();
        var minify = new Dictionary<string, object?> { ["enabled"] = true, ["gzip"] = true };

        CompileResult result = NewProcessor().Process(NewEntry(temp, "scss/site.scss", "scss/site.css", minify: minify));

        AssertNoProblems(result);
        Assert.AreEqual(".a{color:#369;background:url(img/a.png)}", temp.Read("scss/site.min.css"));
        Assert.IsTrue(HasByteOrderMark(temp.File("scss/site.min.css")));
        Assert.IsTrue(temp.Exists("scss/site.min.css.gz"));
        CollectionAssert.AreEquivalent(
            new[] { temp.File("scss/site.css"), temp.File("scss/site.min.css"), temp.File("scss/site.min.css.gz") },
            result.WrittenFiles.ToArray());
    }

    [TestMethod]
    public void Nothing_is_recompiled_until_a_dependency_changes()
    {
        using TempDir temp = NewProject();
        DateTime past = DateTime.UtcNow.AddMinutes(-10);
        File.SetLastWriteTimeUtc(temp.File("scss/site.scss"), past);
        File.SetLastWriteTimeUtc(temp.File("scss/parts/_colors.scss"), past);
        CompileEntry entry = NewEntry(temp, "scss/site.scss", "scss/site.css");

        CompileResult first = NewProcessor().Process(entry);
        CompileResult second = NewProcessor().Process(entry);

        File.SetLastWriteTimeUtc(temp.File("scss/site.css"), DateTime.UtcNow.AddMinutes(-5));
        temp.Write("scss/parts/_colors.scss", "$brand: #112233;\n");
        CompileResult afterEdit = NewProcessor().Process(entry);
        CompileResult forced = NewProcessor(force: true).Process(entry);

        Assert.IsFalse(first.UpToDate);
        Assert.IsTrue(second.UpToDate);
        Assert.IsEmpty(second.WrittenFiles);
        Assert.IsFalse(afterEdit.UpToDate);
        StringAssert.Contains(temp.Read("scss/site.css"), "#112233");
        Assert.IsFalse(forced.UpToDate);
        Assert.IsEmpty(forced.WrittenFiles, "identical output is not rewritten");
        Assert.HasCount(1, forced.UnchangedFiles);
    }

    [TestMethod]
    public void Compressed_style_is_supported()
    {
        using TempDir temp = NewProject();

        NewProcessor().Process(NewEntry(temp, "scss/site.scss", "scss/site.css", new Dictionary<string, object?> { ["style"] = "compressed" }));

        Assert.AreEqual(".a{color:#369;background:url(\"img/a.png\")}\n", temp.Read("scss/site.css"));
    }

    [TestMethod]
    public void A_load_path_is_searched_for_imports()
    {
        using var temp = new TempDir();
        temp.Write("scss/site.scss", "@use 'tokens';\n.a { width: tokens.$w; }\n");
        temp.Write("vendor/lib/_tokens.scss", "$w: 10px;\n");

        CompileResult result = NewProcessor().Process(NewEntry(temp, "scss/site.scss", "scss/site.css", new Dictionary<string, object?> { ["loadPaths"] = "vendor/lib" }));

        AssertNoProblems(result);
        StringAssert.Contains(temp.Read("scss/site.css"), "width: 10px;");
    }

    [TestMethod]
    public void Other_languages_are_skipped_with_a_warning()
    {
        using var temp = new TempDir();
        temp.Write("less/site.less", ".a { color: red }");

        CompileResult result = NewProcessor().Process(NewEntry(temp, "less/site.less", "less/site.css"));

        Assert.IsTrue(result.Success);
        Assert.AreEqual(DiagnosticCodes.CompilerNotSupported, result.Diagnostics.Single().Code);
        Assert.IsFalse(temp.Exists("less/site.css"));
    }

    [TestMethod]
    public void A_missing_input_or_engine_is_an_error()
    {
        using TempDir temp = NewProject();

        CompileResult missing = NewProcessor().Process(NewEntry(temp, "scss/nope.scss", "scss/nope.css"));
        CompileResult noEngine = new CompileProcessor().Process(NewEntry(temp, "scss/site.scss", "scss/site.css"));

        Assert.AreEqual(DiagnosticCodes.InputNotFound, missing.Diagnostics.Single().Code);
        Assert.AreEqual(DiagnosticSeverity.Error, missing.Diagnostics.Single().Severity);
        Assert.AreEqual(DiagnosticCodes.EngineMissing, noEngine.Diagnostics.Single().Code);
    }

    [TestMethod]
    public void Clean_removes_the_outputs_and_keeps_the_source()
    {
        using TempDir temp = NewProject();
        CompileEntry entry = NewEntry(temp, "scss/site.scss", "scss/site.css", minify: new Dictionary<string, object?> { ["enabled"] = true });
        AssertNoProblems(NewProcessor().Process(entry));

        IReadOnlyList<string> deleted = CompileProcessor.Clean(entry);

        Assert.HasCount(2, deleted);
        Assert.IsTrue(temp.Exists("scss/site.scss"));
        Assert.IsFalse(temp.Exists("scss/site.css"));
        Assert.IsFalse(temp.Exists("scss/site.min.css"));
    }

    [TestMethod]
    public void A_project_is_compiled_then_bundled_and_the_map_reaches_the_scss()
    {
        using TempDir temp = NewProject();
        temp.Write("js/one.js", "var counter = 0;\n");
        temp.Write("webcondenser.json", @"{
  ""compile"": [
    { ""inputFile"": ""scss/site.scss"", ""outputFile"": ""wwwroot/css/site.css"", ""minify"": { ""enabled"": false }, ""options"": { ""sourceMap"": true, ""relativeUrls"": false } }
  ],
  ""bundles"": [
    { ""outputFileName"": ""wwwroot/css/all.min.css"", ""inputFiles"": [ ""wwwroot/css/site.css"" ], ""sourceMap"": true },
    { ""outputFileName"": ""wwwroot/js/all.min.js"", ""inputFiles"": [ ""js/one.js"" ] }
  ]
}");
        var processor = new ProjectProcessor(new ProjectProcessorOptions { SassPath = TestEngine.SassPath, EsbuildPath = TestEngine.EsbuildPath });

        ProjectResult result = processor.Process(temp.Path);

        Assert.IsTrue(result.Success, string.Join(Environment.NewLine, result.AllDiagnostics.Select(d => d.ToString())));
        Assert.IsEmpty(result.AllDiagnostics.ToList());
        Assert.HasCount(1, result.Compiled);
        Assert.HasCount(2, result.Bundles);
        StringAssert.StartsWith(temp.Read("wwwroot/css/all.min.css"), ".a{color:#369;");
        StringAssert.Contains(temp.Read("wwwroot/css/all.min.css.map"), "\"sources\":[\"../../scss/site.scss\",\"../../scss/parts/_colors.scss\"]");
        Assert.AreEqual("var counter=0;", temp.Read("wwwroot/js/all.min.js"));

        ProjectResult again = processor.Process(temp.Path);
        Assert.IsTrue(again.Compiled[0].UpToDate);
        Assert.IsTrue(again.Bundles.All(b => b.UpToDate));
    }

    [TestMethod]
    public void The_old_config_files_still_drive_a_project()
    {
        using TempDir temp = NewProject();
        temp.Write("compilerconfig.json", @"[ { ""inputFile"": ""scss/site.scss"", ""outputFile"": ""css/site.css"", ""options"": { ""relativeUrls"": false } } ]");
        temp.Write("compilerconfig.json.defaults", @"{ ""compilers"": { ""sass"": { ""style"": ""compressed"" } }, ""minifiers"": { ""css"": { ""enabled"": false } } }");
        temp.Write("bundleconfig.json", @"[ { ""outputFileName"": ""css/all.min.css"", ""inputFiles"": [ ""css/site.css"" ] } ]");
        var processor = new ProjectProcessor(new ProjectProcessorOptions { SassPath = TestEngine.SassPath, EsbuildPath = TestEngine.EsbuildPath });

        ProjectResult result = processor.Process(temp.Path);

        Assert.IsTrue(result.Success, string.Join(Environment.NewLine, result.AllDiagnostics.Select(d => d.ToString())));
        Assert.AreEqual(".a{color:#369;background:url(\"img/a.png\")}\n", temp.Read("css/site.css"));
        Assert.IsFalse(temp.Exists("css/site.min.css"));
        StringAssert.StartsWith(temp.Read("css/all.min.css"), ".a{color:#369;");
    }

    [TestMethod]
    public void The_real_engine_reports_the_expected_version()
    {
        string version = new SassRunner(TestEngine.SassPath).GetVersion(default);

        Assert.AreEqual(EngineResolver.DefaultVersion(EngineKind.Sass), version);
    }
}

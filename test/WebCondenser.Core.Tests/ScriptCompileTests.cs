using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using WebCondenser.Engines;

namespace WebCondenser.Tests;

// These run the real esbuild.
[TestClass]
[TestCategory("Integration")]
public class ScriptCompileTests
{
    private const string App = "const pick = (a, b) => a ?? b;\nconst el = <p title=\"t\">{pick(1, 2)}</p>;\n";
    private const string MapPrefix = "//# sourceMappingURL=data:application/json;base64,";

    private static CompileProcessor NewProcessor(bool force = false) =>
        new CompileProcessor(new CompileProcessorOptions { EsbuildPath = TestEngine.EsbuildPath, Force = force });

    private static CompileEntry NewEntry(TempDir temp, string input, string output, Dictionary<string, object?>? options = null, Dictionary<string, object?>? minify = null, bool sourceMap = false)
    {
        minify ??= new Dictionary<string, object?> { ["enabled"] = false };
        return new CompileEntry(temp.File("compilerconfig.json"), input, output, new MinifySettings(minify), options, sourceMap: sourceMap);
    }

    private static Dictionary<string, object?> Target(string target) => new Dictionary<string, object?> { ["target"] = target };

    private static TempDir NewProject()
    {
        var temp = new TempDir();
        temp.Write("src/app.jsx", App);
        return temp;
    }

    private static void AssertNoProblems(CompileResult result) =>
        Assert.IsEmpty(result.Diagnostics, string.Join(Environment.NewLine, result.Diagnostics.Select(d => d.ToString())));

    private static string EmbeddedMap(string script)
    {
        var start = script.LastIndexOf(MapPrefix, StringComparison.Ordinal);
        Assert.IsTrue(start >= 0, "no embedded source map");
        return Encoding.UTF8.GetString(Convert.FromBase64String(script.Substring(start + MapPrefix.Length).Trim()));
    }

    [TestMethod]
    public void Jsx_becomes_calls_and_the_rest_is_left_as_written()
    {
        using var temp = NewProject();

        var result = NewProcessor().Process(NewEntry(temp, "src/app.jsx", "src/app.js"));

        AssertNoProblems(result);
        Assert.AreEqual(
            "const pick = (a, b) => a ?? b;\nconst el = /* @__PURE__ */ React.createElement(\"p\", { title: \"t\" }, pick(1, 2));\n",
            temp.Read("src/app.js"));
        var bytes = File.ReadAllBytes(temp.File("src/app.js"));
        Assert.IsTrue(bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF, "the byte order mark is on unless turned off");
        CollectionAssert.AreEqual(new[] { temp.File("src/app.js") }, result.WrittenFiles.ToArray());
        Assert.IsFalse(temp.Exists("src/app.min.js"));
    }

    [TestMethod]
    public void An_es6_file_is_compiled_the_same_way()
    {
        using var temp = new TempDir();
        temp.Write("src/old.es6", "class A { go() { return <b>hi</b>; } }\n");

        var result = NewProcessor().Process(NewEntry(temp, "src/old.es6", "out/old.js"));

        AssertNoProblems(result);
        StringAssert.Contains(temp.Read("out/old.js"), "class A");
        StringAssert.Contains(temp.Read("out/old.js"), "React.createElement(\"b\", null, \"hi\")");
    }

    [TestMethod]
    public void A_js_file_is_compiled_to_another_file()
    {
        using var temp = new TempDir();
        var source = temp.Write("src/site.js", App);
        var minify = new Dictionary<string, object?> { ["enabled"] = true };

        var result = NewProcessor().Process(NewEntry(temp, "src/site.js", "src/site.es5.js", Target("es2015"), minify));

        AssertNoProblems(result);
        StringAssert.Contains(temp.Read("src/site.es5.js"), "React.createElement(\"p\", { title: \"t\" }, pick(1, 2))");
        StringAssert.Contains(temp.Read("src/site.es5.js"), "a != null ? a : b");
        Assert.IsTrue(temp.Exists("src/site.es5.min.js"));
        Assert.AreEqual(App, File.ReadAllText(source), "the source is left alone");
    }

    [TestMethod]
    public void An_entry_that_would_write_over_its_input_is_refused()
    {
        using var temp = new TempDir();
        const string Source = "var a = 1;\n";
        temp.Write("src/site.js", Source);
        temp.Write("src/lib.min.js", Source);
        var minify = new Dictionary<string, object?> { ["enabled"] = true };
        var itself = NewEntry(temp, "src/site.js", "src/site.js", minify: minify);
        var itsCopy = NewEntry(temp, "src/lib.min.js", "src/lib.js", minify: minify);

        foreach (var entry in new[] { itself, itsCopy })
        {
            var result = NewProcessor().Process(entry);

            Assert.IsFalse(result.Success);
            Assert.AreEqual(DiagnosticCodes.CompileEntryInvalid, result.Diagnostics.Single().Code);
            StringAssert.Contains(result.Diagnostics.Single().Message, $"'{entry.InputFile}' would be overwritten by its own output");
            Assert.IsEmpty(result.WrittenFiles);
            CollectionAssert.DoesNotContain(CompileProcessor.Clean(entry).ToList(), entry.InputPath);
        }

        Assert.AreEqual(Source, temp.Read("src/site.js"));
        Assert.AreEqual(Source, temp.Read("src/lib.min.js"));
        Assert.IsFalse(temp.Exists("src/lib.js"));
    }

    [TestMethod]
    public void A_target_lowers_the_syntax_and_the_minified_copy_keeps_to_it()
    {
        using var temp = NewProject();
        var minify = new Dictionary<string, object?> { ["enabled"] = true, ["gzip"] = true };

        var result = NewProcessor().Process(NewEntry(temp, "src/app.jsx", "src/app.js", Target("es2015"), minify));

        AssertNoProblems(result);
        StringAssert.Contains(temp.Read("src/app.js"), "a != null ? a : b");
        var copy = temp.Read("src/app.min.js");
        StringAssert.Contains(copy, "!=null?");
        Assert.DoesNotContain("??", copy, "the minifier would write ?? again at a newer target");
        CollectionAssert.AreEquivalent(
            new[] { temp.File("src/app.js"), temp.File("src/app.min.js"), temp.File("src/app.min.js.gz") },
            result.WrittenFiles.ToArray());
    }

    [TestMethod]
    public void Helpers_added_for_a_low_target_do_not_stop_the_minified_copy()
    {
        using var temp = new TempDir();
        temp.Write("src/load.jsx", "const square = (n) => n ** 2;\nasync function load() { return <i>{await fetch('/x')}</i>; }\n");
        var minify = new Dictionary<string, object?> { ["enabled"] = true };

        var result = NewProcessor().Process(NewEntry(temp, "src/load.jsx", "src/load.js", Target("es2015"), minify));

        AssertNoProblems(result);
        StringAssert.Contains(temp.Read("src/load.js"), "var __pow = Math.pow;");
        StringAssert.Contains(temp.Read("src/load.js"), "var __async = ");
        var copy = temp.Read("src/load.min.js");
        StringAssert.Contains(copy, "__async(this,null,function*()");
        Assert.DoesNotContain("**", copy);
    }

    [TestMethod]
    public void The_projects_target_applies_to_a_script_that_sets_none()
    {
        using var temp = NewProject();
        temp.Write("webcondenser.json", "{ \"target\": \"es2015\" }");

        AssertNoProblems(NewProcessor().Process(NewEntry(temp, "src/app.jsx", "src/app.js")));
        AssertNoProblems(NewProcessor().Process(NewEntry(temp, "src/app.jsx", "src/kept.js", Target("esnext"))));

        StringAssert.Contains(temp.Read("src/app.js"), "a != null ? a : b");
        StringAssert.Contains(temp.Read("src/kept.js"), "a ?? b");
    }

    [TestMethod]
    public void Es5_is_refused_and_nothing_is_written()
    {
        using var temp = NewProject();

        var result = NewProcessor().Process(NewEntry(temp, "src/app.jsx", "src/app.js", Target("es5")));

        Assert.IsFalse(result.Success);
        Assert.IsTrue(result.Diagnostics.All(d => d.Code == DiagnosticCodes.EngineError));
        var first = result.Diagnostics.First();
        StringAssert.Contains(first.Message, "(\"es5\") is not supported yet");
        Assert.AreEqual(temp.File("src/app.jsx"), first.File);
        Assert.IsFalse(temp.Exists("src/app.js"));
    }

    [TestMethod]
    public void A_target_that_cannot_be_one_is_a_warning()
    {
        using var temp = NewProject();

        var result = NewProcessor().Process(NewEntry(temp, "src/app.jsx", "src/app.js", Target("es2015 --bundle")));

        Assert.IsTrue(result.Success);
        Assert.AreEqual(DiagnosticCodes.OptionNotSupported, result.Diagnostics.Single().Code);
        StringAssert.Contains(temp.Read("src/app.js"), "a ?? b");
    }

    [TestMethod]
    public void A_source_map_is_put_in_the_script_and_names_the_source()
    {
        using var temp = NewProject();

        var onEntry = NewProcessor().Process(NewEntry(temp, "src/app.jsx", "wwwroot/js/app.js", sourceMap: true));
        var inOptions = NewProcessor().Process(NewEntry(temp, "src/app.jsx", "src/other.js", new Dictionary<string, object?> { ["sourceMap"] = true }));

        AssertNoProblems(onEntry);
        AssertNoProblems(inOptions);
        var map = EmbeddedMap(temp.Read("wwwroot/js/app.js"));
        StringAssert.Contains(map, "\"sources\": [\"../../src/app.jsx\"]");
        StringAssert.Contains(map, "\"sourcesContent\": [");
        StringAssert.Contains(EmbeddedMap(temp.Read("src/other.js")), "\"sources\": [\"app.jsx\"]");
        Assert.IsFalse(temp.Exists("wwwroot/js/app.js.tmp"));
    }

    [TestMethod]
    public void A_mistake_names_its_place_and_keeps_the_last_good_output()
    {
        using var temp = NewProject();
        var entry = NewEntry(temp, "src/app.jsx", "src/app.js", sourceMap: true);
        AssertNoProblems(NewProcessor().Process(entry));
        var before = temp.Read("src/app.js");

        var source = temp.Write("src/app.jsx", "const el = <p>;\n");
        var result = NewProcessor(force: true).Process(entry);

        Assert.IsFalse(result.Success);
        var error = result.Diagnostics.Single();
        Assert.AreEqual(DiagnosticCodes.EngineError, error.Code);
        Assert.AreEqual(source, error.File);
        Assert.AreEqual(2, error.Line);
        StringAssert.Contains(error.Message, "closing \"p\" tag");
        Assert.AreEqual(before, temp.Read("src/app.js"));
        Assert.IsEmpty(result.WrittenFiles);
        Assert.IsFalse(temp.Exists("src/app.js.tmp"));
    }

    [TestMethod]
    public void Nothing_is_recompiled_until_the_script_changes()
    {
        using var temp = NewProject();
        File.SetLastWriteTimeUtc(temp.File("src/app.jsx"), DateTime.UtcNow.AddMinutes(-10));
        var entry = NewEntry(temp, "src/app.jsx", "src/app.js");

        var first = NewProcessor().Process(entry);
        var second = NewProcessor().Process(entry);

        File.SetLastWriteTimeUtc(temp.File("src/app.js"), DateTime.UtcNow.AddMinutes(-5));
        temp.Write("src/app.jsx", "const el = <b>new</b>;\n");
        var afterEdit = NewProcessor().Process(entry);
        var forced = NewProcessor(force: true).Process(entry);

        Assert.IsFalse(first.UpToDate);
        Assert.IsTrue(second.UpToDate);
        Assert.IsEmpty(second.WrittenFiles);
        Assert.IsFalse(afterEdit.UpToDate);
        StringAssert.Contains(temp.Read("src/app.js"), "\"new\"");
        Assert.IsFalse(forced.UpToDate);
        Assert.IsEmpty(forced.WrittenFiles, "identical output is not rewritten");
    }

    [TestMethod]
    public void A_missing_input_or_engine_is_an_error()
    {
        using var temp = NewProject();

        var missing = NewProcessor().Process(NewEntry(temp, "src/nope.jsx", "src/nope.js"));
        var noEngine = new CompileProcessor().Process(NewEntry(temp, "src/app.jsx", "src/app.js"));

        Assert.AreEqual(DiagnosticCodes.InputNotFound, missing.Diagnostics.Single().Code);
        Assert.AreEqual(DiagnosticCodes.EngineMissing, noEngine.Diagnostics.Single().Code);
        StringAssert.Contains(noEngine.Diagnostics.Single().Message, "esbuild");
    }

    [TestMethod]
    public void Clean_removes_the_outputs_and_keeps_the_source()
    {
        using var temp = NewProject();
        var entry = NewEntry(temp, "src/app.jsx", "src/app.js", minify: new Dictionary<string, object?> { ["enabled"] = true });
        AssertNoProblems(NewProcessor().Process(entry));

        var deleted = CompileProcessor.Clean(entry);

        Assert.HasCount(2, deleted);
        Assert.IsTrue(temp.Exists("src/app.jsx"));
        Assert.IsFalse(temp.Exists("src/app.js"));
        Assert.IsFalse(temp.Exists("src/app.min.js"));
    }

    [TestMethod]
    public void A_project_compiles_its_scripts_before_it_bundles_them()
    {
        using var temp = NewProject();
        temp.Write("webcondenser.json", @"{
  ""compile"": [
    { ""inputFile"": ""src/app.jsx"", ""outputFile"": ""wwwroot/js/app.js"", ""minify"": { ""enabled"": false } }
  ],
  ""bundles"": [
    { ""outputFileName"": ""wwwroot/js/all.min.js"", ""inputFiles"": [ ""wwwroot/js/app.js"" ] }
  ]
}");
        var processor = new ProjectProcessor(new ProjectProcessorOptions { EsbuildPath = TestEngine.EsbuildPath });

        var result = processor.Process(temp.Path);

        Assert.IsEmpty(result.AllDiagnostics.ToList(), string.Join(Environment.NewLine, result.AllDiagnostics.Select(d => d.ToString())));
        CollectionAssert.AreEqual(new[] { EngineKind.Esbuild }, ProjectProcessor.RequiredEngines(temp.Path).ToArray());
        StringAssert.Contains(temp.Read("wwwroot/js/all.min.js"), "React.createElement(\"p\"");

        var again = processor.Process(temp.Path);
        Assert.IsTrue(again.Compiled[0].UpToDate);
        Assert.IsTrue(again.Bundles.All(b => b.UpToDate));
    }

    [TestMethod]
    public void The_old_config_files_drive_scripts_too()
    {
        using var temp = NewProject();
        temp.Write("compilerconfig.json", @"[ { ""inputFile"": ""src/app.jsx"", ""outputFile"": ""js/app.js"", ""options"": { ""compact"": false } } ]");
        temp.Write("compilerconfig.json.defaults", @"{ ""compilers"": { ""babel"": { ""sourceMap"": true, ""target"": ""es2015"" } }, ""minifiers"": { ""javascript"": { ""enabled"": true, ""termSemicolons"": true, ""gzip"": true } } }");
        var processor = new ProjectProcessor(new ProjectProcessorOptions { EsbuildPath = TestEngine.EsbuildPath });

        var result = processor.Process(temp.Path);

        Assert.IsEmpty(result.AllDiagnostics.ToList(), string.Join(Environment.NewLine, result.AllDiagnostics.Select(d => d.ToString())));
        StringAssert.Contains(temp.Read("js/app.js"), "a != null ? a : b");
        StringAssert.Contains(temp.Read("js/app.js"), MapPrefix);
        Assert.DoesNotContain("??", temp.Read("js/app.min.js"));
        Assert.IsTrue(temp.Exists("js/app.min.js.gz"));
    }
}

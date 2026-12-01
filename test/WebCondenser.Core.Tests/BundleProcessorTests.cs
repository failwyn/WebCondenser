using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using WebCondenser.Internal;

namespace WebCondenser.Tests;

// These run the real esbuild.
[TestClass]
[TestCategory("Integration")]
public class BundleProcessorTests
{
    private const string One = "/*! keep me */\nvar counter = 0;\nfunction bumpCounter(step) {\n  var localName = step || 1;\n  counter += localName;\n  return counter;\n}\n";
    private const string Two = "\"use strict\";\n(function () {\n  var uniqueLocalValue = bumpCounter(2);\n  window.total = uniqueLocalValue;\n})();\n";

    private static BundleProcessor NewProcessor(bool force = false) =>
        new BundleProcessor(new BundleProcessorOptions { EsbuildPath = TestEngine.EsbuildPath, Force = force });

    private static Bundle NewBundle(TempDir temp, string output, string[] inputs, bool sourceMap = false, Dictionary<string, object?>? minify = null, string? sourceRoot = null) =>
        new Bundle(temp.File("bundleconfig.json"), output, inputs, new MinifySettings(minify), sourceMap, sourceRoot);

    private static void AssertNoProblems(BundleResult result) =>
        Assert.IsEmpty(result.Diagnostics, string.Join(Environment.NewLine, result.Diagnostics.Select(d => d.ToString())));

    [TestMethod]
    public void A_script_bundle_gets_a_concatenated_and_a_minified_file()
    {
        using var temp = new TempDir();
        temp.Write("js/one.js", One);
        temp.Write("js/two.js", Two);

        BundleResult result = NewProcessor().Process(NewBundle(temp, "out/all.js", new[] { "js/one.js", "js/two.js" }));

        AssertNoProblems(result);
        Assert.AreEqual(One + Environment.NewLine + Two, temp.Read("out/all.js"));

        string min = temp.Read("out/all.min.js");
        Assert.IsTrue(min.Length < One.Length + Two.Length);
        StringAssert.StartsWith(min, "/*! keep me */");
        StringAssert.Contains(min, "function bumpCounter(", "top-level names must stay global");
        StringAssert.Contains(min, "var counter=0");
        Assert.DoesNotContain("localName", min, "locals are renamed");
        Assert.DoesNotContain("sourceMappingURL", min);
        Assert.IsFalse(min.EndsWith("\n", StringComparison.Ordinal));
        Assert.IsFalse(temp.Exists("out/all.min.js.map"));
        CollectionAssert.AreEquivalent(new[] { temp.File("out/all.js"), temp.File("out/all.min.js") }, result.WrittenFiles.ToArray());
    }

    [TestMethod]
    public void An_output_named_min_is_only_written_minified()
    {
        using var temp = new TempDir();
        temp.Write("js/one.js", One);
        temp.Write("js/two.js", Two);

        BundleResult result = NewProcessor().Process(NewBundle(temp, "out/all.min.js", new[] { "js/one.js", "js/two.js" }));

        AssertNoProblems(result);
        CollectionAssert.AreEqual(new[] { temp.File("out/all.min.js") }, result.WrittenFiles.ToArray());
        Assert.IsFalse(temp.Exists("out/all.js"));
    }

    [TestMethod]
    public void A_source_map_points_back_at_the_original_files()
    {
        using var temp = new TempDir();
        temp.Write("js/one.js", One);
        temp.Write("js/sub dir/two.js", Two);

        BundleResult result = NewProcessor().Process(
            NewBundle(temp, "out/all.min.js", new[] { "js/one.js", "js/sub dir/two.js" }, sourceMap: true, sourceRoot: "/root/"));

        AssertNoProblems(result);
        string min = temp.Read("out/all.min.js");
        StringAssert.EndsWith(min, "\n//# sourceMappingURL=all.min.js.map");

        string json = temp.Read("out/all.min.js.map");
        StringAssert.Contains(json, "\"file\":\"all.min.js\"");
        StringAssert.Contains(json, "\"sourceRoot\":\"/root/\"");
        StringAssert.Contains(json, "\"sources\":[\"../js/one.js\",\"../js/sub%20dir/two.js\"]");

        // Find a call that only exists in the second file and follow the map back to it.
        string[] lines = min.Split('\n');
        int line = Array.FindIndex(lines, l => l.Contains("bumpCounter(2)"));
        int column = lines[line].IndexOf("bumpCounter(2)", StringComparison.Ordinal);
        SourceMap map = SourceMap.Parse(json.Replace("\"sourceRoot\":\"/root/\",", string.Empty), temp.File("out"));

        Assert.IsTrue(map.TryLookup(line, column, out Segment segment));
        Assert.AreEqual(temp.File("js/sub dir/two.js"), map.Sources[segment.Source]);
        Assert.AreEqual(2, segment.SrcLine, "zero-based line of 'bumpCounter(2)' in two.js");
        Assert.AreEqual(Two.Split('\n')[2].IndexOf("bumpCounter", StringComparison.Ordinal), segment.SrcCol);
    }

    [TestMethod]
    public void A_missing_input_is_reported_and_the_rest_is_bundled()
    {
        using var temp = new TempDir();
        temp.Write("js/one.js", One);

        BundleResult result = NewProcessor().Process(NewBundle(temp, "out/all.min.js", new[] { "js/one.js", "js/gone.js" }));

        Assert.IsTrue(result.Success);
        Assert.AreEqual(DiagnosticCodes.InputNotFound, result.Diagnostics.Single().Code);
        StringAssert.Contains(temp.Read("out/all.min.js"), "bumpCounter");
    }

    [TestMethod]
    public void A_syntax_error_names_the_real_file_and_keeps_the_last_good_output()
    {
        using var temp = new TempDir();
        temp.Write("js/one.js", One);
        temp.Write("js/two.js", Two);
        Bundle bundle = NewBundle(temp, "out/all.min.js", new[] { "js/one.js", "js/two.js" }, sourceMap: true);
        AssertNoProblems(NewProcessor().Process(bundle));
        string before = temp.Read("out/all.min.js");

        string broken = temp.Write("js/two.js", "var ok = 1;\nvar b = = 2;\n");
        BundleResult result = NewProcessor(force: true).Process(bundle);

        Assert.IsFalse(result.Success);
        Diagnostic error = result.Diagnostics.Single(d => d.Severity == DiagnosticSeverity.Error);
        Assert.AreEqual(DiagnosticCodes.EngineError, error.Code);
        Assert.AreEqual(broken, error.File);
        Assert.AreEqual(2, error.Line);
        Assert.AreEqual(9, error.Column);
        Assert.AreEqual(before, temp.Read("out/all.min.js"));
        Assert.IsEmpty(result.WrittenFiles);
    }

    [TestMethod]
    public void Outputs_newer_than_the_inputs_are_not_rebuilt()
    {
        using var temp = new TempDir();
        string one = temp.Write("js/one.js", One);
        string config = temp.Write("bundleconfig.json", "[]");
        DateTime past = DateTime.UtcNow.AddMinutes(-10);
        File.SetLastWriteTimeUtc(one, past);
        File.SetLastWriteTimeUtc(config, past);
        Bundle bundle = NewBundle(temp, "out/all.min.js", new[] { "js/one.js" });

        BundleResult first = NewProcessor().Process(bundle);
        BundleResult second = NewProcessor().Process(bundle);
        BundleResult forced = NewProcessor(force: true).Process(bundle);

        Assert.IsFalse(first.UpToDate);
        Assert.HasCount(1, first.WrittenFiles);
        Assert.IsTrue(second.UpToDate);
        Assert.IsEmpty(second.WrittenFiles);
        Assert.IsFalse(forced.UpToDate);
        Assert.IsEmpty(forced.WrittenFiles, "identical content is not rewritten");
        Assert.HasCount(1, forced.UnchangedFiles);
    }

    [TestMethod]
    public void An_edited_input_triggers_a_rebuild()
    {
        using var temp = new TempDir();
        string one = temp.Write("js/one.js", One);
        Bundle bundle = NewBundle(temp, "out/all.min.js", new[] { "js/one.js" });
        NewProcessor().Process(bundle);
        File.SetLastWriteTimeUtc(temp.File("out/all.min.js"), DateTime.UtcNow.AddMinutes(-10));

        temp.Write("js/one.js", One + "var added = true;\n");
        BundleResult result = NewProcessor().Process(bundle);

        Assert.IsFalse(result.UpToDate);
        StringAssert.Contains(temp.Read("out/all.min.js"), "added");
        Assert.IsNotNull(one);
    }

    [TestMethod]
    public void A_file_removed_from_or_added_to_a_pattern_triggers_a_rebuild_whatever_its_date()
    {
        using var temp = new TempDir();
        DateTime past = DateTime.UtcNow.AddMinutes(-10);
        foreach (string name in new[] { "js/parts/a.js", "js/parts/old.js" })
        {
            File.SetLastWriteTimeUtc(temp.Write(name, "var " + Path.GetFileNameWithoutExtension(name) + "Marker = 1;\n"), past);
        }

        File.SetLastWriteTimeUtc(temp.Write("bundleconfig.json", "[]"), past);
        Bundle bundle = NewBundle(temp, "out/all.min.js", new[] { "js/parts/*.js" });
        NewProcessor().Process(bundle);
        Assert.IsTrue(NewProcessor().Process(bundle).UpToDate);

        File.Delete(temp.File("js/parts/old.js"));
        BundleResult afterRemoval = NewProcessor().Process(bundle);

        Assert.IsFalse(afterRemoval.UpToDate);
        Assert.DoesNotContain("oldMarker", temp.Read("out/all.min.js"));

        File.SetLastWriteTimeUtc(temp.Write("js/parts/plugin.js", "var pluginMarker = 1;\n"), new DateTime(2019, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        BundleResult afterAddition = NewProcessor().Process(bundle);

        Assert.IsFalse(afterAddition.UpToDate);
        StringAssert.Contains(temp.Read("out/all.min.js"), "pluginMarker");
        Assert.IsTrue(NewProcessor().Process(bundle).UpToDate);
    }

    [TestMethod]
    public void A_stylesheet_bundle_repoints_urls_and_keeps_one_charset()
    {
        using var temp = new TempDir();
        temp.Write("src/css/a.css", "@charset \"utf-8\";\n/*! legal */\n.a::before { content: 'é'; background: url(\"../img/a.png\"); }\n");
        temp.Write("src/css/b.css", "@charset \"utf-8\";\n.b { background: url(img/b.png?v=1); margin: 0px 0px 0px 0px; }\n.c::after { content: 'ü'; }\n");

        BundleResult result = NewProcessor().Process(
            NewBundle(temp, "dist/all.css", new[] { "src/css/a.css", "src/css/b.css" }, sourceMap: true));

        AssertNoProblems(result);
        string min = temp.Read("dist/all.min.css");
        string[] lines = min.Split('\n');
        Assert.AreEqual("@charset \"UTF-8\";", lines[0]);
        Assert.AreEqual(1, min.Split(new[] { "@charset" }, StringSplitOptions.None).Length - 1, "exactly one @charset");
        StringAssert.Contains(min, "url(../src/img/a.png)");
        StringAssert.Contains(min, "url(../src/css/img/b.png?v=1)");
        StringAssert.Contains(min, "margin:0");
        StringAssert.Contains(min, "/*! legal */");
        StringAssert.EndsWith(min, "\n/*# sourceMappingURL=all.min.css.map */");

        // The un-minified bundle gets the same url treatment.
        StringAssert.Contains(temp.Read("dist/all.css"), "url(\"../src/img/a.png\")");

        // A selector from the second file, after edits to both parts, still maps to its own source.
        SourceMap map = SourceMap.Parse(temp.Read("dist/all.min.css.map"), temp.File("dist"));
        int line = Array.FindIndex(lines, l => l.Contains(".c:after"));
        int column = lines[line].IndexOf(".c:after", StringComparison.Ordinal);
        Assert.IsTrue(map.TryLookup(line, column, out Segment segment));
        Assert.AreEqual(temp.File("src/css/b.css"), map.Sources[segment.Source]);
        Assert.AreEqual(2, segment.SrcLine);
        Assert.AreEqual(0, segment.SrcCol);
    }

    [TestMethod]
    public void A_compiled_stylesheet_maps_through_to_its_scss()
    {
        using var temp = new TempDir();
        temp.Write("scss/site.scss", ".x {\n  color: blue;\n}\n");
        temp.Write("css/site.css", ".x {\n  color: blue;\n}\n/*# sourceMappingURL=site.css.map */");
        temp.Write("css/site.css.map", "{\"version\":3,\"sourceRoot\":\"\",\"sources\":[\"../scss/site.scss\"],\"names\":[],\"mappings\":\"AAAA;EACE\",\"file\":\"site.css\"}");

        BundleResult result = NewProcessor().Process(NewBundle(temp, "css/site.min.css", new[] { "css/site.css" }, sourceMap: true));

        AssertNoProblems(result);
        StringAssert.Contains(temp.Read("css/site.min.css.map"), "\"sources\":[\"../scss/site.scss\"]");
    }

    [TestMethod]
    public void Gzip_writes_a_compressed_copy()
    {
        using var temp = new TempDir();
        temp.Write("js/one.js", One);

        BundleResult result = NewProcessor().Process(
            NewBundle(temp, "out/all.min.js", new[] { "js/one.js" }, minify: new Dictionary<string, object?> { ["gzip"] = true }));

        AssertNoProblems(result);
        using var gzip = new GZipStream(File.OpenRead(temp.File("out/all.min.js.gz")), CompressionMode.Decompress);
        using var reader = new StreamReader(gzip, Encoding.UTF8);
        Assert.AreEqual(temp.Read("out/all.min.js"), reader.ReadToEnd());
    }

    [TestMethod]
    public void A_compressed_copy_with_the_same_content_is_left_alone()
    {
        using var temp = new TempDir();
        temp.Write("js/one.js", One);
        Bundle bundle = NewBundle(temp, "out/all.min.js", new[] { "js/one.js" }, minify: new Dictionary<string, object?> { ["gzip"] = true });
        AssertNoProblems(NewProcessor().Process(bundle));

        // The same content as another runtime or tool would have packed it.
        string gz = temp.File("out/all.min.js.gz");
        using (var other = new GZipStream(File.Create(gz), CompressionLevel.NoCompression))
        {
            byte[] content = File.ReadAllBytes(temp.File("out/all.min.js"));
            other.Write(content, 0, content.Length);
        }

        byte[] before = File.ReadAllBytes(gz);
        BundleResult same = NewProcessor(force: true).Process(bundle);
        CollectionAssert.AreEqual(before, File.ReadAllBytes(gz));
        CollectionAssert.Contains(same.UnchangedFiles.ToArray(), gz);

        File.WriteAllBytes(gz, new byte[] { 1, 2, 3 });
        BundleResult repaired = NewProcessor(force: true).Process(bundle);
        CollectionAssert.Contains(repaired.WrittenFiles.ToArray(), gz);
    }

    [TestMethod]
    public void Disabled_minification_only_concatenates_and_needs_no_engine()
    {
        using var temp = new TempDir();
        temp.Write("js/one.js", One);
        temp.Write("js/two.js", Two);
        var processor = new BundleProcessor();

        BundleResult result = processor.Process(
            NewBundle(temp, "out/all.min.js", new[] { "js/one.js", "js/two.js" }, minify: new Dictionary<string, object?> { ["enabled"] = false }));

        AssertNoProblems(result);
        Assert.AreEqual(One + Environment.NewLine + Two, temp.Read("out/all.min.js"));
    }

    [TestMethod]
    public void Minifying_without_an_engine_is_an_error()
    {
        using var temp = new TempDir();
        temp.Write("js/one.js", One);

        BundleResult result = new BundleProcessor().Process(NewBundle(temp, "out/all.min.js", new[] { "js/one.js" }));

        Assert.AreEqual(DiagnosticCodes.EngineMissing, result.Diagnostics.Single().Code);
        Assert.IsFalse(result.Success);
    }

    [TestMethod]
    public void Html_bundles_are_skipped_with_a_warning()
    {
        using var temp = new TempDir();
        temp.Write("a.html", "<p>a</p>");

        BundleResult result = NewProcessor().Process(NewBundle(temp, "out/all.min.html", new[] { "a.html" }));

        Assert.IsTrue(result.Success);
        Assert.AreEqual(DiagnosticCodes.HtmlNotSupported, result.Diagnostics.Single().Code);
        Assert.IsFalse(temp.Exists("out/all.min.html"));
    }

    [TestMethod]
    public void Local_names_survive_when_renaming_is_off()
    {
        using var temp = new TempDir();
        temp.Write("js/one.js", One);

        NewProcessor().Process(NewBundle(temp, "out/all.min.js", new[] { "js/one.js" }, minify: new Dictionary<string, object?> { ["renameLocals"] = false }));

        StringAssert.Contains(temp.Read("out/all.min.js"), "localName");
    }

    [TestMethod]
    public void Multiple_lines_mode_keeps_line_breaks()
    {
        using var temp = new TempDir();
        temp.Write("js/one.js", One);

        NewProcessor().Process(NewBundle(temp, "out/all.min.js", new[] { "js/one.js" }, minify: new Dictionary<string, object?> { ["outputMode"] = "multipleLines" }));

        Assert.IsTrue(temp.Read("out/all.min.js").Split('\n').Length > 3);
    }

    [TestMethod]
    public void A_single_file_can_be_minified_next_to_itself()
    {
        using var temp = new TempDir();
        temp.Write("js/one.js", One);

        BundleResult result = NewProcessor().Process(NewBundle(temp, "js/one.js", new[] { "js/one.js" }));

        AssertNoProblems(result);
        Assert.AreEqual(One, temp.Read("js/one.js"), "the source is untouched");
        CollectionAssert.AreEqual(new[] { temp.File("js/one.min.js") }, result.WrittenFiles.ToArray());
    }

    [TestMethod]
    public void Non_ascii_text_is_kept_or_escaped_as_configured()
    {
        using var temp = new TempDir();
        temp.Write("js/text.js", "var greeting = 'café';\n");

        NewProcessor().Process(NewBundle(temp, "out/plain.min.js", new[] { "js/text.js" }));
        NewProcessor().Process(NewBundle(temp, "out/escaped.min.js", new[] { "js/text.js" }, minify: new Dictionary<string, object?> { ["alwaysEscapeNonAscii"] = true }));

        StringAssert.Contains(temp.Read("out/plain.min.js"), "café");
        StringAssert.Contains(temp.Read("out/escaped.min.js"), "caf\\xE9");
    }

    [TestMethod]
    public void Modern_syntax_is_left_as_written_and_no_helpers_reach_the_global_scope()
    {
        using var temp = new TempDir();
        temp.Write("js/a.js", "(function () {\n  class Point { x = 1; static origin = new Point(); }\n  window.merged = function (first, second) { return { ...first, ...second, at: first?.at ?? Point.origin }; };\n})();\n");
        temp.Write("js/b.js", "(function () {\n  window.copy = function (value) { const { skip, ...rest } = value; return { ...rest }; };\n})();\n");

        BundleResult result = NewProcessor().Process(NewBundle(temp, "out/all.min.js", new[] { "js/a.js", "js/b.js" }));

        AssertNoProblems(result);
        string[] lines = temp.Read("out/all.min.js").Split('\n');
        Assert.HasCount(2, lines);
        StringAssert.Contains(lines[0], "...");
        StringAssert.Contains(lines[0], "?.");
        StringAssert.Contains(lines[0], "??");
        StringAssert.Contains(lines[0], "static origin=");
        Assert.IsTrue(lines.All(l => l.StartsWith("(", StringComparison.Ordinal)), "each file still starts with its own wrapper, with nothing declared before it");
    }

    [TestMethod]
    public void A_target_below_the_scripts_own_syntax_is_refused()
    {
        using var temp = new TempDir();
        string spread = temp.Write("js/a.js", "(function () {\n  window.merged = function (first, second) { return { ...first, ...second }; };\n})();\n");
        temp.Write("js/plain.js", "var plain = 1;\n");
        var minify = new Dictionary<string, object?> { ["target"] = "es2017" };

        BundleResult result = NewProcessor().Process(NewBundle(temp, "out/all.min.js", new[] { "js/a.js", "js/plain.js" }, minify: minify));

        Assert.IsFalse(result.Success);
        Diagnostic error = result.Diagnostics.Single();
        Assert.AreEqual(DiagnosticCodes.TargetTooLow, error.Code);
        Assert.AreEqual(spread, error.File);
        StringAssert.Contains(error.Message, "es2017");
        StringAssert.Contains(error.Message, "__spreadValues");
        Assert.IsFalse(temp.Exists("out/all.min.js"));
    }

    [TestMethod]
    public void A_lower_target_is_fine_when_the_scripts_fit_it()
    {
        using var temp = new TempDir();
        temp.Write("js/a.js", "var __extends = function (d, b) { d.prototype = b.prototype; };\nvar settings = window.settings == null ? {} : window.settings;\n");
        var minify = new Dictionary<string, object?> { ["target"] = "es2015" };

        BundleResult result = NewProcessor().Process(NewBundle(temp, "out/all.min.js", new[] { "js/a.js" }, minify: minify));

        AssertNoProblems(result);
        string min = temp.Read("out/all.min.js");
        StringAssert.Contains(min, "__extends");
        Assert.DoesNotContain("??", min, "the minifier may not use syntax newer than the target");
    }

    [TestMethod]
    public void Many_inputs_are_split_across_command_lines()
    {
        using var temp = new TempDir();
        string folder = new string('d', 120);
        var inputs = new List<string>();
        for (int i = 0; i < 400; i++)
        {
            string name = $"{folder}/file-number-{i:D4}.js";
            temp.Write(name, $"var value{i} = {i};\n");
            inputs.Add(name);
        }

        BundleResult result = NewProcessor().Process(NewBundle(temp, "out/all.min.js", inputs.ToArray()));

        AssertNoProblems(result);
        string min = temp.Read("out/all.min.js");
        Assert.AreEqual(400, min.Split('\n').Length);
        StringAssert.StartsWith(min, "var value0=0;");
        StringAssert.EndsWith(min, "var value399=399;");
    }

    [TestMethod]
    public void Clean_removes_outputs_but_never_an_input()
    {
        using var temp = new TempDir();
        temp.Write("js/one.js", One);
        Bundle bundle = NewBundle(temp, "js/one.js", new[] { "js/one.js" }, sourceMap: true, minify: new Dictionary<string, object?> { ["gzip"] = true });
        AssertNoProblems(NewProcessor().Process(bundle));
        Assert.IsTrue(temp.Exists("js/one.min.js.map"));

        IReadOnlyList<string> deleted = BundleProcessor.Clean(bundle);

        Assert.HasCount(3, deleted);
        Assert.IsTrue(temp.Exists("js/one.js"));
        Assert.IsFalse(temp.Exists("js/one.min.js"));
        Assert.IsFalse(temp.Exists("js/one.min.js.map"));
        Assert.IsFalse(temp.Exists("js/one.min.js.gz"));
    }

    [TestMethod]
    public void A_config_file_is_processed_end_to_end()
    {
        using var temp = new TempDir();
        temp.Write("js/one.js", One);
        temp.Write("css/a.css", ".a { color: #ff0000 }");
        string config = temp.Write("bundleconfig.json", @"[
  // scripts
  { ""outputFileName"": ""out/app.min.js"", ""inputFiles"": [ ""js/one.js"" ] },
  { ""outputFileName"": ""out/app.min.css"", ""inputFiles"": [ ""css/a.css"" ], ""minify"": { ""enabled"": true, ""commentMode"": ""none"" } },
]");

        ConfigProcessResult result = NewProcessor().ProcessConfig(config);

        Assert.IsTrue(result.Success, string.Join(Environment.NewLine, result.AllDiagnostics.Select(d => d.ToString())));
        Assert.HasCount(2, result.Bundles);
        Assert.AreEqual(".a{color:red}", temp.Read("out/app.min.css"));
    }
}

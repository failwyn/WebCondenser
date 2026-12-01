using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace WebCondenser.Tests;

[TestClass]
public class AllowedOutputTests
{
    private static readonly Dictionary<string, object?> NoMinify = new Dictionary<string, object?> { ["enabled"] = false };

    private static Func<string, bool> Below(string folder) =>
        file => file.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    [TestMethod]
    public void A_bundle_is_made_only_where_the_host_allows()
    {
        using var temp = new TempDir();
        temp.Write("app/js/one.js", "var one = 1;\n");
        string config = temp.File("app/bundleconfig.json");
        var processor = new BundleProcessor(new BundleProcessorOptions { AllowOutput = Below(temp.File("app")) });

        BundleResult inside = processor.Process(new Bundle(config, "out/all.js", new[] { "js/one.js" }, new MinifySettings(NoMinify)));
        BundleResult outside = processor.Process(new Bundle(config, "../elsewhere/start.cmd", new[] { "js/one.js" }, new MinifySettings(NoMinify)));

        Assert.IsTrue(inside.Success);
        Assert.IsTrue(temp.Exists("app/out/all.js"));
        Assert.IsFalse(outside.Success);
        Assert.IsEmpty(outside.WrittenFiles);
        Assert.IsFalse(Directory.Exists(temp.File("elsewhere")));
        Assert.AreEqual(DiagnosticCodes.OutputNotAllowed, outside.Diagnostics.Single().Code);
        StringAssert.Contains(outside.Diagnostics.Single().Message, temp.File("elsewhere/start.cmd"));
    }

    [TestMethod]
    public void Without_a_check_a_bundle_may_be_written_anywhere()
    {
        using var temp = new TempDir();
        temp.Write("app/js/one.js", "var one = 1;\n");

        BundleResult result = new BundleProcessor().Process(
            new Bundle(temp.File("app/bundleconfig.json"), "../shared/all.js", new[] { "js/one.js" }, new MinifySettings(NoMinify)));

        Assert.IsTrue(result.Success);
        Assert.IsTrue(temp.Exists("shared/all.js"));
    }

    [TestMethod]
    public void A_stylesheet_is_not_compiled_to_a_place_the_host_refuses()
    {
        using var temp = new TempDir();
        temp.Write("app/scss/site.scss", ".a { color: red; }\n");
        var entry = new CompileEntry(temp.File("app/compilerconfig.json"), "scss/site.scss", "../elsewhere/site.css");

        CompileResult result = new CompileProcessor(new CompileProcessorOptions { AllowOutput = Below(temp.File("app")) }).Process(entry);

        Assert.IsFalse(result.Success);
        Assert.AreEqual(DiagnosticCodes.OutputNotAllowed, result.Diagnostics.Single().Code);
        Assert.IsFalse(Directory.Exists(temp.File("elsewhere")));
    }

    [TestMethod]
    public void A_project_build_passes_the_check_on_and_builds_the_rest()
    {
        using var temp = new TempDir();
        temp.Write("app/js/one.js", "var one = 1;\n");
        temp.Write("app/bundleconfig.json", @"[
  { ""outputFileName"": ""../elsewhere/all.js"", ""inputFiles"": [ ""js/one.js"" ], ""minify"": { ""enabled"": false } },
  { ""outputFileName"": ""out/all.js"", ""inputFiles"": [ ""js/one.js"" ], ""minify"": { ""enabled"": false } }
]");
        var asked = new List<string>();
        var options = new ProjectProcessorOptions
        {
            AllowOutput = file =>
            {
                asked.Add(file);
                return Below(temp.File("app"))(file);
            },
        };

        ProjectResult result = new ProjectProcessor(options).Process(temp.File("app"));

        Assert.IsFalse(result.Success);
        CollectionAssert.AreEqual(new[] { temp.File("elsewhere/all.js"), temp.File("app/out/all.js") }, asked);
        Assert.IsTrue(temp.Exists("app/out/all.js"));
        Assert.IsFalse(temp.Exists("elsewhere/all.js"));
    }

    [TestMethod]
    public void Clean_deletes_only_the_files_the_settings_produce()
    {
        using var temp = new TempDir();
        temp.Write("lib/x.js", "var x = 1;\n");
        temp.Write("lib/x.min.js", "an earlier build's output");
        temp.Write("lib/x.min.js.map", "the vendor's own map, kept in the repository");
        temp.Write("lib/x.min.js.gz", "someone else's file");
        temp.Write("scss/site.scss", ".a { color: red; }\n");
        temp.Write("css/site.css", "an earlier build's output");
        temp.Write("css/site.min.css", "kept by hand");
        temp.Write("bundleconfig.json", @"[ { ""outputFileName"": ""lib/x.min.js"", ""inputFiles"": [ ""lib/x.js"" ] } ]");
        temp.Write("compilerconfig.json", @"[ { ""inputFile"": ""scss/site.scss"", ""outputFile"": ""css/site.css"", ""minify"": { ""enabled"": false } } ]");

        CleanResult result = ProjectProcessor.Clean(temp.Path);

        CollectionAssert.AreEquivalent(new[] { temp.File("lib/x.min.js"), temp.File("css/site.css") }, result.DeletedFiles.ToArray());
        Assert.IsTrue(temp.Exists("lib/x.min.js.map"));
        Assert.IsTrue(temp.Exists("lib/x.min.js.gz"));
        Assert.IsTrue(temp.Exists("css/site.min.css"));
        Assert.IsTrue(temp.Exists("lib/x.js"));
    }

    [TestMethod]
    public void Clean_takes_the_map_and_the_compressed_copy_when_the_bundle_asks_for_them()
    {
        using var temp = new TempDir();
        temp.Write("js/one.js", "var one = 1;\n");
        temp.Write("bundleconfig.json", @"[ { ""outputFileName"": ""out/all.js"", ""inputFiles"": [ ""js/one.js"" ], ""sourceMap"": true, ""minify"": { ""gzip"": true } } ]");
        foreach (string file in new[] { "out/all.js", "out/all.min.js", "out/all.min.js.map", "out/all.min.js.gz", "out/all.js.gz" })
        {
            temp.Write(file, "x");
        }

        CleanResult result = ProjectProcessor.Clean(temp.Path);

        CollectionAssert.AreEquivalent(
            new[] { "out/all.js", "out/all.min.js", "out/all.min.js.map", "out/all.min.js.gz" }.Select(temp.File).ToArray(),
            result.DeletedFiles.ToArray());
        Assert.IsTrue(temp.Exists("out/all.js.gz"), "the joined file is not the one that is compressed");
    }

    [TestMethod]
    public void Clean_leaves_alone_what_a_build_would_not_be_allowed_to_write()
    {
        using var temp = new TempDir();
        temp.Write("app/js/one.js", "var one = 1;\n");
        temp.Write("app/scss/site.scss", ".a { color: red; }\n");
        temp.Write("app/bundleconfig.json", @"[
  { ""outputFileName"": ""../elsewhere/all.js"", ""inputFiles"": [ ""js/one.js"" ] },
  { ""outputFileName"": ""out/all.js"", ""inputFiles"": [ ""js/one.js"" ] }
]");
        temp.Write("app/compilerconfig.json", @"[ { ""inputFile"": ""scss/site.scss"", ""outputFile"": ""../elsewhere/site.css"" } ]");
        temp.Write("elsewhere/all.js", "someone else's file");
        temp.Write("elsewhere/site.css", "someone else's file");
        temp.Write("app/out/all.js", "var one = 1;");

        CleanResult guarded = ProjectProcessor.Clean(temp.File("app"), Below(temp.File("app")));

        CollectionAssert.AreEqual(new[] { temp.File("app/out/all.js") }, guarded.DeletedFiles.ToArray());
        Assert.IsFalse(guarded.Success);
        Assert.AreEqual(2, guarded.Diagnostics.Count(d => d.Code == DiagnosticCodes.OutputNotAllowed));
        Assert.IsTrue(temp.Exists("elsewhere/all.js"));
        Assert.IsTrue(temp.Exists("elsewhere/site.css"));

        CleanResult open = ProjectProcessor.Clean(temp.File("app"));

        Assert.IsTrue(open.Success);
        Assert.IsFalse(temp.Exists("elsewhere/all.js"));
        Assert.IsFalse(temp.Exists("elsewhere/site.css"));
    }
}

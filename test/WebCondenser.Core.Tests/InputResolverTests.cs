using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace WebCondenser.Tests;

[TestClass]
public class InputResolverTests
{
    private static Bundle NewBundle(TempDir temp, string output, params string[] inputs) =>
        new Bundle(temp.File("bundleconfig.json"), output, inputs);

    private static string[] Names(TempDir temp, IEnumerable<string> files) =>
        files.Select(f => WebCondenser.Internal.PathUtil.GetRelativePath(temp.Path, f)!).ToArray();

    [TestMethod]
    public void Explicit_files_keep_their_config_order()
    {
        using var temp = new TempDir();
        temp.Write("js/b.js", "b");
        temp.Write("js/a.js", "a");

        ResolvedInputs inputs = InputResolver.Resolve(NewBundle(temp, "out/all.js", "js/b.js", "js/a.js"));

        CollectionAssert.AreEqual(new[] { "js/b.js", "js/a.js" }, Names(temp, inputs.Files));
    }

    [TestMethod]
    public void A_missing_file_is_skipped_with_a_warning()
    {
        using var temp = new TempDir();
        temp.Write("js/a.js", "a");
        var diagnostics = new List<Diagnostic>();

        ResolvedInputs inputs = InputResolver.Resolve(NewBundle(temp, "out/all.js", "js/a.js", "js/gone.js"), diagnostics);

        CollectionAssert.AreEqual(new[] { "js/a.js" }, Names(temp, inputs.Files));
        CollectionAssert.AreEqual(new[] { "js/gone.js" }, Names(temp, inputs.Missing));
        Assert.AreEqual(DiagnosticCodes.InputNotFound, diagnostics.Single().Code);
        Assert.AreEqual(DiagnosticSeverity.Warning, diagnostics.Single().Severity);
    }

    [TestMethod]
    public void A_glob_expands_in_a_stable_order_and_skips_the_outputs()
    {
        using var temp = new TempDir();
        temp.Write("js/b.js", "b");
        temp.Write("js/A.js", "a");
        temp.Write("js/sub/c.js", "c");
        temp.Write("js/notes.txt", "t");
        temp.Write("js/all.js", "previous output");
        temp.Write("js/all.min.js", "previous output");

        ResolvedInputs inputs = InputResolver.Resolve(NewBundle(temp, "js/all.js", "js/**/*.js"));

        CollectionAssert.AreEqual(new[] { "js/A.js", "js/b.js", "js/sub/c.js" }, Names(temp, inputs.Files));
    }

    [TestMethod]
    public void An_exclusion_removes_matching_files()
    {
        using var temp = new TempDir();
        temp.Write("js/a.js", "a");
        temp.Write("js/a.min.js", "a");
        temp.Write("js/vendor/v.js", "v");

        ResolvedInputs inputs = InputResolver.Resolve(NewBundle(temp, "out/all.js", "js/**/*.js", "!js/**/*.min.js", "!js/vendor/**"));

        CollectionAssert.AreEqual(new[] { "js/a.js" }, Names(temp, inputs.Files));
    }

    [TestMethod]
    public void A_folder_contributes_its_files_of_the_output_type()
    {
        using var temp = new TempDir();
        temp.Write("css/b.css", "b");
        temp.Write("css/a.css", "a");
        temp.Write("css/skip.js", "x");
        temp.Write("css/sub/deep.css", "d");

        ResolvedInputs inputs = InputResolver.Resolve(NewBundle(temp, "out/all.css", "css"));

        CollectionAssert.AreEqual(new[] { "css/a.css", "css/b.css" }, Names(temp, inputs.Files));
    }

    [TestMethod]
    public void Explicit_files_come_before_and_are_not_repeated_by_a_glob()
    {
        using var temp = new TempDir();
        temp.Write("js/core.js", "c");
        temp.Write("js/a.js", "a");

        ResolvedInputs inputs = InputResolver.Resolve(NewBundle(temp, "out/all.js", "js/core.js", "js/*.js"));

        CollectionAssert.AreEqual(new[] { "js/core.js", "js/a.js" }, Names(temp, inputs.Files));
    }

    [TestMethod]
    public void A_pattern_that_matches_nothing_warns()
    {
        using var temp = new TempDir();
        var diagnostics = new List<Diagnostic>();

        ResolvedInputs inputs = InputResolver.Resolve(NewBundle(temp, "out/all.js", "nowhere/**/*.js"), diagnostics);

        Assert.IsEmpty(inputs.Files);
        Assert.AreEqual(DiagnosticCodes.PatternMatchedNothing, diagnostics.Single().Code);
    }

    [TestMethod]
    public void A_folder_does_not_contribute_the_bundles_own_outputs()
    {
        using var temp = new TempDir();
        temp.Write("js/a.js", "a");
        temp.Write("js/b.js", "b");
        temp.Write("js/site.js", "what an earlier build joined");
        temp.Write("js/site.min.js", "what an earlier build minified");

        ResolvedInputs inputs = InputResolver.Resolve(NewBundle(temp, "js/site.js", "js"));

        CollectionAssert.AreEqual(new[] { "js/a.js", "js/b.js" }, Names(temp, inputs.Files));
    }

    [TestMethod]
    [DataRow("js/part?.js", "js/part1.js;js/part2.js")]
    [DataRow("js/{part1,other}.js", "js/other.js;js/part1.js")]
    [DataRow("js/part[12].js", "js/part1.js;js/part2.js")]
    [DataRow("{js,lib}/**/*.js", "js/other.js;js/part1.js;js/part2.js;js/v1/deep.js;lib/x.js")]
    [DataRow("js/v?/*.js", "js/v1/deep.js")]
    public void A_pattern_needs_no_star(string pattern, string expected)
    {
        using var temp = new TempDir();
        foreach (string file in new[] { "js/part1.js", "js/part2.js", "js/other.js", "js/v1/deep.js", "lib/x.js" })
        {
            temp.Write(file, "x");
        }

        var diagnostics = new List<Diagnostic>();
        ResolvedInputs inputs = InputResolver.Resolve(NewBundle(temp, "out/all.js", pattern), diagnostics);

        CollectionAssert.AreEqual(expected.Split(';'), Names(temp, inputs.Files));
        Assert.IsEmpty(diagnostics);
    }

    [TestMethod]
    public void A_file_whose_name_holds_brackets_is_taken_as_named()
    {
        using var temp = new TempDir();
        temp.Write("js/[id].js", "x");
        temp.Write("js/i.js", "x");
        temp.Write("js/{a,b}/one.js", "x");

        ResolvedInputs inputs = InputResolver.Resolve(NewBundle(temp, "out/all.js", "js/[id].js", "js/{a,b}"));

        CollectionAssert.AreEqual(new[] { "js/[id].js", "js/{a,b}/one.js" }, Names(temp, inputs.Files));
    }

    [TestMethod]
    public void A_pattern_that_cannot_be_read_is_an_error_and_matches_nothing()
    {
        using var temp = new TempDir();
        temp.Write("js/a.js", "a");
        temp.Write("js/b.js", "b");
        var diagnostics = new List<Diagnostic>();

        ResolvedInputs inputs = InputResolver.Resolve(NewBundle(temp, "out/all.js", "js/a.js", "js/[z-a]*.js", "!js/[9-0]*"), diagnostics);

        CollectionAssert.AreEqual(new[] { "js/a.js" }, Names(temp, inputs.Files));
        Assert.HasCount(2, diagnostics);
        Assert.IsTrue(diagnostics.All(d => d.Code == DiagnosticCodes.PatternInvalid && d.Severity == DiagnosticSeverity.Error));
        StringAssert.Contains(diagnostics[0].Message, "'js/[z-a]*.js'");
        StringAssert.Contains(diagnostics[1].Message, "'!js/[9-0]*'");
        Assert.AreEqual(temp.File("bundleconfig.json"), diagnostics[0].File);
    }

    [TestMethod]
    public void A_bundle_with_a_pattern_that_cannot_be_read_is_not_written_or_cleaned()
    {
        using var temp = new TempDir();
        temp.Write("js/a.js", "a");
        temp.Write("out/all.js", "what an earlier build wrote");
        temp.Write("bundleconfig.json", @"[ { ""outputFileName"": ""out/all.js"", ""inputFiles"": [ ""js/a.js"", ""js/[z-a]*.js"" ], ""minify"": { ""enabled"": false } } ]");

        ProjectResult built = new ProjectProcessor().Process(temp.Path);
        CleanResult cleaned = ProjectProcessor.Clean(temp.Path);

        Assert.IsFalse(built.Success);
        Assert.AreEqual(DiagnosticCodes.PatternInvalid, built.AllDiagnostics.Single().Code);
        Assert.IsFalse(cleaned.Success);
        Assert.AreEqual(DiagnosticCodes.PatternInvalid, cleaned.Diagnostics.Single().Code);
        Assert.IsEmpty(cleaned.DeletedFiles);
        Assert.AreEqual("what an earlier build wrote", temp.Read("out/all.js"));
    }

    [TestMethod]
    public void Files_are_returned_as_spelled_on_disk()
    {
        if (Path.DirectorySeparatorChar != '\\')
        {
            Assert.Inconclusive("Case-insensitive file systems only.");
        }

        using var temp = new TempDir();
        temp.Write("js/helpButton.js", "x");

        ResolvedInputs inputs = InputResolver.Resolve(NewBundle(temp, "out/all.js", "JS/helpbutton.js"));

        CollectionAssert.AreEqual(new[] { "js/helpButton.js" }, Names(temp, inputs.Files));
    }
}

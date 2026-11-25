using System.Collections.Generic;
using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using WebCondenser.Internal;

namespace WebCondenser.Tests;

[TestClass]
public class CssAndLogTests
{
    private static string Root => Path.Combine(Path.GetTempPath(), "wc-css");

    private static string Rewrite(string css) =>
        CssUrlRewriter.Apply(css, CssUrlRewriter.GetEdits(css, Path.Combine(Root, "src", "css"), Path.Combine(Root, "dist")));

    [TestMethod]
    [DataRow("a{background:url(../img/a.png)}", "a{background:url(../src/img/a.png)}")]
    [DataRow("a{background:url(\"img/a.png\")}", "a{background:url(\"../src/css/img/a.png\")}")]
    [DataRow("a{background:url('img/a.png')}", "a{background:url('../src/css/img/a.png')}")]
    [DataRow("a{background:url( img/a.png )}", "a{background:url(../src/css/img/a.png)}")]
    [DataRow("a{src:url(f.eot?#iefix)}", "a{src:url(../src/css/f.eot?#iefix)}")]
    [DataRow("a{src:url(f.svg#icon)}", "a{src:url(../src/css/f.svg#icon)}")]
    [DataRow(@"a{background:url(../img/a\ b.png)}", @"a{background:url(../src/img/a\ b.png)}")]
    public void Relative_urls_are_repointed_at_the_bundle(string css, string expected)
    {
        Assert.AreEqual(expected, Rewrite(css));
    }

    [TestMethod]
    [DataRow("a{background:url(/img/a.png)}")]
    [DataRow("a{background:url(https://example.com/a.png)}")]
    [DataRow("a{background:url(//example.com/a.png)}")]
    [DataRow("a{background:url(data:image/png;base64,AAAA)}")]
    [DataRow("a{filter:url(#blur)}")]
    [DataRow("a{background:url()}")]
    [DataRow("a{color:red}")]
    public void Other_urls_are_left_alone(string css)
    {
        Assert.AreEqual(css, Rewrite(css));
    }

    [TestMethod]
    public void Nothing_changes_when_the_bundle_is_in_the_same_folder()
    {
        string folder = Path.Combine(Root, "css");

        Assert.IsEmpty(CssUrlRewriter.GetEdits("a{background:url(img/a.png)}", folder, folder + Path.DirectorySeparatorChar));
    }

    [TestMethod]
    public void Several_urls_are_all_rewritten()
    {
        Assert.AreEqual(
            "a{background:url(../src/css/a.png)}b{background:url(../src/css/b.png)}",
            Rewrite("a{background:url(a.png)}b{background:url(b.png)}"));
    }

    [TestMethod]
    public void An_esbuild_error_is_parsed_with_its_location()
    {
        const string Log = "\u2718 [ERROR] Unexpected \"=\"\n\n    js/bad.js:2:8:\n      2 \u2502 var b = = 2;\n        \u2575         ^\n\n1 error\n";
        string cwd = Path.Combine(Root, "app");
        var diagnostics = new List<Diagnostic>();

        EsbuildRunner.ParseLog(Log, cwd, diagnostics);

        Assert.HasCount(1, diagnostics);
        Assert.AreEqual(DiagnosticSeverity.Error, diagnostics[0].Severity);
        Assert.AreEqual(DiagnosticCodes.EngineError, diagnostics[0].Code);
        Assert.AreEqual("Unexpected \"=\"", diagnostics[0].Message);
        Assert.AreEqual(Path.Combine(cwd, "js", "bad.js"), diagnostics[0].File);
        Assert.AreEqual(2, diagnostics[0].Line);
        Assert.AreEqual(9, diagnostics[0].Column);
    }

    [TestMethod]
    public void Warnings_and_errors_without_a_location_are_parsed()
    {
        const string Log = "\u25B2 [WARNING] Duplicate key \"a\" in object literal\n\n    a.js:1:10:\n      1 | x\n\nX [ERROR] Could not read from file: C:\\gone.js\n\n1 warning and 1 error\n";
        var diagnostics = new List<Diagnostic>();

        EsbuildRunner.ParseLog(Log, Root, diagnostics);

        Assert.HasCount(2, diagnostics);
        Assert.AreEqual(DiagnosticSeverity.Warning, diagnostics[0].Severity);
        Assert.AreEqual(1, diagnostics[0].Line);
        Assert.AreEqual(DiagnosticSeverity.Error, diagnostics[1].Severity);
        Assert.IsNull(diagnostics[1].File);
        Assert.AreEqual(0, diagnostics[1].Line);
    }

    [TestMethod]
    public void Arguments_are_quoted_for_the_windows_command_line()
    {
        Assert.AreEqual("plain", ProcessRunner.Quote("plain"));
        Assert.AreEqual("\"with space\"", ProcessRunner.Quote("with space"));
        Assert.AreEqual("\"a\\\"b\"", ProcessRunner.Quote("a\"b"));
        Assert.AreEqual("\"dir with space\\\\\"", ProcessRunner.Quote("dir with space\\"));
        Assert.AreEqual("\"\"", ProcessRunner.Quote(string.Empty));
    }
}

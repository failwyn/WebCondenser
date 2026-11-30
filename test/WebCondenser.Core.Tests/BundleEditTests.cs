using System;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace WebCondenser.Tests;

[TestClass]
public class BundleEditTests
{
    private const string Legacy = "[\n  // JS\n  {\n    \"outputFileName\": \"out/app.min.js\",\n    \"inputFiles\": [\n      //\"js/disabled.js\",\n      \"js/one.js\"\n    ]\n  },\n  // CSS\n  {\n    \"outputFileName\": \"out/app.min.css\",\n    \"inputFiles\": [ \"css/a.css\" ],\n    \"minify\": { \"enabled\": true, \"commentMode\": \"none\" }\n  }\n]\n";

    private static TempDir NewProject()
    {
        var temp = new TempDir();
        foreach (string file in new[] { "js/one.js", "js/two.js", "js/three.mjs", "js/one.min.js", "css/a.css", "css/b.css", "notes.txt" })
        {
            temp.Write(file, "/* " + file + " */");
        }

        return temp;
    }

    private static string Problems(ProjectFileEdit edit) => string.Join(Environment.NewLine, edit.Diagnostics.Select(d => d.ToString()));

    [TestMethod]
    public void The_first_bundle_starts_the_config_file_and_later_files_join_it()
    {
        using TempDir temp = NewProject();
        string nl = Environment.NewLine;

        ProjectFileEdit first = ProjectConfigEditor.AddBundleInput(temp.Path, temp.File("js/one.js"), "out/site.min.js");
        Assert.IsTrue(first.Changed, Problems(first));
        Assert.AreEqual(temp.File("webcondenser.json"), first.File);
        Assert.AreEqual(
            "{" + nl + "  \"bundles\": [" + nl + "    {" + nl + "      \"outputFileName\": \"out/site.min.js\"," + nl + "      \"inputFiles\": [" + nl +
            "        \"js/one.js\"" + nl + "      ]" + nl + "    }" + nl + "  ]" + nl + "}" + nl,
            temp.Read("webcondenser.json"));

        ProjectFileEdit second = ProjectConfigEditor.AddBundleInput(temp.Path, @"js\two.js", temp.File("out/SITE.min.js"));
        ProjectFileEdit style = ProjectConfigEditor.AddBundleInput(temp.Path, "css/a.css", "out/site.min.css");
        ProjectFileEdit repeat = ProjectConfigEditor.AddBundleInput(temp.Path, "JS/one.js", "out/site.min.js");

        Assert.IsTrue(second.Changed && style.Changed, Problems(second) + Problems(style));
        Assert.AreEqual(
            "{" + nl + "  \"bundles\": [" + nl + "    {" + nl + "      \"outputFileName\": \"out/site.min.js\"," + nl + "      \"inputFiles\": [" + nl +
            "        \"js/one.js\"," + nl + "        \"js/two.js\"" + nl + "      ]" + nl + "    }," + nl +
            "    {" + nl + "      \"outputFileName\": \"out/site.min.css\"," + nl + "      \"inputFiles\": [" + nl +
            "        \"css/a.css\"" + nl + "      ]" + nl + "    }" + nl + "  ]" + nl + "}" + nl,
            temp.Read("webcondenser.json"));
        Assert.IsFalse(repeat.Changed);
        Assert.AreEqual(DiagnosticCodes.AlreadyPresent, repeat.Diagnostics.Single().Code);

        BundleConfigResult loaded = BundleConfig.LoadProject(temp.Path);
        Assert.IsEmpty(loaded.AllDiagnostics.ToList());
        CollectionAssert.AreEqual(new[] { "js/one.js", "js/two.js" }, loaded.Bundles[0].InputFiles.ToArray());
        Assert.AreEqual(AssetKind.Css, loaded.Bundles[1].Kind);
    }

    [TestMethod]
    public void Files_join_the_old_bundle_list_without_disturbing_it()
    {
        using TempDir temp = NewProject();
        temp.Write("bundleconfig.json", Legacy);
        temp.Write("webcondenser.json", "{ \"target\": \"es2020\" }");

        ProjectFileEdit script = ProjectConfigEditor.AddBundleInput(temp.Path, "js/two.js", "out/app.min.js");
        ProjectFileEdit style = ProjectConfigEditor.AddBundleInput(temp.Path, "css/b.css", "out/app.min.css");
        ProjectFileEdit added = ProjectConfigEditor.AddBundleInput(temp.Path, "js/three.mjs", "out/new.js");

        Assert.IsTrue(script.Changed && style.Changed && added.Changed, Problems(script) + Problems(style) + Problems(added));
        Assert.AreEqual(temp.File("bundleconfig.json"), script.File);
        Assert.AreEqual(
            Legacy
                .Replace("      \"js/one.js\"\n", "      \"js/one.js\",\n      \"js/two.js\"\n")
                .Replace("[ \"css/a.css\" ]", "[ \"css/a.css\", \"css/b.css\" ]")
                .Replace("  }\n]\n", "  },\n  {\n    \"outputFileName\": \"out/new.js\",\n    \"inputFiles\": [\n      \"js/three.mjs\"\n    ]\n  }\n]\n"),
            temp.Read("bundleconfig.json"));
        Assert.AreEqual("{ \"target\": \"es2020\" }", temp.Read("webcondenser.json"));
        Assert.IsEmpty(BundleConfig.LoadProject(temp.Path).AllDiagnostics.ToList());
    }

    [TestMethod]
    public void A_bundle_goes_into_a_starter_file_and_one_written_on_a_single_line()
    {
        using TempDir starter = NewProject();
        ProjectConfigEditor.Create(starter.Path);
        string nl = Environment.NewLine;

        Assert.IsTrue(ProjectConfigEditor.AddBundleInput(starter.Path, "js/one.js", "js/one.min.js").Changed);

        StringAssert.Contains(
            starter.Read("webcondenser.json"),
            "  \"bundles\": [" + nl + "    // { \"outputFileName\": \"wwwroot/js/site.min.js\", \"inputFiles\": [ \"wwwroot/js/one.js\", \"wwwroot/js/two.js\" ] }" + nl +
            "    {" + nl + "      \"outputFileName\": \"js/one.min.js\"," + nl + "      \"inputFiles\": [" + nl + "        \"js/one.js\"" + nl + "      ]" + nl + "    }" + nl + "  ]" + nl + "}");

        using TempDir oneLine = NewProject();
        oneLine.Write("webcondenser.json", "{ \"bundles\": [] }");

        Assert.IsTrue(ProjectConfigEditor.AddBundleInput(oneLine.Path, "js/one.js", "out/a.js").Changed);
        Assert.IsTrue(ProjectConfigEditor.AddBundleInput(oneLine.Path, "js/two.js", "out/a.js").Changed);
        Assert.AreEqual("{ \"bundles\": [ { \"outputFileName\": \"out/a.js\", \"inputFiles\": [ \"js/one.js\", \"js/two.js\" ] } ] }", oneLine.Read("webcondenser.json"));
    }

    [TestMethod]
    public void A_file_a_pattern_already_brings_in_is_not_added_again()
    {
        using TempDir temp = NewProject();
        temp.Write("webcondenser.json", "{ \"bundles\": [ { \"outputFileName\": \"out/all.js\", \"inputFiles\": [ \"js/*.js\" ] } ] }");

        ProjectFileEdit edit = ProjectConfigEditor.AddBundleInput(temp.Path, "js/two.js", "out/all.js");

        Assert.IsFalse(edit.Changed);
        Assert.IsTrue(edit.Success);
        Assert.AreEqual(DiagnosticCodes.AlreadyPresent, edit.Diagnostics.Single().Code);
    }

    [TestMethod]
    [DataRow("notes.txt", "out/a.min.js")]
    [DataRow("js/missing.js", "out/a.min.js")]
    [DataRow("js/one.js", "out/a.min.css")]
    [DataRow("js/one.js", "out/a.min.mjs")]
    [DataRow("js/one.js", "js/one.js")]
    [DataRow("js/one.min.js", "js/one.js")]
    [DataRow("js/one.js", @"..\outside.min.js")]
    public void A_file_that_does_not_fit_the_bundle_is_refused(string input, string output)
    {
        using TempDir temp = NewProject();

        ProjectFileEdit edit = ProjectConfigEditor.AddBundleInput(temp.Path, input, output);

        Assert.IsFalse(edit.Success);
        Assert.AreEqual(DiagnosticCodes.BundleInvalid, edit.Diagnostics.Single().Code);
        Assert.IsFalse(temp.Exists("webcondenser.json"));
    }
}

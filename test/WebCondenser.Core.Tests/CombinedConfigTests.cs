using System;
using System.IO;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace WebCondenser.Tests;

[TestClass]
public class CombinedConfigTests
{
    private const string LegacyBundles = @"[
  // JS
  {
    ""outputFileName"": ""out/app.min.js"",
    ""inputFiles"": [
      //""js/disabled.js"",
      ""js/one.js""
    ]
  },
  // CSS
  {
    ""outputFileName"": ""out/app.min.css"",
    ""inputFiles"": [ ""css/a.css"" ],
    ""minify"": { ""enabled"": true, ""commentMode"": ""none"" }
  }
]
";

    private const string LegacyCompile = @"[
  {
    ""outputFile"": ""wwwroot/css/site.css"",
    ""inputFile"": ""Styles/site.scss"",
    ""minify"": { ""enabled"": false },
    ""options"": { ""sourceMap"": true }
  }
]";

    private const string LegacyDefaults = @"{
  ""compilers"": {
    ""less"": {
      ""autoPrefix"": """",
      ""sourceMap"": false
    },
    ""sass"": {
      ""autoPrefix"": """",
      // kept as written
      ""style"": ""compressed"",
      ""sourceMap"": false
    },
    ""nodesass"": {
      ""outputStyle"": ""nested""
    },
    ""babel"": {
      ""sourceMap"": false
    }
  },
  ""minifiers"": {
    ""css"": {
      ""enabled"": true,
      ""gzip"": true
    },
    ""javascript"": {
      ""enabled"": true
    }
  }
}";

    private static string[] Outputs(BundleConfigResult result) => result.Bundles.Select(b => b.OutputFileName).ToArray();

    [TestMethod]
    public void A_project_with_only_bundleconfig_uses_it()
    {
        using var temp = new TempDir();
        var legacy = temp.Write("bundleconfig.json", LegacyBundles);

        var result = BundleConfig.LoadProject(temp.Path);

        Assert.IsTrue(result.Success);
        Assert.AreEqual(legacy, result.SourceFile);
        CollectionAssert.AreEqual(new[] { "out/app.min.js", "out/app.min.css" }, Outputs(result));
    }

    [TestMethod]
    public void Pins_alone_do_not_replace_bundleconfig()
    {
        using var temp = new TempDir();
        var legacy = temp.Write("bundleconfig.json", LegacyBundles);
        temp.Write("webcondenser.json", @"{ ""engines"": { ""esbuild"": ""0.28.2"" } }");

        var result = BundleConfig.LoadProject(temp.Path);

        Assert.AreEqual(legacy, result.SourceFile);
        Assert.HasCount(2, result.Bundles);
        Assert.AreEqual("0.28.2", result.Settings.GetEngineVersion(Engines.EngineKind.Esbuild));
        Assert.IsEmpty(result.AllDiagnostics.ToList());
    }

    [TestMethod]
    public void Bundles_in_the_combined_file_are_used()
    {
        using var temp = new TempDir();
        var combined = temp.Write("webcondenser.json", @"{
  ""target"": ""es2020"",
  ""bundles"": [
    { ""outputFileName"": ""out/new.min.js"", ""inputFiles"": [ ""js/one.js"" ] }
  ]
}");

        var result = BundleConfig.LoadProject(temp.Path);

        Assert.IsTrue(result.Success);
        Assert.AreEqual(combined, result.SourceFile);
        CollectionAssert.AreEqual(new[] { "out/new.min.js" }, Outputs(result));
        Assert.AreEqual(combined, result.Bundles[0].ConfigFile);
        Assert.AreEqual(temp.File("out/new.min.js"), result.Bundles[0].OutputFile);
    }

    [TestMethod]
    public void The_combined_file_wins_and_says_the_old_one_is_ignored()
    {
        using var temp = new TempDir();
        var legacy = temp.Write("bundleconfig.json", LegacyBundles);
        temp.Write("webcondenser.json", @"{ ""bundles"": [ { ""outputFileName"": ""out/new.min.js"", ""inputFiles"": [ ""js/one.js"" ] } ] }");

        var result = BundleConfig.LoadProject(temp.Path);

        CollectionAssert.AreEqual(new[] { "out/new.min.js" }, Outputs(result));
        var warning = result.Diagnostics.Single();
        Assert.AreEqual(DiagnosticSeverity.Warning, warning.Severity);
        Assert.AreEqual(DiagnosticCodes.ConfigIgnored, warning.Code);
        Assert.AreEqual(legacy, warning.File);
    }

    [TestMethod]
    public void A_project_with_neither_file_has_no_bundles_and_no_errors()
    {
        using var temp = new TempDir();

        var result = BundleConfig.LoadProject(temp.Path);

        Assert.IsTrue(result.Success);
        Assert.IsNull(result.SourceFile);
        Assert.IsEmpty(result.Bundles);
    }

    [TestMethod]
    public void Sections_of_the_wrong_shape_are_errors()
    {
        var file = Path.Combine(Path.GetTempPath(), "webcondenser.json");

        Assert.IsTrue(ProjectSettings.Parse(@"{ ""bundles"": { } }", file).HasErrors);
        Assert.IsTrue(ProjectSettings.Parse(@"{ ""compile"": ""x"" }", file).HasErrors);
        Assert.IsTrue(ProjectSettings.Parse(@"{ ""compileDefaults"": [ ] }", file).HasErrors);
    }

    [TestMethod]
    public void A_bad_entry_in_the_combined_file_is_reported_against_it()
    {
        using var temp = new TempDir();
        var combined = temp.Write("webcondenser.json", @"{ ""bundles"": [ { ""inputFiles"": [ ""js/one.js"" ] } ] }");

        var result = BundleConfig.LoadProject(temp.Path);

        Assert.IsFalse(result.Success);
        Assert.AreEqual(DiagnosticCodes.BundleInvalid, result.Diagnostics.Single().Code);
        Assert.AreEqual(combined, result.Diagnostics.Single().File);
    }

    [TestMethod]
    public void Import_creates_the_combined_file_and_keeps_comments()
    {
        using var temp = new TempDir();
        temp.Write("bundleconfig.json", LegacyBundles);
        var before = BundleConfig.LoadProject(temp.Path);

        var import = ProjectImport.Import(temp.Path);

        Assert.IsTrue(import.Success);
        CollectionAssert.AreEqual(new[] { temp.File("bundleconfig.json") }, import.ImportedFiles.ToArray());
        Assert.IsFalse(temp.Exists("bundleconfig.json"));
        Assert.AreEqual(LegacyBundles, temp.Read("bundleconfig.json.bak"), "the backup is the untouched original");

        var text = temp.Read("webcondenser.json");
        StringAssert.Contains(text, "// JS");
        StringAssert.Contains(text, "//\"js/disabled.js\",");
        // The new file takes the line endings of the file it was made from.
        var nl = LegacyBundles.Contains("\r\n") ? "\r\n" : "\n";
        StringAssert.StartsWith(text, "{" + nl + "  \"bundles\": [" + nl + "    // JS" + nl + "    {" + nl + "      \"outputFileName\": \"out/app.min.js\",");
        StringAssert.EndsWith(text, "    }" + nl + "  ]" + nl + "}" + nl);

        var after = BundleConfig.LoadProject(temp.Path);
        Assert.IsEmpty(after.AllDiagnostics.ToList());
        Assert.AreEqual(import.TargetFile, after.SourceFile);
        CollectionAssert.AreEqual(Outputs(before), Outputs(after));
        CollectionAssert.AreEqual(before.Bundles[0].InputFiles.ToArray(), after.Bundles[0].InputFiles.ToArray());
        Assert.AreEqual("none", after.Bundles[1].Minify.GetString("commentMode"));
    }

    [TestMethod]
    public void Import_adds_to_an_existing_file_without_disturbing_it()
    {
        using var temp = new TempDir();
        temp.Write("bundleconfig.json", LegacyBundles);
        temp.Write("webcondenser.json", "{\r\n  // pinned for the team\r\n  \"engines\": { \"esbuild\": \"0.28.2\" } // do not float\r\n}\r\n");

        var import = ProjectImport.Import(temp.Path);

        Assert.IsTrue(import.Success);
        var text = temp.Read("webcondenser.json");
        StringAssert.StartsWith(text, "{\r\n  // pinned for the team\r\n  \"engines\": { \"esbuild\": \"0.28.2\" }, // do not float\r\n  \"bundles\": [\r\n");
        StringAssert.EndsWith(text, "  ]\r\n}\r\n");

        var after = BundleConfig.LoadProject(temp.Path);
        Assert.IsEmpty(after.AllDiagnostics.ToList());
        Assert.HasCount(2, after.Bundles);
        Assert.AreEqual("0.28.2", after.Settings.GetEngineVersion(Engines.EngineKind.Esbuild));
    }

    [TestMethod]
    [DataRow("{}")]
    [DataRow("{ }\n")]
    [DataRow("{\"target\":\"es2020\"}")]
    [DataRow("{\n  \"target\": \"es2020\",\n}\n")]
    [DataRow("// header\n{\n  \"target\": \"es2020\"\n  /* tail */\n}")]
    public void Import_copes_with_however_the_existing_file_is_written(string existing)
    {
        using var temp = new TempDir();
        temp.Write("bundleconfig.json", LegacyBundles);
        temp.Write("webcondenser.json", existing);

        var import = ProjectImport.Import(temp.Path);

        Assert.IsTrue(import.Success, string.Join(Environment.NewLine, import.Diagnostics.Select(d => d.ToString())));
        var after = BundleConfig.LoadProject(temp.Path);
        Assert.IsEmpty(after.AllDiagnostics.ToList(), temp.Read("webcondenser.json"));
        Assert.HasCount(2, after.Bundles);
        if (existing.Contains("target"))
        {
            Assert.AreEqual("es2020", after.Settings.Target);
        }
    }

    [TestMethod]
    public void Import_can_bring_the_compile_files_too()
    {
        using var temp = new TempDir();
        temp.Write("bundleconfig.json", LegacyBundles);
        temp.Write("compilerconfig.json", LegacyCompile);
        temp.Write("compilerconfig.json.defaults", "{\n  \"compilers\": { \"sass\": { \"sourceMap\": false } },\n  \"minifiers\": { \"css\": { \"enabled\": true } }\n}");

        var bundlesOnly = ProjectImport.Import(temp.Path, new ImportOptions { Compile = false });
        Assert.HasCount(1, bundlesOnly.ImportedFiles);
        Assert.IsTrue(temp.Exists("compilerconfig.json"));

        var import = ProjectImport.Import(temp.Path);

        Assert.IsTrue(import.Success);
        Assert.HasCount(2, import.ImportedFiles);
        var settings = ProjectSettings.Load(temp.Path);
        Assert.IsEmpty(settings.Diagnostics);
        Assert.IsTrue(settings.DefinesBundles);
        Assert.IsTrue(settings.DefinesCompile);
        Assert.IsTrue(settings.DefinesCompileDefaults);
        StringAssert.Contains(temp.Read("webcondenser.json"), "\"inputFile\": \"Styles/site.scss\"");
        Assert.IsTrue(temp.Exists("compilerconfig.json.bak"));
        Assert.IsTrue(temp.Exists("compilerconfig.json.defaults.bak"));
        Assert.IsEmpty(import.Diagnostics.ToList(), "defaults that are all used are copied as they are");
        StringAssert.Contains(temp.Read("webcondenser.json"), "\"compilers\": { \"sass\": { \"sourceMap\": false } },");
    }

    [TestMethod]
    public void Import_leaves_out_the_defaults_that_nothing_reads()
    {
        using var temp = new TempDir();
        temp.Write("compilerconfig.json", LegacyCompile.Replace(@"""minify"": { ""enabled"": false },", string.Empty));
        temp.Write("compilerconfig.json.defaults", LegacyDefaults);
        var before = CompileConfig.LoadProject(temp.Path).Entries.Single();

        var import = ProjectImport.Import(temp.Path);

        Assert.IsTrue(import.Success);
        var note = import.Diagnostics.Single();
        Assert.AreEqual(DiagnosticSeverity.Info, note.Severity);
        Assert.AreEqual(DiagnosticCodes.ImportLeftOut, note.Code);
        Assert.AreEqual(import.TargetFile, note.File);
        StringAssert.Contains(note.Message, "compilerconfig.json.defaults");
        StringAssert.Contains(note.Message, "them: compilers.less, compilers.nodesass.");
        Assert.AreEqual(LegacyDefaults, temp.Read("compilerconfig.json.defaults.bak"), "the backup is the untouched original");

        var text = temp.Read("webcondenser.json").Replace("\r\n", "\n");
        StringAssert.EndsWith(text, @"
  ],
  ""compileDefaults"": {
    ""compilers"": {
      ""sass"": {
        ""autoPrefix"": """",
        // kept as written
        ""style"": ""compressed"",
        ""sourceMap"": false
      },
      ""babel"": {
        ""sourceMap"": false
      }
    },
    ""minifiers"": {
      ""css"": {
        ""enabled"": true,
        ""gzip"": true
      },
      ""javascript"": {
        ""enabled"": true
      }
    }
  }
}
".Replace("\r\n", "\n"));

        var loaded = CompileConfig.LoadProject(temp.Path);
        Assert.IsEmpty(loaded.AllDiagnostics.ToList());
        var after = loaded.Entries.Single();
        Assert.AreEqual("compressed", after.GetOption("style"));
        Assert.AreEqual(before.DefaultOptions.Count, after.DefaultOptions.Count);
        Assert.IsTrue(after.Minify.Enabled);
        Assert.AreEqual(before.Minify.GetBool("gzip", false), after.Minify.GetBool("gzip", false));
        Assert.IsTrue(after.Minify.GetBool("gzip", false));
    }

    [TestMethod]
    [DataRow("{ \"compilers\": { \"less\": { }, \"sass\": { \"style\": \"compressed\" } }, \"minifiers\": { \"javascript\": { }, \"css\": { \"gzip\": true } } }")]
    [DataRow("{\n\t\"compilers\": {\n\t\t\"less\": {},\n\t\t\"sass\": {\n\t\t\t\"style\": \"compressed\"\n\t\t}\n\t},\n\t\"minifiers\": {\n\t\t\"css\": { \"gzip\": true },\n\t\t\"javascript\": {}\n\t}\n}")]
    [DataRow("{ 'Compilers': { 'SASS': { 'style': 'compressed' }, 'sass': { 'style': 'compressed', 'x': '}' }, \"stylus\": 1 }, \"minifiers\": { \"css\": { \"gzip\": true }, }, \"other\": [ 1 ] }")]
    public void Import_cuts_the_defaults_down_however_they_are_written(string defaults)
    {
        using var temp = new TempDir();
        temp.Write("compilerconfig.json", LegacyCompile.Replace(@"""minify"": { ""enabled"": false },", string.Empty));
        temp.Write("compilerconfig.json.defaults", defaults);

        var import = ProjectImport.Import(temp.Path);

        Assert.IsTrue(import.Success, string.Join(Environment.NewLine, import.Diagnostics.Select(d => d.ToString())));
        Assert.AreEqual(DiagnosticCodes.ImportLeftOut, import.Diagnostics.Single().Code);
        var text = temp.Read("webcondenser.json");
        Assert.DoesNotContain("less", text);
        Assert.DoesNotContain("stylus", text);
        Assert.DoesNotContain("other", text);

        var loaded = CompileConfig.LoadProject(temp.Path);
        Assert.IsEmpty(loaded.AllDiagnostics.ToList(), text);
        var entry = loaded.Entries.Single();
        Assert.AreEqual("compressed", entry.GetOption("style"));
        Assert.IsTrue(entry.Minify.GetBool("gzip", false), text);
    }

    [TestMethod]
    public void Import_with_no_used_defaults_leaves_an_empty_section()
    {
        using var temp = new TempDir();
        temp.Write("compilerconfig.json", LegacyCompile);
        temp.Write("compilerconfig.json.defaults", "{ \"compilers\": { \"less\": { } } }");

        var import = ProjectImport.Import(temp.Path);

        Assert.IsTrue(import.Success);
        StringAssert.Contains(temp.Read("webcondenser.json"), "\"compileDefaults\": {}");
        Assert.IsEmpty(CompileConfig.LoadProject(temp.Path).AllDiagnostics.ToList());
    }

    [TestMethod]
    public void Import_says_once_that_scripts_are_no_longer_written_as_es5()
    {
        using var temp = new TempDir();
        temp.Write("compilerconfig.json", @"[
  { ""inputFile"": ""Styles/site.scss"", ""outputFile"": ""wwwroot/css/site.css"" },
  { ""inputFile"": ""src/app.jsx"", ""outputFile"": ""wwwroot/js/app.js"" },
  { ""inputFile"": ""src/old.ES6"", ""outputFile"": ""wwwroot/js/old.js"" },
  { ""inputFile"": ""src/site.js"", ""outputFile"": ""wwwroot/js/site.es5.js"" }
]");
        using var single = new TempDir();
        single.Write("compilerconfig.json", @"[ { ""inputFile"": ""app.jsx"", ""outputFile"": ""app.js"" } ]");

        var import = ProjectImport.Import(temp.Path);
        var again = ProjectImport.Import(temp.Path);
        var one = ProjectImport.Import(single.Path);

        Assert.IsTrue(import.Success);
        var warning = import.Diagnostics.Single();
        Assert.AreEqual(DiagnosticSeverity.Warning, warning.Severity);
        Assert.AreEqual(DiagnosticCodes.ScriptsNoLongerEs5, warning.Code);
        Assert.AreEqual(import.TargetFile, warning.File);
        StringAssert.StartsWith(warning.Message, "Web Compiler turned these scripts into ES5, through Babel: src/app.jsx, src/old.ES6, src/site.js. WebCondenser compiles them with esbuild");
        StringAssert.StartsWith(one.Diagnostics.Single().Message, "Web Compiler turned this script into ES5, through Babel: app.jsx. WebCondenser compiles it with esbuild");

        Assert.IsFalse(again.Changed);
        Assert.IsEmpty(again.Diagnostics.ToList());
        var later = CompileConfig.LoadProject(temp.Path).AllDiagnostics.Concat(new ProjectProcessor().Process(temp.Path).AllDiagnostics).ToList();
        Assert.IsNotEmpty(later, "a build without engines has errors to report");
        Assert.IsFalse(later.Any(d => d.Code == DiagnosticCodes.ScriptsNoLongerEs5), "a build does not repeat it");
    }

    [TestMethod]
    public void Import_says_which_project_files_still_name_the_old_files()
    {
        using var temp = new TempDir();
        temp.Write("bundleconfig.json", LegacyBundles);
        temp.Write("compilerconfig.json", LegacyCompile);
        var stale = temp.Write("App.csproj", "<Project>\n  <ItemGroup>\n    <Content Remove=\"bundleconfig.json\" />\n    <None Include=\"bundleconfig.json\" />\n    <None Include=\"compilerconfig.json\" />\n  </ItemGroup>\n</Project>");
        temp.Write("Other.csproj", "<Project>\n  <ItemGroup>\n    <None Include=\"Sub\\bundleconfig.json;bundleconfig.json.bak;mybundleconfig.json;compilerconfig.json.defaults\" />\n  </ItemGroup>\n</Project>");
        temp.Write("App.csproj.user", "<Project><!-- bundleconfig.json --></Project>");

        var import = ProjectImport.Import(temp.Path);

        Assert.IsTrue(import.Success);
        Assert.IsTrue(import.Changed);
        var warning = import.Diagnostics.Single();
        Assert.AreEqual(DiagnosticSeverity.Warning, warning.Severity);
        Assert.AreEqual(DiagnosticCodes.ProjectFileOutdated, warning.Code);
        Assert.AreEqual(stale, warning.File);
        StringAssert.StartsWith(warning.Message, "App.csproj still refers to bundleconfig.json, compilerconfig.json. Refer to webcondenser.json there instead");
    }

    [TestMethod]
    public void A_project_file_is_only_checked_for_what_was_imported()
    {
        using var temp = new TempDir();
        temp.Write("bundleconfig.json", LegacyBundles);
        temp.Write("compilerconfig.json", LegacyCompile);
        temp.Write("App.csproj", "<Project><ItemGroup><None Include=\"compilerconfig.json\" /></ItemGroup></Project>");

        var import = ProjectImport.Import(temp.Path, new ImportOptions { Compile = false });

        Assert.IsTrue(import.Changed);
        Assert.IsEmpty(import.Diagnostics.ToList());
    }

    [TestMethod]
    public void Import_does_not_overwrite_a_section_that_is_already_there()
    {
        using var temp = new TempDir();
        temp.Write("bundleconfig.json", LegacyBundles);
        var existing = @"{ ""bundles"": [ { ""outputFileName"": ""out/kept.min.js"", ""inputFiles"": [ ""js/one.js"" ] } ] }";
        temp.Write("webcondenser.json", existing);

        var import = ProjectImport.Import(temp.Path);

        Assert.IsFalse(import.Changed);
        Assert.AreEqual(DiagnosticCodes.ImportSkipped, import.Diagnostics.Single().Code);
        Assert.AreEqual(existing, temp.Read("webcondenser.json"));
        Assert.IsTrue(temp.Exists("bundleconfig.json"));
    }

    [TestMethod]
    public void Import_refuses_a_broken_old_file_and_touches_nothing()
    {
        using var temp = new TempDir();
        temp.Write("bundleconfig.json", "[ { \"outputFileName\": } ]");

        var import = ProjectImport.Import(temp.Path);

        Assert.IsFalse(import.Success);
        Assert.IsFalse(import.Changed);
        Assert.IsFalse(temp.Exists("webcondenser.json"));
        Assert.IsTrue(temp.Exists("bundleconfig.json"));
    }

    [TestMethod]
    public void Import_can_keep_or_delete_the_old_file_and_never_clobbers_a_backup()
    {
        using var temp = new TempDir();
        temp.Write("bundleconfig.json", LegacyBundles);
        ProjectImport.Import(temp.Path, new ImportOptions { OldFiles = ImportedFileAction.Keep });
        Assert.IsTrue(temp.Exists("bundleconfig.json"));
        Assert.IsFalse(temp.Exists("bundleconfig.json.bak"));

        using var second = new TempDir();
        second.Write("bundleconfig.json", LegacyBundles);
        ProjectImport.Import(second.Path, new ImportOptions { OldFiles = ImportedFileAction.Delete });
        Assert.IsFalse(second.Exists("bundleconfig.json"));
        Assert.IsFalse(second.Exists("bundleconfig.json.bak"));

        using var third = new TempDir();
        third.Write("bundleconfig.json", LegacyBundles);
        third.Write("bundleconfig.json.bak", "an earlier backup");
        ProjectImport.Import(third.Path);
        Assert.AreEqual("an earlier backup", third.Read("bundleconfig.json.bak"));
        Assert.AreEqual(LegacyBundles, third.Read("bundleconfig.json.bak1"));
    }

    [TestMethod]
    public void Nothing_to_import_is_not_an_error()
    {
        using var temp = new TempDir();

        var import = ProjectImport.Import(temp.Path);

        Assert.IsTrue(import.Success);
        Assert.IsFalse(import.Changed);
        Assert.IsFalse(temp.Exists("webcondenser.json"));
    }

    [TestMethod]
    [TestCategory("Integration")]
    public void A_project_builds_the_same_before_and_after_import()
    {
        using var temp = new TempDir();
        temp.Write("js/one.js", "var counter = 0;\nfunction bump(step) { var local = step || 1; counter += local; return counter; }\n");
        temp.Write("css/a.css", ".a { color: #ff0000 }");
        temp.Write("bundleconfig.json", LegacyBundles);
        var processor = new BundleProcessor(new BundleProcessorOptions { EsbuildPath = TestEngine.EsbuildPath, Force = true });

        var before = processor.ProcessProject(temp.Path);
        var script = temp.Read("out/app.min.js");
        var style = temp.Read("out/app.min.css");

        Assert.IsTrue(ProjectImport.Import(temp.Path).Success);
        var after = processor.ProcessProject(temp.Path);

        Assert.IsTrue(before.Success);
        Assert.IsTrue(after.Success, string.Join(Environment.NewLine, after.AllDiagnostics.Select(d => d.ToString())));
        Assert.IsEmpty(after.AllDiagnostics.ToList());
        Assert.HasCount(2, after.Bundles);
        Assert.AreEqual(script, temp.Read("out/app.min.js"));
        Assert.AreEqual(style, temp.Read("out/app.min.css"));
        Assert.IsTrue(after.Bundles.All(b => b.WrittenFiles.Count == 0), "identical output is not rewritten");
    }

    [TestMethod]
    [TestCategory("Integration")]
    public void Changing_the_settings_file_rebuilds_up_to_date_bundles()
    {
        using var temp = new TempDir();
        var one = temp.Write("js/one.js", "var chosen = window.configured ?? 1;\n");
        var config = temp.Write("bundleconfig.json", @"[{ ""outputFileName"": ""out/app.min.js"", ""inputFiles"": [ ""js/one.js"" ] }]");
        var past = DateTime.UtcNow.AddMinutes(-10);
        File.SetLastWriteTimeUtc(one, past);
        File.SetLastWriteTimeUtc(config, past);
        var processor = new BundleProcessor(new BundleProcessorOptions { EsbuildPath = TestEngine.EsbuildPath });

        processor.ProcessProject(temp.Path);
        Assert.IsTrue(processor.ProcessProject(temp.Path).Bundles[0].UpToDate);
        StringAssert.Contains(temp.Read("out/app.min.js"), "??");

        File.SetLastWriteTimeUtc(temp.File("out/app.min.js"), DateTime.UtcNow.AddMinutes(-5));
        temp.Write("webcondenser.json", @"{ ""target"": ""es2019"" }");
        var rebuilt = processor.ProcessProject(temp.Path).Bundles[0];

        Assert.IsFalse(rebuilt.UpToDate);
        Assert.DoesNotContain("??", temp.Read("out/app.min.js"));
    }
}

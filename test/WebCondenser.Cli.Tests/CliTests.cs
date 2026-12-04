using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using WebCondenser.Engines;
using WebCondenser.Tests;

namespace WebCondenser.Cli.Tests;

[TestClass]
public class CliTests
{
    private const string CompileConfigJson = @"[ { ""inputFile"": ""scss/site.scss"", ""outputFile"": ""css/site.css"", ""minify"": { ""enabled"": false } } ]";
    private const string BundleConfigJson = @"[ { ""outputFileName"": ""js/all.min.js"", ""inputFiles"": [ ""js/one.js"" ] } ]";

    private static string Rid => RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "win-arm64" : "win-x64";

    private sealed class Outcome
    {
        public int ExitCode { get; set; }

        public string Out { get; set; } = string.Empty;

        public string Error { get; set; } = string.Empty;
    }

    // Runs the tool with the machine's environment variables left out; stand-in engines are accepted.
    private static Outcome Run(params string[] args) => Run(verify: false, args);

    private static Outcome Run(bool verify, string[] args)
    {
        var output = new StringWriter();
        var error = new StringWriter();
        var app = new App(output, error, input: null, environment: () => new EngineResolverOptions { VerifyFiles = verify });
        var exitCode = app.RunAsync(args).GetAwaiter().GetResult();
        return new Outcome { ExitCode = exitCode, Out = output.ToString(), Error = error.ToString() };
    }

    private static TempDir NewProject()
    {
        var temp = new TempDir();
        temp.Write("scss/site.scss", "@use 'colors' as c;\n.a { color: c.$brand; }\n");
        temp.Write("scss/_colors.scss", "$brand: #336699;\n");
        temp.Write("js/one.js", "var counter = 0;\n");
        temp.Write("compilerconfig.json", CompileConfigJson);
        temp.Write("bundleconfig.json", BundleConfigJson);
        return temp;
    }

    private static void FillCache(TempDir temp, string cache, string esbuild, string sass)
    {
        temp.Write($"{cache}/esbuild/{esbuild}/{Rid}/esbuild.exe", "x");
        temp.Write($"{cache}/sass/{sass}/{Rid}/src/dart.exe", "x");
        temp.Write($"{cache}/sass/{sass}/{Rid}/src/sass.snapshot", "x");
    }

    [TestMethod]
    public void Help_describes_every_command()
    {
        foreach (var args in new[] { new[] { "--help" }, ["-h"], ["help"], ["clean", "-?"] })
        {
            var run = Run(args);

            Assert.AreEqual(App.Ok, run.ExitCode);
            Assert.AreEqual(string.Empty, run.Error);
            foreach (var verb in new[] { "[build]", "clean", "import", "init", "engines", "seed-engines" })
            {
                StringAssert.Contains(run.Out, "webcondenser " + verb);
            }
        }
    }

    [TestMethod]
    public void Version_is_printed_alone()
    {
        var run = Run("--version");

        Assert.AreEqual(App.Ok, run.ExitCode);
        Assert.IsTrue(Regex.IsMatch(run.Out, @"^\d+\.\d+\.\d+[^\s+]*\r?\n$"), run.Out);
    }

    [TestMethod]
    public void Mistakes_in_the_arguments_exit_with_2()
    {
        using var temp = NewProject();
        string[][] cases =
        [
            [temp.Path, "--bogus"],
            [temp.Path, "-x"],
            [temp.Path, "--target"],
            [temp.Path, "--target="],
            [temp.Path, "--target", "es 2017"],
            [temp.Path, "--force=yes"],
            [temp.Path, temp.Path],
            [temp.File("missing")],
            [temp.Path, "--keep"],
            ["clean", temp.Path, "--force"],
            ["import", temp.Path, "--keep", "--delete"],
            ["import", temp.Path, "--no-bundles", "--no-compile"],
            ["seed-engines", temp.Path, "--arch", "mips"],
        ];

        foreach (var args in cases)
        {
            var run = Run(args);

            Assert.AreEqual(App.BadArguments, run.ExitCode, string.Join(" ", args));
            StringAssert.StartsWith(run.Error, "webcondenser: ", string.Join(" ", args));
            StringAssert.Contains(run.Error, "--help");
        }

        Assert.IsFalse(temp.Exists("css/site.css"), "nothing runs when the arguments are wrong");
    }

    [TestMethod]
    [TestCategory("Integration")]
    public void A_project_is_built_and_is_then_up_to_date()
    {
        using var temp = NewProject();

        var first = Run(temp.Path);
        var second = Run("build", temp.Path);
        var forced = Run(temp.Path, "-f", "-v");

        Assert.AreEqual(App.Ok, first.ExitCode, first.Error);
        Assert.AreEqual(string.Empty, first.Error);
        StringAssert.Contains(first.Out, "compiled    css/site.css");
        StringAssert.Contains(first.Out, "bundled     js/all.min.js");
        StringAssert.Contains(first.Out, "1 stylesheet, 1 bundle: 2 files written, 0 warnings, 0 errors");
        StringAssert.Contains(temp.Read("css/site.css"), "#336699");
        Assert.AreEqual("var counter=0;", temp.Read("js/all.min.js"));

        Assert.AreEqual(App.Ok, second.ExitCode);
        StringAssert.Contains(second.Out, "up to date  css/site.css");
        StringAssert.Contains(second.Out, "up to date  js/all.min.js");
        StringAssert.Contains(second.Out, "0 files written");

        StringAssert.Contains(forced.Out, "unchanged   css/site.css");
        StringAssert.Contains(forced.Out, "sass " + EngineResolver.DefaultVersion(EngineKind.Sass));
        StringAssert.Contains(forced.Out, "esbuild " + EngineResolver.DefaultVersion(EngineKind.Esbuild));
    }

    [TestMethod]
    [TestCategory("Integration")]
    public void A_config_file_builds_only_what_it_lists()
    {
        using var temp = NewProject();

        var run = Run(temp.File("bundleconfig.json"));

        Assert.AreEqual(App.Ok, run.ExitCode, run.Error);
        StringAssert.Contains(run.Out, "0 stylesheets, 1 bundle");
        Assert.IsTrue(temp.Exists("js/all.min.js"));
        Assert.IsFalse(temp.Exists("css/site.css"));
    }

    [TestMethod]
    [TestCategory("Integration")]
    public void Errors_are_printed_in_the_build_log_format_and_exit_with_1()
    {
        using var temp = NewProject();
        var partial = temp.Write("scss/_colors.scss", "$brand: 1px + 1em;\n");

        var run = Run(temp.Path);
        var quiet = Run(temp.Path, "--quiet");

        Assert.AreEqual(App.Failed, run.ExitCode);
        StringAssert.Contains(run.Error, partial + "(1,");
        StringAssert.Contains(run.Error, "error " + DiagnosticCodes.EngineError + ":");
        StringAssert.Contains(run.Out, "failed      css/site.css");
        StringAssert.Contains(run.Out, "1 error");

        Assert.AreEqual(App.Failed, quiet.ExitCode);
        Assert.AreEqual(string.Empty, quiet.Out);
        StringAssert.Contains(quiet.Error, "error " + DiagnosticCodes.EngineError + ":");
    }

    [TestMethod]
    [TestCategory("Integration")]
    public void Quiet_prints_nothing_when_all_is_well()
    {
        using var temp = NewProject();

        var run = Run(temp.Path, "-q");

        Assert.AreEqual(App.Ok, run.ExitCode);
        Assert.AreEqual(string.Empty, run.Out);
        Assert.AreEqual(string.Empty, run.Error);
        Assert.IsTrue(temp.Exists("css/site.css"));
    }

    [TestMethod]
    public void A_folder_without_config_files_is_an_error()
    {
        using var temp = new TempDir();

        var run = Run(temp.Path);

        Assert.AreEqual(App.Failed, run.ExitCode);
        StringAssert.StartsWith(run.Error, "webcondenser : error " + DiagnosticCodes.ConfigNotFound + ":");
    }

    [TestMethod]
    public void A_missing_engine_stops_the_build_before_anything_is_written()
    {
        using var temp = NewProject();

        var run = Run(temp.Path, "--offline", "--engine-cache", temp.File("cache"));

        Assert.AreEqual(App.Failed, run.ExitCode);
        StringAssert.StartsWith(run.Error, "webcondenser : error " + DiagnosticCodes.EngineMissing + ":");
        StringAssert.Contains(run.Error, "Downloads are turned off");
        Assert.IsFalse(temp.Exists("css/site.css"));
        Assert.IsFalse(temp.Exists("js/all.min.js"));
    }

    [TestMethod]
    [TestCategory("Integration")]
    public void Engines_can_be_given_as_paths()
    {
        using var temp = NewProject();

        var run = Run(
            temp.Path, "--offline", "--engine-cache", temp.File("cache"), "-v",
            "--esbuild-path", TestEngine.EsbuildPath, "--sass-path=" + TestEngine.SassPath);

        Assert.AreEqual(App.Ok, run.ExitCode, run.Error);
        StringAssert.Contains(run.Out, "from given path: " + TestEngine.EsbuildPath);
        Assert.IsTrue(temp.Exists("css/site.css"));
        Assert.IsTrue(temp.Exists("js/all.min.js"));
    }

    [TestMethod]
    [TestCategory("Integration")]
    public void Clean_deletes_the_outputs()
    {
        using var temp = NewProject();
        Run(temp.Path, "-q");

        var run = Run("clean", temp.Path);

        Assert.AreEqual(App.Ok, run.ExitCode, run.Error);
        StringAssert.Contains(run.Out, "deleted     css/site.css");
        StringAssert.Contains(run.Out, "deleted     js/all.min.js");
        StringAssert.Contains(run.Out, "2 files deleted");
        Assert.IsFalse(temp.Exists("css/site.css"));
        Assert.IsFalse(temp.Exists("js/all.min.js"));
        Assert.IsTrue(temp.Exists("js/one.js"));
    }

    [TestMethod]
    public void Import_moves_the_old_files_into_the_combined_file()
    {
        using var temp = NewProject();

        var run = Run("import", temp.Path);
        var again = Run("import", temp.Path);

        Assert.AreEqual(App.Ok, run.ExitCode, run.Error);
        StringAssert.Contains(run.Out, "Imported bundleconfig.json, compilerconfig.json into webcondenser.json.");
        StringAssert.Contains(run.Out, "renamed to .bak");
        Assert.IsTrue(temp.Exists("webcondenser.json"));
        Assert.IsTrue(temp.Exists("bundleconfig.json.bak"));
        Assert.IsTrue(temp.Exists("compilerconfig.json.bak"));
        Assert.IsFalse(temp.Exists("bundleconfig.json"));
        Assert.AreEqual(2, ProjectProcessor.RequiredEngines(temp.Path).Count);

        Assert.AreEqual(App.Ok, again.ExitCode);
        StringAssert.Contains(again.Out, "Nothing was imported.");
    }

    [TestMethod]
    [TestCategory("Integration")]
    public void The_note_about_es5_comes_with_the_import_and_not_with_a_build()
    {
        using var temp = new TempDir();
        temp.Write("src/app.jsx", "const el = <p />;\n");
        temp.Write("compilerconfig.json", @"[ { ""inputFile"": ""src/app.jsx"", ""outputFile"": ""js/app.js"" } ]");
        string[] build = [temp.Path, "--offline", "--engine-cache", temp.File("cache"), "--esbuild-path", TestEngine.EsbuildPath];

        var before = Run(build);
        var import = Run("import", temp.Path);
        var after = Run(build);

        Assert.AreEqual(App.Ok, import.ExitCode, import.Error);
        var said = import.Out + import.Error;
        Assert.AreEqual(said.IndexOf("WC1022", System.StringComparison.Ordinal), said.LastIndexOf("WC1022", System.StringComparison.Ordinal), "said once");
        StringAssert.Contains(import.Error, "webcondenser.json: warning WC1022: Web Compiler turned this script into ES5, through Babel: src/app.jsx.");

        Assert.AreEqual(App.Ok, before.ExitCode, before.Error);
        Assert.AreEqual(App.Ok, after.ExitCode, after.Error);
        Assert.DoesNotContain("WC1022", before.Out + before.Error + after.Out + after.Error);
        StringAssert.Contains(before.Out, "0 stylesheets, 1 script, 0 bundles: 2 files written, 0 warnings, 0 errors");
        StringAssert.Contains(after.Out, "0 stylesheets, 1 script, 0 bundles: 0 files written, 0 warnings, 0 errors");
        StringAssert.Contains(temp.Read("js/app.js"), "React.createElement(\"p\", null)");
    }

    [TestMethod]
    public void Import_can_keep_the_old_files_and_skip_one_kind()
    {
        using var temp = NewProject();

        var run = Run("import", temp.Path, "--keep", "--no-compile");

        Assert.AreEqual(App.Ok, run.ExitCode, run.Error);
        StringAssert.Contains(run.Out, "Imported bundleconfig.json into webcondenser.json.");
        StringAssert.Contains(run.Out, "kept");
        Assert.IsTrue(temp.Exists("bundleconfig.json"));
        Assert.IsFalse(temp.Exists("bundleconfig.json.bak"));
        Assert.DoesNotContain("\"compile\"", temp.Read("webcondenser.json"));
    }

    [TestMethod]
    public void Import_says_what_it_left_out_and_which_project_file_is_out_of_date()
    {
        using var temp = NewProject();
        temp.Write("compilerconfig.json.defaults", @"{ ""compilers"": { ""less"": { }, ""sass"": { } } }");
        temp.Write("App.csproj", @"<Project><ItemGroup><None Include=""bundleconfig.json"" /></ItemGroup></Project>");

        var run = Run("import", temp.Path);

        Assert.AreEqual(App.Ok, run.ExitCode, run.Error);
        StringAssert.Contains(run.Out, "message WC1015: Not imported from compilerconfig.json.defaults because WebCondenser does not use them: compilers.less.");
        StringAssert.Contains(run.Error, "App.csproj: warning WC1016: App.csproj still refers to bundleconfig.json.");
        StringAssert.Contains(run.Out, "Imported bundleconfig.json, compilerconfig.json, compilerconfig.json.defaults into webcondenser.json.");
    }

    [TestMethod]
    public void An_engine_whose_file_is_not_the_published_one_is_reported_and_fails()
    {
        using var temp = NewProject();
        FillCache(temp, "cache", EngineResolver.DefaultVersion(EngineKind.Esbuild), EngineResolver.DefaultVersion(EngineKind.Sass));

        var listed = Run(verify: true, ["engines", temp.Path, "--engine-cache", temp.File("cache")]);
        var built = Run(verify: true, [temp.Path, "--engine-cache", temp.File("cache"), "--offline"]);

        Assert.AreEqual(App.Failed, listed.ExitCode);
        StringAssert.Contains(listed.Error, "error WC2007: esbuild " + EngineResolver.DefaultVersion(EngineKind.Esbuild) + " was not run:");
        StringAssert.Contains(listed.Error, "is not the file that was published");
        Assert.AreEqual(App.Failed, built.ExitCode);
        StringAssert.Contains(built.Error, "error WC2007");
        Assert.IsFalse(temp.Exists("js/all.min.js"));
    }

    [TestMethod]
    public void Lightning_css_is_listed_only_for_a_project_that_asks_for_prefixes()
    {
        using var temp = NewProject();

        var plain = Run("engines", temp.Path, "--engine-cache", temp.File("cache"));
        temp.Write("compilerconfig.json.defaults", @"{ ""compilers"": { ""sass"": { ""autoPrefix"": ""last 2 versions"" } } }");
        var prefixing = Run("engines", temp.Path, "--engine-cache", temp.File("cache"));

        Assert.DoesNotContain("lightningcss", plain.Out);
        Assert.IsTrue(Regex.IsMatch(prefixing.Out, @"lightningcss\s+" + Regex.Escape(EngineResolver.DefaultVersion(EngineKind.LightningCss)) + @"\s+not present"), prefixing.Out);
    }

    [TestMethod]
    public void Init_starts_a_config_file_once_and_not_beside_the_old_files()
    {
        using var temp = new TempDir();

        var created = Run("init", temp.Path);
        var again = Run("init", temp.Path);
        using var old = NewProject();
        var refused = Run("init", old.Path);

        Assert.AreEqual(App.Ok, created.ExitCode, created.Error);
        StringAssert.Contains(created.Out, "Created " + temp.File("webcondenser.json"));
        Assert.IsTrue(temp.Exists("webcondenser.json"));
        Assert.AreEqual(App.Ok, Run(temp.Path, "-q").ExitCode, "an empty starter file builds nothing and is not an error");

        Assert.AreEqual(App.Ok, again.ExitCode);
        StringAssert.Contains(again.Out, "message WC1017: webcondenser.json is already there");

        Assert.AreEqual(App.Failed, refused.ExitCode);
        StringAssert.Contains(refused.Error, "error WC1018: This project uses bundleconfig.json and compilerconfig.json. Import them into webcondenser.json");
        Assert.IsFalse(old.Exists("webcondenser.json"));
    }

    [TestMethod]
    public void Engines_reports_without_downloading()
    {
        using var temp = NewProject();
        temp.Write("webcondenser.json", @"{ ""engines"": { ""sass"": ""1.104.1"" } }");

        var missing = Run("engines", temp.Path, "--engine-cache", temp.File("cache"));

        Assert.AreEqual(App.Ok, missing.ExitCode, missing.Error);
        Assert.IsTrue(Regex.IsMatch(missing.Out, @"esbuild\s+" + Regex.Escape(EngineResolver.DefaultVersion(EngineKind.Esbuild)) + @"\s+not present"), missing.Out);
        Assert.IsTrue(Regex.IsMatch(missing.Out, @"sass\s+1\.104\.1\s+not present"), missing.Out);
        StringAssert.Contains(missing.Out, "cache: " + temp.File("cache"));
        Assert.IsFalse(Directory.Exists(temp.File("cache")));

        FillCache(temp, "cache", EngineResolver.DefaultVersion(EngineKind.Esbuild), "1.104.1");
        var present = Run("engines", temp.Path, "--engine-cache", temp.File("cache"));

        Assert.IsTrue(Regex.IsMatch(present.Out, @"sass\s+1\.104\.1\s+cache\s+" + Regex.Escape(temp.File($"cache/sass/1.104.1/{Rid}/src/dart.exe"))), present.Out);
        Assert.DoesNotContain("not present", present.Out);
    }

    [TestMethod]
    public void Engines_fails_for_what_a_build_would_fail_on()
    {
        using var temp = NewProject();

        var badPath = Run("engines", temp.Path, "--engine-cache", temp.File("cache"), "--esbuild-path", temp.File("missing/esbuild.exe"));
        var badVersion = Run("engines", temp.Path, "--engine-cache", temp.File("cache"), "--sass-version", "latest");

        Assert.AreEqual(App.Failed, badPath.ExitCode, badPath.Out);
        StringAssert.Contains(badPath.Error, "does not exist");
        Assert.IsFalse(Regex.IsMatch(badPath.Out, @"esbuild\s+\S+\s+not present"), badPath.Out);
        Assert.AreEqual(App.Failed, badVersion.ExitCode, badVersion.Out);
        StringAssert.Contains(badVersion.Error, "'latest' is not a valid engine version");
    }

    [TestMethod]
    public void Engines_marks_the_ones_the_project_does_not_use()
    {
        using var temp = new TempDir();
        temp.Write("js/one.js", "var a;");
        temp.Write("bundleconfig.json", BundleConfigJson);

        var run = Run("engines", temp.Path, "--engine-cache", temp.File("cache"));

        Assert.IsTrue(Regex.IsMatch(run.Out, @"sass .*\(not used by this project\)"), run.Out);
        Assert.IsFalse(Regex.IsMatch(run.Out, @"esbuild .*\(not used by this project\)"), run.Out);
    }

    [TestMethod]
    public void Seeding_skips_engines_that_are_already_in_the_cache()
    {
        using var temp = NewProject();
        temp.Write("webcondenser.json", @"{ ""engines"": { ""esbuild"": ""0.28.1"" } }");
        FillCache(temp, "seed", "0.28.1", "1.104.1");

        var run = Run("seed-engines", temp.Path, "--engine-cache", temp.File("seed"), "--sass-version", "1.104.1");

        Assert.AreEqual(App.Ok, run.ExitCode, run.Error);
        Assert.IsTrue(Regex.IsMatch(run.Out, @"esbuild\s+0\.28\.1\s+" + Rid + @"\s+already present"), run.Out);
        Assert.IsTrue(Regex.IsMatch(run.Out, @"sass\s+1\.104\.1\s+" + Rid + @"\s+already present"), run.Out);
        StringAssert.Contains(run.Out, "cache: " + temp.File("seed"));
        StringAssert.Contains(run.Out, EngineResolverOptions.CacheVariable);
    }

    [TestMethod]
    public void Seeding_can_write_the_layout_a_build_package_carries()
    {
        using var temp = NewProject();
        FillCache(temp, "seed", "0.28.1", "1.104.1");

        var run = Run(
            "seed-engines", temp.Path, "--engine-cache", temp.File("seed"), "--tools", temp.File("tools"),
            "--esbuild-version", "0.28.1", "--sass-version", "1.104.1");

        Assert.AreEqual(App.Ok, run.ExitCode, run.Error);
        StringAssert.Contains(run.Out, "tools: " + temp.File("tools"));
        Assert.IsTrue(temp.Exists($"tools/esbuild/{Rid}/esbuild.exe"));
        Assert.IsTrue(temp.Exists($"tools/sass/{Rid}/src/dart.exe"));
        Assert.IsTrue(temp.Exists($"tools/sass/{Rid}/src/sass.snapshot"));
        Assert.AreEqual("{ \"esbuild\": \"0.28.1\", \"sass\": \"1.104.1\" }", temp.Read("tools/engines.json").Trim());
    }

    [TestMethod]
    public void A_broken_settings_file_is_reported_by_every_command()
    {
        using var temp = NewProject();
        var settings = temp.Write("webcondenser.json", "{ \"engines\": 5 }");

        foreach (var verb in new[] { "build", "engines", "seed-engines" })
        {
            var run = Run(verb, temp.Path, "--engine-cache", temp.File("cache"));

            Assert.AreEqual(App.Failed, run.ExitCode, verb);
            StringAssert.Contains(run.Error, settings, verb);
            StringAssert.Contains(run.Error, "error " + DiagnosticCodes.SettingsInvalid, verb);
        }
    }
}

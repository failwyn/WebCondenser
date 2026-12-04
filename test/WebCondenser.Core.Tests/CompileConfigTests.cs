using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using WebCondenser.Engines;
using WebCondenser.Internal;

namespace WebCondenser.Tests;

[TestClass]
public class CompileConfigTests
{
    private const string Legacy = @"[
  {
    ""outputFile"": ""wwwroot/css/site.css"",
    ""inputFile"": ""Styles/site.scss"",
    ""minify"": { ""enabled"": false },
    ""options"": { ""sourceMap"": true, ""relativeUrls"": false }
  },
  // second entry takes the defaults
  { ""outputFile"": ""wwwroot/css/other.css"", ""inputFile"": ""Styles/other.scss"" }
]";

    private const string Defaults = @"{
  ""compilers"": { ""sass"": { ""autoPrefix"": """", ""loadPaths"": """", ""style"": ""compressed"", ""sourceMapUrls"": ""relative"", ""relativeUrls"": false, ""sourceMap"": false } },
  ""minifiers"": { ""css"": { ""enabled"": true, ""termSemicolons"": true, ""gzip"": true } }
}";

    private static string Rid => System.Runtime.InteropServices.RuntimeInformation.OSArchitecture == System.Runtime.InteropServices.Architecture.Arm64
        ? "win-arm64"
        : "win-x64";

    private static string[] Arguments(CompileEntry entry, List<Diagnostic>? diagnostics = null) =>
        SassOptions.FromEntry(entry, diagnostics).ToArguments().ToArray();

    [TestMethod]
    public void Entries_and_their_defaults_are_read()
    {
        using var temp = new TempDir();
        var legacy = temp.Write("compilerconfig.json", Legacy);
        temp.Write("compilerconfig.json.defaults", Defaults);

        var result = CompileConfig.LoadProject(temp.Path);

        Assert.IsTrue(result.Success);
        Assert.AreEqual(legacy, result.SourceFile);
        Assert.HasCount(2, result.Entries);

        var first = result.Entries[0];
        Assert.AreEqual(temp.File("Styles/site.scss"), first.InputPath);
        Assert.AreEqual(temp.File("wwwroot/css/site.css"), first.OutputPath);
        Assert.IsTrue(first.IsSass);
        Assert.IsFalse(first.Minify.Enabled, "the entry's own setting wins");
        Assert.IsTrue(first.Minify.Gzip, "what the entry leaves out comes from the defaults");
        Assert.AreEqual("True", first.GetOption("sourceMap"));
        Assert.AreEqual("compressed", first.GetOption("style"));
        Assert.IsTrue(first.OutputUtf8Identifier);
        Assert.IsTrue(first.IncludeInProject);

        var second = result.Entries[1];
        Assert.IsTrue(second.Minify.Enabled);
        Assert.AreEqual("False", second.GetOption("sourceMap"));
    }

    [TestMethod]
    public void A_script_entry_takes_the_babel_and_javascript_defaults()
    {
        using var temp = new TempDir();
        temp.Write("compilerconfig.json", @"[
  { ""inputFile"": ""Scripts/app.jsx"", ""outputFile"": ""wwwroot/js/app.js"" },
  { ""inputFile"": ""Scripts/old.ES6"", ""outputFile"": ""wwwroot/js/old.js"", ""minify"": { ""enabled"": false }, ""options"": { ""target"": ""esnext"" } },
  { ""inputFile"": ""Styles/site.scss"", ""outputFile"": ""wwwroot/css/site.css"" },
  { ""inputFile"": ""Scripts/site.js"", ""outputFile"": ""wwwroot/js/site.es5.js"" }
]");
        temp.Write("compilerconfig.json.defaults", @"{
  ""compilers"": { ""sass"": { ""style"": ""compressed"" }, ""babel"": { ""sourceMap"": true, ""target"": ""es2017"" } },
  ""minifiers"": { ""css"": { ""gzip"": true }, ""javascript"": { ""renameLocals"": false } }
}");

        var result = CompileConfig.LoadProject(temp.Path);

        Assert.IsEmpty(result.AllDiagnostics.ToList());
        var script = result.Entries[0];
        Assert.IsTrue(script.IsScript && script.IsSupported && !script.IsSass);
        Assert.AreEqual("True", script.GetOption("sourceMap"));
        Assert.AreEqual("es2017", script.GetOption("target"));
        Assert.IsNull(script.GetOption("style"));
        Assert.IsTrue(script.MinifiesOutput);
        Assert.IsFalse(script.Minify.GetBool("renameLocals", true));
        Assert.IsFalse(script.Minify.Gzip);

        var own = result.Entries[1];
        Assert.IsTrue(own.IsScript);
        Assert.AreEqual("esnext", own.GetOption("target"), "the entry's own value wins");
        Assert.IsFalse(own.MinifiesOutput);

        var sass = result.Entries[2];
        Assert.IsTrue(sass.IsSass && sass.IsSupported && !sass.IsScript);
        Assert.IsNull(sass.GetOption("target"));
        Assert.IsTrue(sass.Minify.Gzip);
        Assert.IsTrue(sass.Minify.GetBool("renameLocals", true));

        var plain = result.Entries[3];
        Assert.IsTrue(plain.IsScript, "a .js file listed here is compiled as well");
        Assert.AreEqual("es2017", plain.GetOption("target"));
        Assert.IsFalse(plain.Minify.GetBool("renameLocals", true));
    }

    [TestMethod]
    public void Without_a_defaults_file_the_built_in_defaults_apply()
    {
        using var temp = new TempDir();
        temp.Write("compilerconfig.json", Legacy);

        var second = CompileConfig.LoadProject(temp.Path).Entries[1];

        Assert.IsTrue(second.Minify.Enabled);
        Assert.IsNull(second.GetOption("style"));
        CollectionAssert.AreEqual(
            new[] { "--no-source-map", "--quiet", "--quiet-deps", "--style=expanded", "--no-error-css", "--no-color", "--no-unicode" },
            Arguments(second));
    }

    [TestMethod]
    public void The_combined_file_wins_and_reports_the_ignored_one()
    {
        using var temp = new TempDir();
        var legacy = temp.Write("compilerconfig.json", Legacy);
        var combined = temp.Write("webcondenser.json", @"{
  ""compile"": [ { ""outputFile"": ""css/new.css"", ""inputFile"": ""scss/new.scss"" } ],
  ""compileDefaults"": { ""minifiers"": { ""css"": { ""enabled"": false } } }
}");

        var result = CompileConfig.LoadProject(temp.Path);

        Assert.AreEqual(combined, result.SourceFile);
        Assert.AreEqual("css/new.css", result.Entries.Single().OutputFile);
        Assert.AreEqual(combined, result.Entries[0].ConfigFile);
        Assert.IsFalse(result.Entries[0].Minify.Enabled, "compileDefaults in the combined file are applied");
        Assert.AreEqual(DiagnosticCodes.ConfigIgnored, result.Diagnostics.Single().Code);
        Assert.AreEqual(legacy, result.Diagnostics.Single().File);
    }

    [TestMethod]
    public void The_old_defaults_file_still_applies_to_entries_in_the_combined_file()
    {
        using var temp = new TempDir();
        temp.Write("compilerconfig.json.defaults", Defaults);
        temp.Write("webcondenser.json", @"{ ""compile"": [ { ""outputFile"": ""css/new.css"", ""inputFile"": ""scss/new.scss"" } ] }");

        var entry = CompileConfig.LoadProject(temp.Path).Entries.Single();

        Assert.AreEqual("compressed", entry.GetOption("style"));
        Assert.IsTrue(entry.Minify.Gzip);
    }

    [TestMethod]
    public void A_project_with_no_compile_config_has_no_entries()
    {
        using var temp = new TempDir();

        var result = CompileConfig.LoadProject(temp.Path);

        Assert.IsTrue(result.Success);
        Assert.IsNull(result.SourceFile);
        Assert.IsEmpty(result.Entries);
    }

    [TestMethod]
    public void An_entry_without_input_or_output_is_an_error()
    {
        using var temp = new TempDir();
        temp.Write("compilerconfig.json", @"[ { ""outputFile"": ""a.css"" }, { ""inputFile"": ""b.scss"" }, { ""outputFile"": ""c.css"", ""inputFile"": ""c.scss"" } ]");

        var result = CompileConfig.LoadProject(temp.Path);

        Assert.IsFalse(result.Success);
        Assert.HasCount(1, result.Entries);
        Assert.HasCount(2, result.Diagnostics);
        Assert.IsTrue(result.Diagnostics.All(d => d.Code == DiagnosticCodes.CompileEntryInvalid));
    }

    [TestMethod]
    public void Options_become_sass_flags()
    {
        var config = Path.Combine(Path.GetTempPath(), "wc-compile", "compilerconfig.json");
        var entry = new CompileEntry(config, "a.scss", "a.css", options: new Dictionary<string, object?>
        {
            ["sourceMap"] = true,
            ["sourceMapUrls"] = "absolute",
            ["embedSources"] = false,
            ["style"] = "compressed",
            ["loadPaths"] = "node_modules; shared/scss,vendor",
            ["quietDeps"] = false,
        });

        CollectionAssert.AreEqual(
            new[]
            {
                "--embed-source-map", "--source-map-urls=absolute", "--quiet", "--style=compressed",
                "--load-path=node_modules", "--load-path=shared/scss", "--load-path=vendor",
                "--no-error-css", "--no-color", "--no-unicode",
            },
            Arguments(entry));
    }

    [TestMethod]
    public void A_source_map_embeds_its_sources_and_uses_relative_paths_by_default()
    {
        var config = Path.Combine(Path.GetTempPath(), "wc-compile", "compilerconfig.json");

        var fromOption = Arguments(new CompileEntry(config, "a.scss", "a.css", options: new Dictionary<string, object?> { ["sourceMap"] = true }));
        var fromEntry = Arguments(new CompileEntry(config, "a.scss", "a.css", sourceMap: true));

        CollectionAssert.AreEqual(new[] { "--embed-source-map", "--source-map-urls=relative", "--embed-sources" }, fromOption.Take(3).ToArray());
        CollectionAssert.AreEqual(fromOption, fromEntry);
    }

    [TestMethod]
    public void Only_the_entry_itself_turns_url_rewriting_off()
    {
        var config = Path.Combine(Path.GetTempPath(), "wc-compile", "compilerconfig.json");
        var defaults = new Dictionary<string, object?> { ["relativeUrls"] = false };

        Assert.IsTrue(SassOptions.FromEntry(new CompileEntry(config, "a.scss", "a.css", defaultOptions: defaults), null).RelativeUrls);
        Assert.IsFalse(SassOptions.FromEntry(new CompileEntry(config, "a.scss", "a.css", options: defaults), null).RelativeUrls);
    }

    [TestMethod]
    public void Options_that_cannot_be_honoured_produce_warnings()
    {
        var config = Path.Combine(Path.GetTempPath(), "wc-compile", "compilerconfig.json");
        var entry = new CompileEntry(config, "a.scss", "a.css", options: new Dictionary<string, object?> { ["autoPrefix"] = " last 2 versions ", ["style"] = "nested" });
        var diagnostics = new List<Diagnostic>();

        var arguments = Arguments(entry, diagnostics);

        Assert.HasCount(1, diagnostics);
        Assert.IsTrue(diagnostics.All(d => d.Severity == DiagnosticSeverity.Warning && d.Code == DiagnosticCodes.OptionNotSupported));
        CollectionAssert.Contains(arguments, "--style=expanded");
        Assert.AreEqual("last 2 versions", entry.AutoPrefix, "the browser list is passed on, not warned about");
        Assert.IsNull(new CompileEntry(config, "a.scss", "a.css", options: new Dictionary<string, object?> { ["autoPrefix"] = " " }).AutoPrefix);
    }

    [TestMethod]
    public void A_sass_error_is_parsed_with_the_file_it_happened_in()
    {
        const string Log = "Error: 1px and 1em have incompatible units.\n  ,\n1 | .b { width: 1px + 1em; }\n  |             ^^^^^^^^^\n  '\n  src\\parts\\_bad.scss 1:13  @use\n  src\\uses-bad.scss 1:1     root stylesheet\n";
        var cwd = Path.Combine(Path.GetTempPath(), "wc-compile");

        var error = SassRunner.ParseError(Log, cwd, Path.Combine(cwd, "src", "uses-bad.scss"), 65);

        Assert.AreEqual(DiagnosticSeverity.Error, error.Severity);
        Assert.AreEqual("1px and 1em have incompatible units.", error.Message);
        Assert.AreEqual(Path.Combine(cwd, "src", "parts", "_bad.scss"), error.File);
        Assert.AreEqual(1, error.Line);
        Assert.AreEqual(13, error.Column);
    }

    [TestMethod]
    public void Output_that_is_not_an_error_report_is_passed_on_as_the_message()
    {
        var input = Path.Combine(Path.GetTempPath(), "wc-compile", "a.scss");

        var error = SassRunner.ParseError("Something unexpected happened.\n", Path.GetTempPath(), input, 70);

        Assert.AreEqual("Something unexpected happened.", error.Message);
        Assert.AreEqual(input, error.File);
        Assert.AreEqual(0, error.Line);
    }

    [TestMethod]
    public void Dependencies_follow_use_forward_and_import()
    {
        using var temp = new TempDir();
        var root = temp.Write("scss/site.scss", "@use 'sass:math';\n@use \"parts/colors\" as c with ($brand: \"x\");\n@import 'legacy', \"more/extra.scss\";\n// @use 'commented-out';\n/* @import 'also-commented'; */\n@import url(plain.css);\n");
        var colors = temp.Write("scss/parts/_colors.scss", "@forward 'tokens';\n");
        var tokens = temp.Write("scss/parts/tokens/_index.scss", "$a: 1;\n");
        var legacy = temp.Write("scss/_legacy.scss", "@include meta.load-css('loaded');\n");
        var loaded = temp.Write("shared/_loaded.scss", ".x { y: z }\n");
        var extra = temp.Write("scss/more/extra.scss", ".e { f: g }\n");

        var files = SassDependencies.Resolve(root, [temp.File("shared")], out var complete);

        Assert.IsTrue(complete);
        CollectionAssert.AreEquivalent(new[] { root, colors, tokens, legacy, loaded, extra }, files.ToArray());
    }

    [TestMethod]
    public void A_reference_that_cannot_be_followed_is_reported_as_incomplete()
    {
        using var temp = new TempDir();
        var missing = temp.Write("a.scss", "@use 'not-there';\n");
        var computed = temp.Write("b.scss", "$name: 'x';\n@import \"theme-#{$name}\";\n");

        SassDependencies.Resolve(missing, [], out var missingComplete);
        SassDependencies.Resolve(computed, [], out var computedComplete);

        Assert.IsFalse(missingComplete);
        Assert.IsFalse(computedComplete);
    }

    [TestMethod]
    public void Only_files_below_the_engine_folder_are_taken_from_an_archive()
    {
        var tarball = TarBuilder.Create(
            ("package/package.json", Encoding.ASCII.GetBytes("{}")),
            ("package/dart-sass/sass.bat", Encoding.ASCII.GetBytes("bat")),
            ("package/dart-sass/src/dart.exe", Encoding.ASCII.GetBytes("dart")),
            ("package/dart-sass/src/sass.snapshot", Encoding.ASCII.GetBytes("snapshot")),
            ("package/dart-sass/../escape.exe", Encoding.ASCII.GetBytes("bad")),
            ("package/dart-sass/C:/absolute.exe", Encoding.ASCII.GetBytes("bad")));

        var files = TarReader.ExtractFiles(tarball, "package/dart-sass/", 1 << 20);

        CollectionAssert.AreEquivalent(new[] { "sass.bat", "src/dart.exe", "src/sass.snapshot" }, files.Keys.ToArray());
        Assert.AreEqual("snapshot", Encoding.ASCII.GetString(files["src/sass.snapshot"]));
        Assert.ThrowsExactly<InvalidDataException>(() => TarReader.ExtractFiles(tarball, "package/dart-sass/", 5));
    }

    [TestMethod]
    public async Task Sass_is_downloaded_as_a_folder_and_found_again_in_the_cache()
    {
        using var temp = new TempDir();
        var tarball = TarBuilder.Create(
            ("package/dart-sass/sass.bat", Encoding.ASCII.GetBytes("bat")),
            ("package/dart-sass/src/dart.exe", Encoding.ASCII.GetBytes("dart")),
            ("package/dart-sass/src/sass.snapshot", Encoding.ASCII.GetBytes("snapshot")));
        string integrity;
        using (var sha = SHA512.Create())
        {
            integrity = "sha512-" + System.Convert.ToBase64String(sha.ComputeHash(tarball));
        }

        var manifest = new EngineManifest([new EngineRelease(EngineKind.Sass, "9.9.9", Rid, EngineInfo.Of(EngineKind.Sass).PackageName(Rid), integrity)]);
        var requested = new List<string>();
        var options = new EngineResolverOptions
        {
            CacheDirectory = temp.File("cache"),
            HttpHandler = new FakeHttpHandler(uri =>
            {
                requested.Add(uri.AbsoluteUri);
                return FakeHttpHandler.Bytes(tarball);
            }),
        };
        var resolver = new EngineResolver(options, manifest);

        var first = await resolver.ResolveAsync(EngineKind.Sass, requestedVersion: "9.9.9");
        var second = await resolver.ResolveAsync(EngineKind.Sass, requestedVersion: "9.9.9");

        Assert.AreEqual(EngineSource.Download, first.Source);
        Assert.AreEqual(temp.File($"cache/sass/9.9.9/{Rid}/src/dart.exe"), first.Path);
        Assert.AreEqual("snapshot", temp.Read($"cache/sass/9.9.9/{Rid}/src/sass.snapshot"));
        Assert.AreEqual(EngineSource.Cache, second.Source);
        var package = EngineInfo.Of(EngineKind.Sass).PackageName(Rid);
        CollectionAssert.AreEqual(new[] { $"https://registry.npmjs.org/{package}/-/{package}-9.9.9.tgz" }, requested);
    }

    [TestMethod]
    public async Task A_half_present_sass_folder_is_not_a_cache_hit()
    {
        using var temp = new TempDir();
        temp.Write($"cache/sass/1.108.2/{Rid}/src/dart.exe", "x");
        var options = new EngineResolverOptions { CacheDirectory = temp.File("cache"), AllowDownload = false, VerifyFiles = false };

        await Assert.ThrowsExactlyAsync<EngineResolutionException>(() => new EngineResolver(options).ResolveAsync(EngineKind.Sass));

        temp.Write($"cache/sass/1.108.2/{Rid}/src/sass.snapshot", "x");
        var location = await new EngineResolver(options).ResolveAsync(EngineKind.Sass);
        Assert.AreEqual(EngineSource.Cache, location.Source);
    }

    [TestMethod]
    public async Task A_sass_pin_in_the_project_file_is_honoured()
    {
        using var temp = new TempDir();
        temp.Write("app/webcondenser.json", @"{ ""engines"": { ""sass"": ""1.104.1"" } }");
        var pinned = temp.Write($"cache/sass/1.104.1/{Rid}/src/dart.exe", "x");
        temp.Write($"cache/sass/1.104.1/{Rid}/src/sass.snapshot", "x");
        var options = new EngineResolverOptions { CacheDirectory = temp.File("cache"), AllowDownload = false, VerifyFiles = false };

        var location = await new EngineResolver(options).ResolveAsync(EngineKind.Sass, temp.File("app"));

        Assert.AreEqual(pinned, location.Path);
        Assert.AreEqual("1.104.1", location.Version);
    }
}

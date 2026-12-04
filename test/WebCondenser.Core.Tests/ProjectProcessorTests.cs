using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using WebCondenser.Engines;

namespace WebCondenser.Tests;

[TestClass]
public class ProjectProcessorTests
{
    private const string CompileConfigJson = @"[ { ""inputFile"": ""scss/site.scss"", ""outputFile"": ""css/site.css"", ""minify"": { ""enabled"": false } } ]";
    private const string BundleConfigJson = @"[ { ""outputFileName"": ""js/all.min.js"", ""inputFiles"": [ ""js/one.js"" ] } ]";

    private static string Rid => System.Runtime.InteropServices.RuntimeInformation.OSArchitecture == System.Runtime.InteropServices.Architecture.Arm64
        ? "win-arm64"
        : "win-x64";

    private static TempDir NewProject()
    {
        var temp = new TempDir();
        temp.Write("scss/site.scss", ".a { color: #336699; }\n");
        temp.Write("js/one.js", "var counter = 0;\n");
        temp.Write("compilerconfig.json", CompileConfigJson);
        temp.Write("bundleconfig.json", BundleConfigJson);
        return temp;
    }

    private static ProjectProcessor NewProcessor(ProjectProcessorOptions? options = null)
    {
        options ??= new ProjectProcessorOptions();
        options.SassPath = TestEngine.SassPath;
        options.EsbuildPath = TestEngine.EsbuildPath;
        return new ProjectProcessor(options);
    }

    private static EngineKind[] Required(string compile, string bundles)
    {
        using var temp = new TempDir();
        temp.Write("compilerconfig.json", compile);
        temp.Write("bundleconfig.json", bundles);
        return ProjectProcessor.RequiredEngines(temp.Path).ToArray();
    }

    [TestMethod]
    public void Only_the_engines_the_config_uses_are_required()
    {
        const string NoMinify = @", ""minify"": { ""enabled"": false }";
        string Compile(string input, string extra = "") => $@"[ {{ ""inputFile"": ""{input}"", ""outputFile"": ""site.css""{extra} }} ]";
        string Bundle(string output, string extra = "") => $@"[ {{ ""outputFileName"": ""{output}"", ""inputFiles"": [ ""a"" ]{extra} }} ]";

        CollectionAssert.AreEqual(new[] { EngineKind.Sass, EngineKind.Esbuild }, Required(Compile("site.scss"), "[]"));
        CollectionAssert.AreEqual(new[] { EngineKind.Sass }, Required(Compile("site.scss", NoMinify), Bundle("all.js", NoMinify)));
        CollectionAssert.AreEqual(new[] { EngineKind.Esbuild }, Required("[]", Bundle("all.min.js")));
        CollectionAssert.AreEqual(new[] { EngineKind.Esbuild }, Required(Compile("site.less"), Bundle("all.min.css")));
        CollectionAssert.AreEqual(new[] { EngineKind.Esbuild }, Required(Compile("app.jsx", NoMinify), "[]"));
        CollectionAssert.AreEqual(new[] { EngineKind.Esbuild }, Required(Compile("plain.js", NoMinify), "[]"));
        CollectionAssert.AreEqual(new[] { EngineKind.Sass, EngineKind.Esbuild }, Required(Compile("site.scss", NoMinify + @" }, { ""inputFile"": ""old.es6"", ""outputFile"": ""old.js"""), "[]"));
        Assert.IsEmpty(Required(Compile("site.less"), Bundle("page.min.html")));
        Assert.IsEmpty(Required("[]", "[]"));
    }

    [TestMethod]
    public void Required_engines_for_one_config_file_ignore_the_other()
    {
        using var temp = NewProject();

        CollectionAssert.AreEqual(new[] { EngineKind.Sass }, ProjectProcessor.RequiredEngines(temp.File("compilerconfig.json")).ToArray());
        CollectionAssert.AreEqual(new[] { EngineKind.Esbuild }, ProjectProcessor.RequiredEngines(temp.File("bundleconfig.json")).ToArray());
        CollectionAssert.AreEqual(new[] { EngineKind.Sass, EngineKind.Esbuild }, ProjectProcessor.RequiredEngines(temp.Path).ToArray());
    }

    [TestMethod]
    [TestCategory("Integration")]
    public void A_config_file_limits_the_work_to_that_file()
    {
        using var temp = NewProject();
        var processor = NewProcessor();

        var bundlesOnly = processor.Process(temp.File("bundleconfig.json"));
        Assert.IsTrue(bundlesOnly.Success);
        Assert.IsEmpty(bundlesOnly.Compiled);
        Assert.HasCount(1, bundlesOnly.Bundles);
        Assert.IsFalse(temp.Exists("css/site.css"));
        Assert.IsTrue(temp.Exists("js/all.min.js"));

        var compileOnly = processor.Process(temp.File("compilerconfig.json"));
        Assert.IsTrue(compileOnly.Success);
        Assert.HasCount(1, compileOnly.Compiled);
        Assert.IsEmpty(compileOnly.Bundles);
        Assert.IsTrue(temp.Exists("css/site.css"));
    }

    [TestMethod]
    [TestCategory("Integration")]
    public void The_defaults_file_and_the_combined_file_stand_for_their_entries()
    {
        using var temp = NewProject();
        temp.Write("compilerconfig.json.defaults", @"{ ""compilers"": { ""sass"": { ""style"": ""compressed"" } } }");
        temp.Write("webcondenser.json", "{ }");
        var processor = NewProcessor();

        var fromDefaults = processor.Process(temp.File("compilerconfig.json.defaults"));
        var fromCombined = processor.Process(temp.File("webcondenser.json"));

        Assert.HasCount(1, fromDefaults.Compiled);
        Assert.IsEmpty(fromDefaults.Bundles);
        Assert.AreEqual(".a{color:#369}\n", temp.Read("css/site.css"));
        Assert.HasCount(1, fromCombined.Compiled);
        Assert.HasCount(1, fromCombined.Bundles);
    }

    [TestMethod]
    [TestCategory("Integration")]
    public void Each_result_is_announced_as_it_finishes()
    {
        using var temp = NewProject();
        var seen = new List<string>();
        var processor = NewProcessor(new ProjectProcessorOptions
        {
            Compiled = r => seen.Add("compiled " + r.Entry.OutputFile),
            Bundled = r => seen.Add("bundled " + r.Bundle.OutputFileName),
        });

        var result = processor.Process(temp.Path);

        Assert.IsTrue(result.Success);
        CollectionAssert.AreEqual(new[] { "compiled css/site.css", "bundled js/all.min.js" }, seen);
    }

    [TestMethod]
    [TestCategory("Integration")]
    public void A_warning_in_the_settings_is_reported_once_however_many_stylesheets_are_minified()
    {
        using var temp = new TempDir();
        temp.Write("scss/a.scss", ".a { color: #336699; }\n");
        temp.Write("scss/b.scss", ".b { color: #996633; }\n");
        temp.Write("webcondenser.json", @"{
  ""engines"": { ""esbuld"": ""0.28.2"" },
  ""compile"": [
    { ""inputFile"": ""scss/a.scss"", ""outputFile"": ""css/a.css"" },
    { ""inputFile"": ""scss/b.scss"", ""outputFile"": ""css/b.css"" }
  ]
}");

        var result = NewProcessor().Process(temp.Path);

        Assert.IsTrue(result.Success);
        Assert.IsTrue(temp.Exists("css/a.min.css"));
        Assert.IsTrue(temp.Exists("css/b.min.css"));
        Assert.AreEqual(1, result.AllDiagnostics.Count(d => d.Message.Contains("esbuld")));
    }

    [TestMethod]
    public void A_broken_settings_file_stops_the_run()
    {
        using var temp = NewProject();
        temp.Write("webcondenser.json", "{ \"engines\": 5 }");

        var result = new ProjectProcessor().Process(temp.Path);

        Assert.IsFalse(result.Success);
        Assert.IsEmpty(result.Compiled);
        Assert.IsEmpty(result.Bundles);
        Assert.AreEqual(DiagnosticCodes.SettingsInvalid, result.ConfigDiagnostics.Single(d => d.Severity == DiagnosticSeverity.Error).Code);
    }

    [TestMethod]
    [TestCategory("Integration")]
    public void Clean_deletes_what_a_build_wrote_and_nothing_else()
    {
        using var temp = NewProject();
        Assert.IsTrue(NewProcessor().Process(temp.Path).Success);

        var result = ProjectProcessor.Clean(temp.Path);

        Assert.IsTrue(result.Success);
        CollectionAssert.AreEquivalent(new[] { temp.File("css/site.css"), temp.File("js/all.min.js") }, result.DeletedFiles.ToArray());
        Assert.IsTrue(temp.Exists("scss/site.scss"));
        Assert.IsTrue(temp.Exists("js/one.js"));
        Assert.IsEmpty(ProjectProcessor.Clean(temp.Path).DeletedFiles);
    }

    [TestMethod]
    public void Clean_leaves_the_output_of_entries_that_are_not_built_here()
    {
        using var temp = new TempDir();
        temp.Write("compilerconfig.json", @"[ { ""inputFile"": ""less/site.less"", ""outputFile"": ""less/site.css"" } ]");
        temp.Write("bundleconfig.json", @"[ { ""outputFileName"": ""pages/all.min.html"", ""inputFiles"": [ ""pages/a.html"" ] } ]");
        temp.Write("less/site.less", ".a { color: red }");
        temp.Write("less/site.css", ".a { color: red }");
        temp.Write("less/site.min.css", ".a{color:red}");
        temp.Write("pages/a.html", "<p>a</p>");
        temp.Write("pages/all.min.html", "<p>a</p>");

        var result = ProjectProcessor.Clean(temp.Path);

        Assert.IsEmpty(result.DeletedFiles);
        Assert.IsTrue(temp.Exists("less/site.css"));
        Assert.IsTrue(temp.Exists("less/site.min.css"));
        Assert.IsTrue(temp.Exists("pages/all.min.html"));
    }

    [TestMethod]
    public void Clean_for_one_config_file_leaves_the_other_files_outputs()
    {
        using var temp = NewProject();
        temp.Write("css/site.css", ".a{}");
        temp.Write("js/all.min.js", "var a;");

        var result = ProjectProcessor.Clean(temp.File("bundleconfig.json"));

        CollectionAssert.AreEqual(new[] { temp.File("js/all.min.js") }, result.DeletedFiles.ToArray());
        Assert.IsTrue(temp.Exists("css/site.css"));
    }

    [TestMethod]
    public void Engine_settings_are_read_from_environment_variables()
    {
        var variables = new Dictionary<string, string>
        {
            [EngineResolverOptions.CacheVariable] = @" D:\engines ",
            [EngineResolverOptions.MirrorVariable] = "https://mirror.example/npm",
            [EngineResolverOptions.OfflineVariable] = "TRUE",
            [EngineResolverOptions.AllowUnlistedVariable] = "1",
            [EngineResolverOptions.EsbuildPathVariable] = @"D:\tools\esbuild.exe",
            [EngineResolverOptions.SassPathVariable] = "  ",
        };

        var set = EngineResolverOptions.From(name => variables.TryGetValue(name, out var value) ? value : null);
        var unset = EngineResolverOptions.From(_ => null);

        Assert.AreEqual(@"D:\engines", set.CacheDirectory);
        Assert.AreEqual("https://mirror.example/npm", set.MirrorUrl);
        Assert.IsFalse(set.AllowDownload);
        Assert.IsNotNull(set.ConfirmDownload);
        Assert.AreEqual(@"D:\tools\esbuild.exe", set.ExplicitPaths[EngineKind.Esbuild]);
        Assert.IsFalse(set.ExplicitPaths.ContainsKey(EngineKind.Sass), "a blank value counts as not set");

        Assert.IsNull(unset.CacheDirectory);
        Assert.IsNull(unset.MirrorUrl);
        Assert.IsTrue(unset.AllowDownload);
        Assert.IsNull(unset.ConfirmDownload, "nothing approves an unlisted version by default");
        Assert.IsEmpty(unset.ExplicitPaths);
    }

    [TestMethod]
    public async Task An_engine_can_be_installed_for_another_platform()
    {
        using var temp = new TempDir();
        var other = Rid == "win-x64" ? "win-arm64" : "win-x64";
        var tarball = TarBuilder.Create(
            ("package/dart-sass/src/dart.exe", Encoding.ASCII.GetBytes("dart")),
            ("package/dart-sass/src/sass.snapshot", Encoding.ASCII.GetBytes("snapshot")));
        string integrity;
        using (var sha = SHA512.Create())
        {
            integrity = "sha512-" + Convert.ToBase64String(sha.ComputeHash(tarball));
        }

        var package = EngineInfo.Of(EngineKind.Sass).PackageName(other);
        var manifest = new EngineManifest([new EngineRelease(EngineKind.Sass, "9.9.9", other, package, integrity)]);
        var handler = new FakeHttpHandler(_ => FakeHttpHandler.Bytes(tarball));
        var resolver = new EngineResolver(new EngineResolverOptions { CacheDirectory = temp.File("cache"), HttpHandler = handler }, manifest);

        var first = await resolver.InstallAsync(EngineKind.Sass, "9.9.9", other);
        var second = await resolver.InstallAsync(EngineKind.Sass, "9.9.9", other);

        Assert.AreEqual(EngineSource.Download, first.Source);
        Assert.AreEqual(temp.File($"cache/sass/9.9.9/{other}/src/dart.exe"), first.Path);
        Assert.AreEqual(EngineSource.Cache, second.Source);
        Assert.AreEqual(1, handler.Requests);
        Assert.AreEqual(temp.File("cache"), resolver.CacheDirectory);
    }

    [TestMethod]
    public async Task A_package_folder_named_by_the_host_is_used_without_reading_the_project()
    {
        using var temp = new TempDir();
        var package = temp.File("packages/WebCondenser.Build.1.4.0");
        var exe = temp.Write($"packages/WebCondenser.Build.1.4.0/tools/esbuild/{Rid}/esbuild.exe", "x");
        temp.Write("packages/WebCondenser.Build.1.4.0/tools/engines.json", "{ \"esbuild\": \"0.28.2\" }");
        var messages = new List<string>();
        var options = new EngineResolverOptions { CacheDirectory = temp.File("cache"), AllowDownload = false, PackageDirectory = package, Log = messages.Add, VerifyFiles = false };
        temp.Write("app/webcondenser.json", "{ \"engines\": { \"esbuild\": \"0.28.1\" } }");

        var fromPackage = await new EngineResolver(options).ResolveAsync(EngineKind.Esbuild);
        var pinned = await Assert.ThrowsExactlyAsync<EngineResolutionException>(
            () => new EngineResolver(options).ResolveAsync(EngineKind.Esbuild, temp.File("app")));

        Assert.AreEqual(EngineSource.NuGetPackage, fromPackage.Source);
        Assert.AreEqual(exe, fromPackage.Path);
        Assert.AreEqual("0.28.2", fromPackage.Version);
        StringAssert.Contains(messages.Single(), "WebCondenser.Build 1.4.0 package carries 0.28.2");
        Assert.DoesNotContain("Reference the", pinned.Message, "the project already has the package");
    }

    [TestMethod]
    public async Task Exporting_writes_the_layout_a_package_carries()
    {
        using var temp = new TempDir();
        var sass = TarBuilder.Create(
            ("package/dart-sass/sass.bat", Encoding.ASCII.GetBytes("bat")),
            ("package/dart-sass/src/dart.exe", Encoding.ASCII.GetBytes("dart")),
            ("package/dart-sass/src/sass.snapshot", Encoding.ASCII.GetBytes("snapshot")),
            ("package/dart-sass/src/LICENSE", Encoding.ASCII.GetBytes("licence")));
        var esbuild = TarBuilder.Create(
            ("package/esbuild.exe", Encoding.ASCII.GetBytes("esbuild")),
            ("package/README.md", Encoding.ASCII.GetBytes("readme")));
        string Integrity(byte[] bytes)
        {
            using var sha = SHA512.Create();
            return "sha512-" + Convert.ToBase64String(sha.ComputeHash(bytes));
        }

        var manifest = new EngineManifest(
        [
            new EngineRelease(EngineKind.Sass, "9.9.9", Rid, EngineInfo.Of(EngineKind.Sass).PackageName(Rid), Integrity(sass)),
            new EngineRelease(EngineKind.Esbuild, "8.8.8", Rid, EngineInfo.Of(EngineKind.Esbuild).PackageName(Rid), Integrity(esbuild)),
        ]);
        var handler = new FakeHttpHandler(uri => FakeHttpHandler.Bytes(uri.AbsoluteUri.Contains("sass") ? sass : esbuild));
        var resolver = new EngineResolver(new EngineResolverOptions { CacheDirectory = temp.File("cache"), HttpHandler = handler }, manifest);
        var tools = temp.File("tools");

        var first = await resolver.ExportAsync(EngineKind.Sass, tools, "9.9.9", Rid);
        await resolver.ExportAsync(EngineKind.Esbuild, tools, "8.8.8", Rid);

        Assert.AreEqual(temp.File($"tools/sass/{Rid}/src/dart.exe"), first.Path);
        Assert.AreEqual("snapshot", temp.Read($"tools/sass/{Rid}/src/sass.snapshot"));
        Assert.AreEqual("licence", temp.Read($"tools/sass/{Rid}/src/LICENSE"));
        Assert.IsFalse(temp.Exists($"tools/sass/{Rid}/sass.bat"), "only what runs and its licence are carried");
        Assert.AreEqual("esbuild", temp.Read($"tools/esbuild/{Rid}/esbuild.exe"));
        Assert.IsFalse(temp.Exists($"tools/esbuild/{Rid}/README.md"));
        Assert.AreEqual("{ \"esbuild\": \"8.8.8\", \"sass\": \"9.9.9\" }", temp.Read("tools/engines.json").Trim());

        var fromTools = new EngineResolver(new EngineResolverOptions { CacheDirectory = temp.File("other"), AllowDownload = false, PackageDirectory = temp.Path });
        var found = await fromTools.ResolveAsync(EngineKind.Sass);
        Assert.AreEqual(EngineSource.NuGetPackage, found.Source);
        Assert.AreEqual("9.9.9", found.Version);
    }

    [TestMethod]
    public async Task Installing_rejects_an_unknown_platform_or_version()
    {
        using var temp = new TempDir();
        var resolver = new EngineResolver(new EngineResolverOptions { CacheDirectory = temp.File("cache"), AllowDownload = false });

        await Assert.ThrowsExactlyAsync<EngineResolutionException>(() => resolver.InstallAsync(EngineKind.Esbuild, "0.28.2", "linux-x64"));
        await Assert.ThrowsExactlyAsync<EngineResolutionException>(() => resolver.InstallAsync(EngineKind.Esbuild, "../1.0.0", "win-x64"));
    }
}

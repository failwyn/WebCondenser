using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using WebCondenser.Engines;

namespace WebCondenser.Tests;

[TestClass]
public class ProjectSettingsTests
{
    private const string NullishScript = "var chosen = window.configured ?? 1;\n";

    private static string Rid => System.Runtime.InteropServices.RuntimeInformation.OSArchitecture == System.Runtime.InteropServices.Architecture.Arm64
        ? "win-arm64"
        : "win-x64";

    [TestMethod]
    public void A_project_without_the_file_has_no_pins()
    {
        using var temp = new TempDir();

        ProjectSettings settings = ProjectSettings.Load(temp.Path);

        Assert.IsNull(settings.File);
        Assert.IsNull(settings.Target);
        Assert.IsNull(settings.GetEngineVersion(EngineKind.Esbuild));
        Assert.IsEmpty(settings.Diagnostics);
    }

    [TestMethod]
    public void Pins_and_target_are_read()
    {
        using var temp = new TempDir();
        temp.Write("webcondenser.json", @"{
  // pinned for the whole team
  ""engines"": { ""esbuild"": ""0.27.4"", ""sass"": ""1.104.1"" },
  ""target"": ""es2020"",
}");

        ProjectSettings settings = ProjectSettings.Load(temp.Path);

        Assert.IsEmpty(settings.Diagnostics);
        Assert.AreEqual(temp.File("webcondenser.json"), settings.File);
        Assert.AreEqual("0.27.4", settings.GetEngineVersion(EngineKind.Esbuild));
        Assert.AreEqual("1.104.1", settings.Engines["sass"]);
        Assert.AreEqual("es2020", settings.Target);
    }

    [TestMethod]
    [DataRow(@"{ ""engines"": { ""esbuild"": ""latest"" } }")]
    [DataRow(@"{ ""engines"": { ""esbuild"": ""^0.28.0"" } }")]
    [DataRow(@"{ ""engines"": { ""esbuild"": ""0.28.2/../../x"" } }")]
    [DataRow(@"{ ""engines"": { ""esbuild"": 28 } }")]
    [DataRow(@"{ ""engines"": ""0.28.2"" }")]
    [DataRow(@"{ ""target"": ""es2017 --bundle"" }")]
    [DataRow(@"[ ]")]
    [DataRow(@"{ ""engines"": ")]
    public void Anything_that_is_not_an_exact_value_is_an_error(string json)
    {
        ProjectSettings settings = ProjectSettings.Parse(json, System.IO.Path.Combine(System.IO.Path.GetTempPath(), "webcondenser.json"));

        Assert.IsTrue(settings.HasErrors);
        Assert.AreEqual(DiagnosticCodes.SettingsInvalid, settings.Diagnostics[0].Code);
        Assert.IsNull(settings.GetEngineVersion(EngineKind.Esbuild));
        Assert.IsNull(settings.Target);
    }

    [TestMethod]
    public void A_misspelled_engine_name_is_called_out()
    {
        ProjectSettings settings = ProjectSettings.Parse(@"{ ""engines"": { ""esbiuld"": ""0.28.2"" } }", System.IO.Path.Combine(System.IO.Path.GetTempPath(), "webcondenser.json"));

        Assert.IsFalse(settings.HasErrors);
        Assert.AreEqual(DiagnosticSeverity.Warning, settings.Diagnostics.Single().Severity);
        Assert.IsNull(settings.GetEngineVersion(EngineKind.Esbuild));
    }

    [TestMethod]
    public async Task The_pinned_version_is_the_one_resolved()
    {
        using var temp = new TempDir();
        temp.Write("app/webcondenser.json", @"{ ""engines"": { ""esbuild"": ""0.27.4"" } }");
        temp.Write($"cache/esbuild/0.28.2/{Rid}/esbuild.exe", "default");
        string pinned = temp.Write($"cache/esbuild/0.27.4/{Rid}/esbuild.exe", "pinned");
        var options = new EngineResolverOptions { CacheDirectory = temp.File("cache"), AllowDownload = false };

        EngineLocation location = await new EngineResolver(options).ResolveAsync(EngineKind.Esbuild, temp.File("app"));

        Assert.AreEqual(pinned, location.Path);
        Assert.AreEqual("0.27.4", location.Version);
    }

    [TestMethod]
    public async Task A_pin_wins_over_the_build_package()
    {
        using var temp = new TempDir();
        temp.Write($"solution/packages/WebCondenser.Build.1.4.0/tools/esbuild/{Rid}/esbuild.exe", "from package");
        temp.Write("solution/packages/WebCondenser.Build.1.4.0/tools/engines.json", @"{ ""esbuild"": ""0.28.2"" }");
        temp.Write("solution/app/packages.config", @"<packages><package id=""WebCondenser.Build"" version=""1.4.0"" /></packages>");
        temp.Write("solution/app/webcondenser.json", @"{ ""engines"": { ""esbuild"": ""0.29.0"" } }");
        string pinned = temp.Write($"cache/esbuild/0.29.0/{Rid}/esbuild.exe", "pinned");
        var messages = new List<string>();
        var options = new EngineResolverOptions { CacheDirectory = temp.File("cache"), AllowDownload = false, Log = messages.Add };

        EngineLocation location = await new EngineResolver(options).ResolveAsync(EngineKind.Esbuild, temp.File("solution/app"));

        Assert.AreEqual(EngineSource.Cache, location.Source);
        Assert.AreEqual(pinned, location.Path);
        StringAssert.Contains(messages.Single(), "0.29.0");
        StringAssert.Contains(messages.Single(), "0.28.2");
    }

    [TestMethod]
    public async Task A_pin_that_matches_the_build_package_uses_the_package()
    {
        using var temp = new TempDir();
        string fromPackage = temp.Write($"solution/packages/WebCondenser.Build.1.4.0/tools/esbuild/{Rid}/esbuild.exe", "from package");
        temp.Write("solution/packages/WebCondenser.Build.1.4.0/tools/engines.json", @"{ ""esbuild"": ""0.28.2"" }");
        temp.Write("solution/app/packages.config", @"<packages><package id=""WebCondenser.Build"" version=""1.4.0"" /></packages>");
        temp.Write("solution/app/webcondenser.json", @"{ ""engines"": { ""esbuild"": ""0.28.2"" } }");
        var options = new EngineResolverOptions { CacheDirectory = temp.File("cache"), AllowDownload = false, VerifyFiles = false };

        EngineLocation location = await new EngineResolver(options).ResolveAsync(EngineKind.Esbuild, temp.File("solution/app"));

        Assert.AreEqual(EngineSource.NuGetPackage, location.Source);
        Assert.AreEqual(fromPackage, location.Path);
    }

    [TestMethod]
    public async Task A_version_from_the_host_beats_the_file()
    {
        using var temp = new TempDir();
        temp.Write("app/webcondenser.json", @"{ ""engines"": { ""esbuild"": ""0.27.4"" } }");
        string requested = temp.Write($"cache/esbuild/0.26.0/{Rid}/esbuild.exe", "requested");
        var options = new EngineResolverOptions { CacheDirectory = temp.File("cache"), AllowDownload = false };

        EngineLocation location = await new EngineResolver(options).ResolveAsync(EngineKind.Esbuild, temp.File("app"), "0.26.0");

        Assert.AreEqual(requested, location.Path);
    }

    [TestMethod]
    public async Task A_broken_file_stops_engine_resolution()
    {
        using var temp = new TempDir();
        temp.Write("app/webcondenser.json", @"{ ""engines"": { ""esbuild"": ""newest"" } }");
        temp.Write($"cache/esbuild/0.28.2/{Rid}/esbuild.exe", "default");
        var options = new EngineResolverOptions { CacheDirectory = temp.File("cache"), AllowDownload = false };

        EngineResolutionException error = await Assert.ThrowsExactlyAsync<EngineResolutionException>(
            () => new EngineResolver(options).ResolveAsync(EngineKind.Esbuild, temp.File("app")));

        StringAssert.Contains(error.Message, "webcondenser.json");
    }

    [TestMethod]
    [TestCategory("Integration")]
    public void The_project_target_applies_unless_a_bundle_sets_its_own()
    {
        using var temp = new TempDir();
        temp.Write("js/a.js", NullishScript);
        var processor = new BundleProcessor(new BundleProcessorOptions { EsbuildPath = TestEngine.EsbuildPath, Force = true });
        string config = temp.File("bundleconfig.json");

        // No settings file: syntax is left as written.
        processor.Process(new Bundle(config, "out/default.min.js", new[] { "js/a.js" }));
        StringAssert.Contains(temp.Read("out/default.min.js"), "??");

        // es2019 has no ??, so it is rewritten.
        temp.Write("webcondenser.json", @"{ ""target"": ""es2019"" }");
        BundleResult project = processor.Process(new Bundle(config, "out/project.min.js", new[] { "js/a.js" }));
        Assert.IsEmpty(project.Diagnostics);
        Assert.DoesNotContain("??", temp.Read("out/project.min.js"));

        var own = new MinifySettings(new Dictionary<string, object?> { ["target"] = "esnext" });
        processor.Process(new Bundle(config, "out/bundle.min.js", new[] { "js/a.js" }, own));
        StringAssert.Contains(temp.Read("out/bundle.min.js"), "??");
    }

    [TestMethod]
    public void A_broken_file_stops_bundling()
    {
        using var temp = new TempDir();
        temp.Write("js/a.js", NullishScript);
        temp.Write("webcondenser.json", @"{ ""target"": 2017 }");
        string config = temp.Write("bundleconfig.json", @"[{ ""outputFileName"": ""out/a.min.js"", ""inputFiles"": [""js/a.js""], ""minify"": { ""enabled"": false } }]");
        var processor = new BundleProcessor();

        ConfigProcessResult whole = processor.ProcessConfig(config);
        BundleResult single = processor.Process(BundleConfig.Load(config).Bundles[0]);

        Assert.IsFalse(whole.Success);
        Assert.IsEmpty(whole.Bundles);
        Assert.AreEqual(DiagnosticCodes.SettingsInvalid, whole.ConfigDiagnostics.Single().Code);
        Assert.IsFalse(single.Success);
        Assert.IsFalse(temp.Exists("out/a.min.js"));
    }
}

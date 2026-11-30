using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Build.Framework;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using WebCondenser.Engines;
using WebCondenser.Tests;

namespace WebCondenser.Build.Tests;

internal sealed class FakeBuildEngine : IBuildEngine
{
    public List<BuildErrorEventArgs> Errors { get; } = new List<BuildErrorEventArgs>();

    public List<BuildWarningEventArgs> Warnings { get; } = new List<BuildWarningEventArgs>();

    public List<BuildMessageEventArgs> Messages { get; } = new List<BuildMessageEventArgs>();

    public bool ContinueOnError => false;

    public int LineNumberOfTaskNode => 0;

    public int ColumnNumberOfTaskNode => 0;

    public string ProjectFileOfTaskNode => string.Empty;

    public IEnumerable<string> Shown(MessageImportance importance) =>
        Messages.Where(m => m.Importance == importance).Select(m => m.Message ?? string.Empty);

    public bool BuildProjectFile(string projectFileName, string[] targetNames, IDictionary globalProperties, IDictionary targetOutputs) =>
        throw new NotSupportedException();

    public void LogCustomEvent(CustomBuildEventArgs e)
    {
    }

    public void LogErrorEvent(BuildErrorEventArgs e)
    {
        lock (Errors)
        {
            Errors.Add(e);
        }
    }

    public void LogMessageEvent(BuildMessageEventArgs e)
    {
        lock (Messages)
        {
            Messages.Add(e);
        }
    }

    public void LogWarningEvent(BuildWarningEventArgs e)
    {
        lock (Warnings)
        {
            Warnings.Add(e);
        }
    }
}

// These run the real engines.
[TestClass]
[TestCategory("Integration")]
public class BuildTaskTests
{
    private const string CompileConfigJson = @"[ { ""inputFile"": ""scss/site.scss"", ""outputFile"": ""css/site.css"", ""minify"": { ""enabled"": false } } ]";
    private const string BundleConfigJson = @"[ { ""outputFileName"": ""js/all.min.js"", ""inputFiles"": [ ""js/one.js"" ] } ]";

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

    // Leaves the machine's environment variables out; the engines come from the usual cache.
    private static BuildTask NewTask(TempDir temp, FakeBuildEngine engine, Func<EngineResolverOptions>? options = null) =>
        new BuildTask
        {
            BuildEngine = engine,
            ProjectDirectory = temp.Path,
            ProjectFile = temp.File("App.csproj"),
            EngineOptions = options ?? (() => new EngineResolverOptions()),
        };

    private static Func<EngineResolverOptions> NoEngines(TempDir temp) =>
        () => new EngineResolverOptions { CacheDirectory = temp.File("no-engines"), AllowDownload = false };

    private static string Slashes(string path) => path.Replace('/', Path.DirectorySeparatorChar);

    [ClassInitialize]
    public static void FetchEngines(TestContext context)
    {
        _ = TestEngine.EsbuildPath;
        _ = TestEngine.SassPath;
    }

    [TestMethod]
    public void A_project_is_built_and_names_the_files_it_wrote()
    {
        using TempDir temp = NewProject();
        var first = new FakeBuildEngine();
        var second = new FakeBuildEngine();

        bool built = NewTask(temp, first).Execute();
        bool again = NewTask(temp, second).Execute();

        Assert.IsTrue(built);
        Assert.IsEmpty(first.Errors);
        Assert.IsEmpty(first.Warnings);
        CollectionAssert.AreEqual(
            new[] { "WebCondenser -> " + Slashes("css/site.css"), "WebCondenser -> " + Slashes("js/all.min.js") },
            first.Shown(MessageImportance.High).ToArray());
        StringAssert.Contains(temp.Read("css/site.css"), "#336699");
        Assert.AreEqual("var counter=0;", temp.Read("js/all.min.js"));

        Assert.IsTrue(again);
        Assert.IsEmpty(second.Shown(MessageImportance.High).ToArray(), "a build that changes nothing says nothing");
    }

    [TestMethod]
    public void Generated_files_in_the_content_folder_are_named_unless_the_project_lists_them()
    {
        using var temp = new TempDir();
        temp.Write("js/one.js", "var counter = 0;\n");
        temp.Write("bundleconfig.json", @"[
            { ""outputFileName"": ""wwwroot/js/all.js"", ""inputFiles"": [ ""js/one.js"" ], ""minify"": { ""enabled"": false } },
            { ""outputFileName"": ""wwwroot/js/listed.js"", ""inputFiles"": [ ""js/one.js"" ], ""minify"": { ""enabled"": false } },
            { ""outputFileName"": ""elsewhere/all.js"", ""inputFiles"": [ ""js/one.js"" ], ""minify"": { ""enabled"": false } } ]");
        BuildTask plain = NewTask(temp, new FakeBuildEngine());
        BuildTask web = NewTask(temp, new FakeBuildEngine());
        web.ContentFolder = "wwwroot";
        web.KnownFiles = new[] { "wwwroot/js/listed.js", "appsettings.json" };
        BuildTask again = NewTask(temp, new FakeBuildEngine());
        again.ContentFolder = "wwwroot";

        Assert.IsTrue(plain.Execute());
        Assert.IsTrue(web.Execute());
        Assert.IsTrue(again.Execute());

        Assert.IsEmpty(plain.NewContent, "nothing is named for a project with no content folder");
        CollectionAssert.AreEqual(new[] { Slashes("wwwroot/js/all.js") }, web.NewContent);
        CollectionAssert.AreEqual(new[] { Slashes("wwwroot/js/all.js"), Slashes("wwwroot/js/listed.js") }, again.NewContent, "files that did not change are named too");
    }

    [TestMethod]
    public void A_project_without_config_files_is_left_alone()
    {
        using var temp = new TempDir();
        var engine = new FakeBuildEngine();

        bool result = NewTask(temp, engine, NoEngines(temp)).Execute();

        Assert.IsTrue(result);
        Assert.IsEmpty(engine.Errors);
        Assert.IsEmpty(engine.Messages);
    }

    [TestMethod]
    public void A_sass_error_fails_the_build_and_points_into_the_partial()
    {
        using TempDir temp = NewProject();
        string partial = temp.Write("scss/_colors.scss", "$brand: 1px + 1em;\n");
        var engine = new FakeBuildEngine();

        bool result = NewTask(temp, engine).Execute();

        Assert.IsFalse(result);
        BuildErrorEventArgs error = engine.Errors.Single();
        Assert.AreEqual(DiagnosticCodes.EngineError, error.Code);
        Assert.AreEqual(partial, error.File);
        Assert.AreEqual(1, error.LineNumber);
        StringAssert.Contains(error.Message, "incompatible units");
        Assert.IsTrue(temp.Exists("js/all.min.js"), "the rest of the project is still built");
    }

    [TestMethod]
    public void A_missing_engine_is_an_error_on_the_project_file()
    {
        using TempDir temp = NewProject();
        var engine = new FakeBuildEngine();

        bool result = NewTask(temp, engine, NoEngines(temp)).Execute();

        Assert.IsFalse(result);
        BuildErrorEventArgs error = engine.Errors.Single();
        Assert.AreEqual(DiagnosticCodes.EngineMissing, error.Code);
        Assert.AreEqual(temp.File("App.csproj"), error.File);
        Assert.IsFalse(temp.Exists("css/site.css"));
        Assert.IsFalse(temp.Exists("js/all.min.js"));
    }

    [TestMethod]
    public async Task The_engines_in_the_package_folder_are_used()
    {
        using TempDir temp = NewProject();
        string package = temp.File("packages/WebCondenser.Build.9.9.9");
        var cache = new EngineResolver();
        await cache.ExportAsync(EngineKind.Esbuild, Path.Combine(package, "tools"));
        await cache.ExportAsync(EngineKind.Sass, Path.Combine(package, "tools"));
        var engine = new FakeBuildEngine();
        BuildTask task = NewTask(temp, engine, NoEngines(temp));
        task.PackageDirectory = package + Path.DirectorySeparatorChar + "build" + Path.DirectorySeparatorChar + ".." + Path.DirectorySeparatorChar;

        bool result = task.Execute();

        Assert.IsTrue(result, string.Join(Environment.NewLine, engine.Errors.Select(e => e.Message)));
        string[] details = engine.Shown(MessageImportance.Low).ToArray();
        Assert.IsTrue(details.Any(m => m.Contains("Sass") && m.Contains(EngineSource.NuGetPackage.ToString()) && m.Contains(package)), string.Join(Environment.NewLine, details));
        Assert.IsTrue(details.Any(m => m.Contains("Esbuild") && m.Contains(EngineSource.NuGetPackage.ToString()) && m.Contains(package)));
        Assert.IsTrue(temp.Exists("css/site.css"));
    }

    [TestMethod]
    public void Offline_stops_a_download_even_when_the_machine_allows_one()
    {
        using TempDir temp = NewProject();
        var engine = new FakeBuildEngine();
        BuildTask task = NewTask(temp, engine, () => new EngineResolverOptions { CacheDirectory = temp.File("no-engines") });
        task.Offline = true;

        bool result = task.Execute();

        Assert.IsFalse(result);
        StringAssert.Contains(engine.Errors.Single().Message, "Downloads are turned off");
    }

    [TestMethod]
    public async Task Unlisted_engine_versions_are_only_approved_when_the_project_says_so()
    {
        using TempDir temp = NewProject();
        var refused = new EngineResolverOptions { CacheDirectory = temp.File("no-engines"), AllowDownload = false };
        var approved = new EngineResolverOptions { CacheDirectory = temp.File("no-engines"), AllowDownload = false };
        BuildTask allowing = NewTask(temp, new FakeBuildEngine(), () => approved);
        allowing.AllowUnlistedEngines = true;

        NewTask(temp, new FakeBuildEngine(), () => refused).Execute();
        allowing.Execute();

        Assert.IsFalse(await refused.ConfirmDownload!(null!, default));
        Assert.IsTrue(await approved.ConfirmDownload!(null!, default));
    }

    [TestMethod]
    public void A_target_that_is_not_one_is_an_error()
    {
        using TempDir temp = NewProject();
        var engine = new FakeBuildEngine();
        BuildTask task = NewTask(temp, engine);
        task.Target = "es 2017";

        bool result = task.Execute();

        Assert.IsFalse(result);
        Assert.AreEqual(DiagnosticCodes.SettingsInvalid, engine.Errors.Single().Code);
        Assert.IsFalse(temp.Exists("js/all.min.js"));
    }

    [TestMethod]
    public void A_broken_settings_file_is_reported_where_it_is()
    {
        using TempDir temp = NewProject();
        string settings = temp.Write("webcondenser.json", "{ \"engines\": 5 }");
        var engine = new FakeBuildEngine();

        bool result = NewTask(temp, engine).Execute();

        Assert.IsFalse(result);
        Assert.AreEqual(DiagnosticCodes.SettingsInvalid, engine.Errors.Single().Code);
        Assert.AreEqual(settings, engine.Errors.Single().File);
    }

    [TestMethod]
    public void Force_runs_the_engines_again()
    {
        using TempDir temp = NewProject();
        Assert.IsTrue(NewTask(temp, new FakeBuildEngine()).Execute());
        var engine = new FakeBuildEngine();
        BuildTask task = NewTask(temp, engine);
        task.Force = true;

        bool result = task.Execute();

        Assert.IsTrue(result);
        Assert.IsEmpty(engine.Shown(MessageImportance.High).ToArray(), "the same content is not written again");
        Assert.HasCount(2, engine.Shown(MessageImportance.Low).Where(m => m.Contains("did not change")).ToArray());
    }

    [TestMethod]
    public void Two_builds_of_one_project_at_once_do_not_collide()
    {
        using TempDir temp = NewProject();
        var engines = new[] { new FakeBuildEngine(), new FakeBuildEngine(), new FakeBuildEngine() };

        bool[] results = Task.WhenAll(engines.Select(e => Task.Run(() =>
        {
            BuildTask task = NewTask(temp, e);
            task.Force = true;
            return task.Execute();
        }))).GetAwaiter().GetResult();

        CollectionAssert.AreEqual(new[] { true, true, true }, results);
        Assert.IsEmpty(engines.SelectMany(e => e.Errors).ToArray());
        Assert.AreEqual("var counter=0;", temp.Read("js/all.min.js"));
    }

    [TestMethod]
    public void Clean_deletes_the_outputs_and_says_which()
    {
        using TempDir temp = NewProject();
        Assert.IsTrue(NewTask(temp, new FakeBuildEngine()).Execute());
        var engine = new FakeBuildEngine();

        bool result = new CleanTask { BuildEngine = engine, ProjectDirectory = temp.Path }.Execute();

        Assert.IsTrue(result);
        Assert.IsFalse(temp.Exists("css/site.css"));
        Assert.IsFalse(temp.Exists("js/all.min.js"));
        Assert.IsTrue(temp.Exists("js/one.js"));
        CollectionAssert.AreEquivalent(
            new[] { "WebCondenser: deleted " + Slashes("css/site.css"), "WebCondenser: deleted " + Slashes("js/all.min.js") },
            engine.Shown(MessageImportance.Normal).ToArray());
    }

    [TestMethod]
    public void Clean_does_nothing_without_config_files()
    {
        using var temp = new TempDir();
        temp.Write("css/site.css", ".a{}");
        var engine = new FakeBuildEngine();

        bool result = new CleanTask { BuildEngine = engine, ProjectDirectory = temp.Path }.Execute();

        Assert.IsTrue(result);
        Assert.IsTrue(temp.Exists("css/site.css"));
        Assert.IsEmpty(engine.Messages);
    }
}

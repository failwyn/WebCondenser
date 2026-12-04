using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using WebCondenser.Engines;
using WebCondenser.Tests;

namespace WebCondenser.Vsix.Tests;

[TestClass]
public class BuildAndWatchTests
{
    private const string OneBundle = @"{ ""bundles"": [ { ""outputFileName"": ""wwwroot/all.js"", ""inputFiles"": [ ""js/one.js"" ], ""minify"": { ""enabled"": false } } ] }";

    private sealed class Parts
    {
        public FakePrompt Prompt { get; } = new FakePrompt();

        public FakeLog Log { get; } = new FakeLog();

        public FakeSolution Solution { get; } = new FakeSolution();

        public FakeErrorList ErrorList { get; } = new FakeErrorList();

        public ProblemList Problems { get; private set; } = null!;

        public ProjectBuilder Builder { get; private set; } = null!;

        public static Parts For(TempDir temp)
        {
            var parts = new Parts();
            parts.Solution.Directory = temp.File("sln");
            var guard = new OutputGuard(parts.Prompt, parts.Solution, parts.Log, temp.File("user/settings.json"));
            parts.Problems = new ProblemList(parts.ErrorList, parts.Log);
            parts.Builder = new ProjectBuilder(new DownloadConsent(parts.Prompt), guard, parts.Problems, parts.Log)
            {
                EngineOptions = () => new EngineResolverOptions { CacheDirectory = temp.File("engines"), AllowDownload = false },
            };
            return parts;
        }
    }

    private static string NewProject(TempDir temp, string name, string? config)
    {
        temp.Write($"sln/{name}/js/one.js", "var one = 1;\n");
        temp.Write($"sln/{name}/{name}.csproj", "<Project />");
        if (config != null)
        {
            temp.Write($"sln/{name}/webcondenser.json", config);
        }

        return temp.File($"sln/{name}");
    }

    [TestMethod]
    public async Task A_build_writes_the_outputs_and_says_what_it_did()
    {
        using var temp = new TempDir();
        var app = NewProject(temp, "app", OneBundle);
        var parts = Parts.For(temp);

        var first = await parts.Builder.BuildAsync(app, force: false, quiet: true, default);
        var lines = parts.Log.Lines.Length;
        var second = await parts.Builder.BuildAsync(app, force: false, quiet: true, default);

        Assert.IsTrue(first);
        Assert.IsTrue(second);
        StringAssert.Contains(temp.Read("sln/app/wwwroot/all.js"), "var one = 1;");
        Assert.AreEqual(1, parts.Log.Count("[app] bundled     wwwroot/all.js"));
        Assert.AreEqual(1, parts.Log.Count("[app] 1 file written, 0 warnings, 0 errors"));
        Assert.HasCount(lines, parts.Log.Lines, "a quiet build that changes nothing says nothing");
        Assert.IsEmpty(parts.Prompt.Asked);
    }

    [TestMethod]
    public async Task An_output_outside_the_solution_is_written_only_after_a_yes()
    {
        using var temp = new TempDir();
        var app = NewProject(temp, "app", OneBundle.Replace("wwwroot/all.js", "../../outside/all.js"));
        var parts = Parts.For(temp);

        parts.Prompt.Answer = false;
        var refused = await parts.Builder.BuildAsync(app, force: false, quiet: true, default);

        Assert.IsFalse(refused);
        Assert.IsFalse(Directory.Exists(temp.File("outside")));
        Assert.AreEqual(1, parts.Log.Count("error WC3002"));
        Assert.AreEqual(1, parts.Log.Count("[app] failed      ../../outside/all.js"));

        var again = Parts.For(temp);
        again.Prompt.Answer = true;
        var allowed = await again.Builder.BuildAsync(app, force: false, quiet: true, default);

        Assert.IsTrue(allowed);
        Assert.IsTrue(temp.Exists("outside/all.js"));
    }

    [TestMethod]
    public async Task A_project_whose_settings_cannot_be_read_is_reported_and_nothing_is_asked()
    {
        using var temp = new TempDir();
        var app = NewProject(temp, "app", "{ \"engines\": 5, \"bundles\": [ { \"outputFileName\": \"../../outside/all.js\", \"inputFiles\": [ \"js/one.js\" ] } ] }");
        var parts = Parts.For(temp);
        parts.Prompt.Answer = true;

        var built = await parts.Builder.BuildAsync(app, force: false, quiet: true, default);

        Assert.IsFalse(built);
        Assert.IsEmpty(parts.Prompt.Asked);
        Assert.AreEqual(1, parts.Log.Count("error WC1009"));
        StringAssert.Contains(parts.Log.Lines.Single(l => l.Contains("WC1009")), temp.File("sln/app/webcondenser.json"));
        StringAssert.StartsWith(parts.ErrorList.Entries.Single(), temp.File("sln/app/webcondenser.json") + ": error WC1009");
    }

    [TestMethod]
    public async Task A_builds_problems_are_in_the_error_list_until_a_build_without_them()
    {
        using var temp = new TempDir();
        var app = NewProject(temp, "app", OneBundle.Replace(@"""js/one.js""", @"""js/one.js"", ""js/two.js"""));
        var parts = Parts.For(temp);

        var first = await parts.Builder.BuildAsync(app, force: false, quiet: true, default);

        Assert.IsTrue(first, "a missing input is a warning");
        StringAssert.StartsWith(parts.ErrorList.Entries.Single(), temp.File("sln/app/webcondenser.json") + ": warning WC1003");
        Assert.AreEqual(1, parts.Log.Count("warning WC1003"));

        temp.Write("sln/app/js/two.js", "var two = 2;\n");
        await parts.Builder.BuildAsync(app, force: false, quiet: true, default);

        Assert.IsEmpty(parts.ErrorList.Entries);
    }

    [TestMethod]
    public async Task A_clean_leaves_only_its_own_problems_in_the_error_list()
    {
        using var temp = new TempDir();
        var app = NewProject(temp, "app", OneBundle.Replace(@"""js/one.js""", @"""js/one.js"", ""js/two.js"""));
        var parts = Parts.For(temp);
        await parts.Builder.BuildAsync(app, force: false, quiet: true, default);

        await parts.Builder.CleanAsync(app, default);

        Assert.IsEmpty(parts.ErrorList.Entries);
    }

    [TestMethod]
    public async Task A_project_that_is_no_longer_watched_leaves_the_error_list()
    {
        using var temp = new TempDir();
        var app = NewProject(temp, "app", OneBundle.Replace("js/one.js", "js/missing.js"));
        var parts = Parts.For(temp);
        parts.Solution.ProjectFiles.Add(temp.File("sln/app/app.csproj"));
        using var watcher = new SolutionWatcher(parts.Solution, (_, _) => Task.CompletedTask, parts.Log, parts.Problems);
        await watcher.RefreshAsync(default);
        await parts.Builder.BuildAsync(app, force: false, quiet: true, default);

        Assert.IsNotEmpty(parts.ErrorList.Entries);

        File.Delete(temp.File("sln/app/webcondenser.json"));
        await watcher.RefreshAsync(default);

        Assert.IsEmpty(parts.ErrorList.Entries);
    }

    [TestMethod]
    public async Task An_engine_that_is_not_there_is_reported_at_the_projects_settings_file()
    {
        using var temp = new TempDir();
        var app = NewProject(temp, "app", OneBundle.Replace(@"""minify"": { ""enabled"": false }", @"""minify"": { ""enabled"": true }").Replace("wwwroot/all.js", "wwwroot/all.min.js"));
        var parts = Parts.For(temp);

        var built = await parts.Builder.BuildAsync(app, force: false, quiet: true, default);

        Assert.IsFalse(built);
        var error = parts.Log.Lines.Single(l => l.Contains("error WC2004"));
        StringAssert.StartsWith(error, temp.File("sln/app/webcondenser.json") + ": ");
        StringAssert.Contains(error, "Downloads are turned off");
    }

    [TestMethod]
    public async Task A_clean_deletes_inside_the_solution_and_leaves_the_rest()
    {
        using var temp = new TempDir();
        var app = NewProject(temp, "app", @"{ ""bundles"": [
  { ""outputFileName"": ""wwwroot/all.js"", ""inputFiles"": [ ""js/one.js"" ], ""minify"": { ""enabled"": false } },
  { ""outputFileName"": ""../../outside/all.js"", ""inputFiles"": [ ""js/one.js"" ], ""minify"": { ""enabled"": false } } ] }");
        temp.Write("sln/app/wwwroot/all.js", "built earlier");
        temp.Write("outside/all.js", "someone else's file");
        var parts = Parts.For(temp);

        var cleaned = await parts.Builder.CleanAsync(app, default);

        Assert.IsFalse(cleaned, "one entry was left alone");
        Assert.IsFalse(temp.Exists("sln/app/wwwroot/all.js"));
        Assert.IsTrue(temp.Exists("outside/all.js"));
        Assert.IsEmpty(parts.Prompt.Asked);
        Assert.AreEqual(1, parts.Log.Count("[app] 1 file deleted"));
        StringAssert.Contains(parts.ErrorList.Entries.Single(), "error WC3002");
    }

    [TestMethod]
    public async Task A_download_that_needs_a_yes_is_asked_about_once_when_the_answer_is_no()
    {
        var prompt = new FakePrompt { Answer = false };
        var consent = new DownloadConsent(prompt);
        var request = new EngineDownloadRequest(EngineKind.Sass, "1.77.8", "sass-embedded-win32-x64", new Uri("https://registry.npmjs.org/x.tgz"));
        var other = new EngineDownloadRequest(EngineKind.Sass, "1.78.0", "sass-embedded-win32-x64", new Uri("https://registry.npmjs.org/y.tgz"));

        var first = await consent.AskAsync(request, default);
        var again = await consent.AskAsync(request, default);
        await consent.AskAsync(other, default);

        Assert.IsFalse(first);
        Assert.IsFalse(again);
        Assert.HasCount(2, prompt.Asked, "one question per version");
        StringAssert.Contains(prompt.Asked[0], "Dart Sass 1.77.8");
        StringAssert.Contains(prompt.Asked[0], "registry.npmjs.org");
    }

    [TestMethod]
    public async Task Only_projects_with_a_webcondenser_json_are_watched_and_the_others_are_named_once()
    {
        using var temp = new TempDir();
        var app = NewProject(temp, "app", OneBundle);
        var old = NewProject(temp, "old", null);
        var plain = NewProject(temp, "plain", null);
        temp.Write("sln/old/bundleconfig.json", "[]");
        var solution = new FakeSolution { Directory = temp.File("sln") };
        solution.ProjectFiles.AddRange(new[] { "app", "old", "plain" }.Select(n => temp.File($"sln/{n}/{n}.csproj")));
        var log = new FakeLog();
        using var watcher = new SolutionWatcher(solution, (_, _) => Task.CompletedTask, log);

        var first = await watcher.RefreshAsync(default);
        var second = await watcher.RefreshAsync(default);

        CollectionAssert.AreEqual(new[] { app }, first.ToArray());
        CollectionAssert.AreEqual(new[] { app }, second.ToArray());
        Assert.AreEqual(1, log.Count("[app] watching " + app));
        Assert.AreEqual(1, log.Count("[old] not watched"));
        Assert.AreEqual(0, log.Count("[plain]"));
        CollectionAssert.AreEquivalent(new[] { app, old, plain }, (await watcher.GetProjectDirectoriesAsync(default)).ToArray());

        temp.Write("sln/old/webcondenser.json", "{}");
        File.Delete(temp.File("sln/app/webcondenser.json"));
        var third = await watcher.RefreshAsync(default);

        CollectionAssert.AreEqual(new[] { old }, third.ToArray());
    }

    [TestMethod]
    public async Task While_the_project_system_is_not_answering_the_watchers_stay_as_they_are()
    {
        using var temp = new TempDir();
        var app = NewProject(temp, "app", OneBundle);
        var solution = new FakeSolution { Directory = temp.File("sln") };
        solution.ProjectFiles.Add(temp.File("sln/app/app.csproj"));
        using var watcher = new SolutionWatcher(solution, (_, _) => Task.CompletedTask, new FakeLog());
        await watcher.RefreshAsync(default);

        solution.NotReady = true;
        var during = await watcher.RefreshAsync(default);

        CollectionAssert.AreEqual(new[] { app }, during.ToArray());
        Assert.IsEmpty(await watcher.GetProjectDirectoriesAsync(default));
    }

    [TestMethod]
    public async Task A_change_in_a_watched_project_asks_for_its_build()
    {
        using var temp = new TempDir();
        var app = NewProject(temp, "app", OneBundle);
        var solution = new FakeSolution { Directory = temp.File("sln") };
        solution.ProjectFiles.Add(temp.File("sln/app/app.csproj"));
        var built = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var watcher = new SolutionWatcher(solution, (directory, _) =>
        {
            built.TrySetResult(directory);
            return Task.CompletedTask;
        }, new FakeLog());
        await watcher.RefreshAsync(default);

        temp.Write("sln/app/js/one.js", "var one = 2;\n");
        var finished = await Task.WhenAny(built.Task, Task.Delay(TimeSpan.FromSeconds(10)));

        Assert.AreSame(built.Task, finished, "no build was asked for within ten seconds");
        Assert.AreEqual(app, await built.Task);
    }
}

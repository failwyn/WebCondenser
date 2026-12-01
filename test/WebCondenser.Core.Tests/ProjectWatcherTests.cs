using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace WebCondenser.Tests;

[TestClass]
public class ProjectWatcherTests
{
    private const string CompileConfigJson = @"[ { ""inputFile"": ""scss/site.scss"", ""outputFile"": ""css/site.css"" } ]";
    private const string BundleConfigJson = @"[
  { ""outputFileName"": ""js/all.js"", ""inputFiles"": [ ""js/one.js"", ""js/two.js"" ], ""sourceMap"": true },
  { ""outputFileName"": ""js/single.js"", ""inputFiles"": [ ""js/single.js"" ] },
  { ""outputFileName"": ""css/all.min.css"", ""inputFiles"": [ ""css/site.css"" ], ""minify"": { ""gzip"": true } }
]";

    private static readonly TimeSpan Delay = TimeSpan.FromMilliseconds(60);

    private static TempDir NewProject()
    {
        var temp = new TempDir();
        temp.Write("scss/site.scss", ".a { color: red; }\n");
        temp.Write("js/one.js", "var one = 1;\n");
        temp.Write("js/two.js", "var two = 2;\n");
        temp.Write("js/single.js", "var single = 1;\n");
        temp.Write("compilerconfig.json", CompileConfigJson);
        temp.Write("bundleconfig.json", BundleConfigJson);
        return temp;
    }

    private sealed class Recorder
    {
        private readonly object _gate = new object();
        private readonly List<string[]> _builds = new List<string[]>();

        public Func<Task>? During { get; set; }

        public int Count
        {
            get
            {
                lock (_gate)
                {
                    return _builds.Count;
                }
            }
        }

        public string[] Build(int index)
        {
            lock (_gate)
            {
                return _builds[index];
            }
        }

        public async Task RunAsync(IReadOnlyCollection<string> changes, CancellationToken cancellationToken)
        {
            lock (_gate)
            {
                _builds.Add(changes.ToArray());
            }

            if (During != null)
            {
                await During().ConfigureAwait(false);
            }
        }
    }

    private static ProjectWatcher NewWatcher(TempDir temp, Recorder recorder, Action<Exception>? error = null) =>
        new ProjectWatcher(temp.Path, recorder.RunAsync, new ProjectWatcherOptions { Delay = Delay, Error = error });

    private static bool WaitFor(Func<bool> condition, int milliseconds = 5000)
    {
        var watch = Stopwatch.StartNew();
        while (watch.ElapsedMilliseconds < milliseconds)
        {
            if (condition())
            {
                return true;
            }

            Thread.Sleep(15);
        }

        return condition();
    }

    [TestMethod]
    public void The_outputs_of_a_project_are_what_its_config_says_a_build_writes()
    {
        using TempDir temp = NewProject();

        string[] outputs = ProjectProcessor.Outputs(temp.Path).ToArray();

        CollectionAssert.AreEquivalent(
            new[]
            {
                "css/site.css", "css/site.min.css", "css/site.min.css.map", "css/site.min.css.gz",
                "js/all.js", "js/all.js.gz", "js/all.min.js", "js/all.min.js.map", "js/all.min.js.gz",
                "js/single.js.gz", "js/single.min.js", "js/single.min.js.map", "js/single.min.js.gz",
                "css/all.min.css", "css/all.min.css.map", "css/all.min.css.gz",
            }.Select(temp.File).ToArray(),
            outputs);
        CollectionAssert.DoesNotContain(outputs, temp.File("js/single.js"), "a file minified in place is a source");
    }

    [TestMethod]
    public void Only_sources_and_config_files_of_the_project_count()
    {
        using TempDir temp = NewProject();
        using ProjectWatcher watcher = NewWatcher(temp, new Recorder());

        foreach (string file in new[] { "scss/site.scss", "scss/parts/_new.scss", "js/one.js", "js/single.js", "js/added.mjs", "bundleconfig.json", "compilerconfig.json.defaults", "webcondenser.json" })
        {
            Assert.IsTrue(watcher.IsRelevant(temp.File(file)), file);
        }

        foreach (string file in new[]
        {
            "css/site.css", "css/site.min.css", "js/all.js", "js/all.min.js", "js/all.min.js.map", "css/all.min.css",
            "node_modules/lib/index.js", "obj/Debug/a.js", "bin/x.css", ".git/hooks/a.js", "js/notes.txt", "Views/Home.cshtml",
            "sub/bundleconfig.json", "css/site.css.tmp",
        })
        {
            Assert.IsFalse(watcher.IsRelevant(temp.File(file)), file);
        }

        Assert.IsFalse(watcher.IsRelevant(temp.Path + "-other" + System.IO.Path.DirectorySeparatorChar + "a.js"), "another folder");
    }

    [TestMethod]
    public void A_config_that_cannot_be_read_does_not_stop_the_watcher()
    {
        using TempDir temp = NewProject();
        using ProjectWatcher watcher = NewWatcher(temp, new Recorder());

        temp.Write("bundleconfig.json", @"[ { ""outputFileName"": ""js/all.js"", ""inputFiles"": [ ""js/[z-a]*.js"" ] } ]");
        Assert.IsTrue(watcher.IsRelevant(temp.File("bundleconfig.json")));
        Assert.IsTrue(watcher.IsRelevant(temp.File("js/one.js")));

        temp.Write("bundleconfig.json", "[ { \"outputFileName\": \"js/a\\u0000ll.js\", \"inputFiles\": [ \"js/one.js\" ] } ]");
        Assert.IsTrue(watcher.IsRelevant(temp.File("bundleconfig.json")));
        Assert.IsTrue(watcher.IsRelevant(temp.File("js/one.js")));
    }

    [TestMethod]
    public void A_burst_of_changes_asks_for_one_build()
    {
        using TempDir temp = NewProject();
        var recorder = new Recorder();
        using ProjectWatcher watcher = NewWatcher(temp, recorder);

        watcher.Notify(temp.File("js/one.js"));
        watcher.Notify(temp.File("js/two.js"));
        watcher.Notify(temp.File("js/one.js"));
        watcher.Notify(temp.File("scss/site.scss"));

        Assert.IsTrue(WaitFor(() => recorder.Count == 1));
        Thread.Sleep(Delay + Delay + Delay);
        Assert.AreEqual(1, recorder.Count);
        CollectionAssert.AreEquivalent(new[] { temp.File("js/one.js"), temp.File("js/two.js"), temp.File("scss/site.scss") }, recorder.Build(0));
    }

    [TestMethod]
    public void Changes_to_outputs_ask_for_nothing()
    {
        using TempDir temp = NewProject();
        var recorder = new Recorder();
        using ProjectWatcher watcher = NewWatcher(temp, recorder);

        watcher.Notify(temp.File("css/site.css"));
        watcher.Notify(temp.File("js/all.min.js"));
        watcher.Notify(temp.File("node_modules/a/b.js"));

        Thread.Sleep(Delay + Delay + Delay + Delay);
        Assert.AreEqual(0, recorder.Count);
    }

    [TestMethod]
    public void A_change_made_while_building_gets_a_build_of_its_own()
    {
        using TempDir temp = NewProject();
        var release = new TaskCompletionSource<bool>();
        var recorder = new Recorder { During = () => release.Task };
        using ProjectWatcher watcher = NewWatcher(temp, recorder);

        watcher.Notify(temp.File("js/one.js"));
        Assert.IsTrue(WaitFor(() => recorder.Count == 1));
        watcher.Notify(temp.File("js/two.js"));
        Thread.Sleep(Delay + Delay + Delay);
        Assert.AreEqual(1, recorder.Count, "builds never overlap");

        recorder.During = null;
        release.SetResult(true);

        Assert.IsTrue(WaitFor(() => recorder.Count == 2));
        CollectionAssert.AreEqual(new[] { temp.File("js/two.js") }, recorder.Build(1));
    }

    [TestMethod]
    public void A_file_written_to_disk_is_noticed()
    {
        using TempDir temp = NewProject();
        var recorder = new Recorder();
        using ProjectWatcher watcher = NewWatcher(temp, recorder);
        watcher.Start();

        temp.Write("scss/site.scss", ".a { color: blue; }\n");

        Assert.IsTrue(WaitFor(() => recorder.Count >= 1));
        CollectionAssert.Contains(recorder.Build(0), temp.File("scss/site.scss"));
    }

    [TestMethod]
    public void A_config_change_is_noticed_and_redefines_the_outputs()
    {
        using TempDir temp = NewProject();
        var recorder = new Recorder();
        using ProjectWatcher watcher = NewWatcher(temp, recorder);
        Assert.IsFalse(watcher.IsRelevant(temp.File("js/all.js")));

        temp.Write("bundleconfig.json", "[]");
        watcher.Notify(temp.File("bundleconfig.json"));

        Assert.IsTrue(WaitFor(() => recorder.Count == 1));
        Assert.IsTrue(watcher.IsRelevant(temp.File("js/all.js")), "no longer written by a bundle");
    }

    [TestMethod]
    public void A_failing_build_is_reported_and_watching_goes_on()
    {
        using TempDir temp = NewProject();
        var errors = new List<Exception>();
        var recorder = new Recorder { During = () => throw new InvalidOperationException("boom") };
        using ProjectWatcher watcher = NewWatcher(temp, recorder, errors.Add);

        watcher.Notify(temp.File("js/one.js"));
        Assert.IsTrue(WaitFor(() => errors.Count == 1));
        recorder.During = null;
        watcher.Notify(temp.File("js/two.js"));

        Assert.IsTrue(WaitFor(() => recorder.Count == 2));
        Assert.AreEqual("boom", errors.Single().Message);
    }

    [TestMethod]
    public void Nothing_is_asked_for_after_dispose()
    {
        using TempDir temp = NewProject();
        var recorder = new Recorder();
        ProjectWatcher watcher = NewWatcher(temp, recorder);
        watcher.Start();

        watcher.Dispose();
        watcher.Notify(temp.File("js/one.js"));
        temp.Write("js/two.js", "var two = 3;\n");

        Thread.Sleep(Delay + Delay + Delay + Delay);
        Assert.AreEqual(0, recorder.Count);
    }

    [TestMethod]
    public void A_folder_counts_as_a_project_when_it_has_a_config_file()
    {
        using var temp = new TempDir();
        Assert.IsFalse(ProjectWatcher.HasConfig(temp.Path));

        temp.Write("compilerconfig.json.defaults", "{}");
        Assert.IsFalse(ProjectWatcher.HasConfig(temp.Path), "defaults alone list nothing");

        temp.Write("webcondenser.json", "{}");
        Assert.IsTrue(ProjectWatcher.HasConfig(temp.Path));
    }
}

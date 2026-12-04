using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using WebCondenser.Tests;

namespace WebCondenser.Vsix.Tests;

[TestClass]
public class ErrorListTests
{
    private sealed class Project
    {
        public Project(TempDir temp, string name)
        {
            Directory = temp.File(name);
            Config = temp.Write(name + "/webcondenser.json", "{}");
        }

        public string Directory { get; }

        public string Config { get; }

        public string File(string relative) => Path.Combine(Directory, relative.Replace('/', Path.DirectorySeparatorChar));
    }

    private static Diagnostic Warning(string message, string? file = null, int line = 0, int column = 0) =>
        new Diagnostic(DiagnosticSeverity.Warning, DiagnosticCodes.OptionNotSupported, message, file, line, column);

    private static Diagnostic Error(string message, string? file = null, int line = 0, int column = 0) =>
        new Diagnostic(DiagnosticSeverity.Error, DiagnosticCodes.EngineError, message, file, line, column);

    // A build of the whole project that got to its entries.
    private static async Task BuildAsync(ProblemList problems, Project project, Action<ProblemList.Run> found, bool finished = true, string? path = null)
    {
        var run = problems.Begin(path ?? project.Directory, project.Directory, project.Config);
        found(run);
        await problems.ShowAsync(run, finished, default);
    }

    [TestMethod]
    public async Task A_builds_problems_are_listed_and_the_next_build_replaces_them()
    {
        using var temp = new TempDir();
        var app = new Project(temp, "app");
        var list = new FakeErrorList();
        var problems = new ProblemList(list, new FakeLog());

        await BuildAsync(problems, app, run =>
        {
            run.Add(Warning("bundleconfig.json is ignored"));
            run.Add("compile", app.Config, "css/site.css", false, [Error("expected \"}\"", app.File("Styles/site.scss"), 3, 7)]);
        });

        CollectionAssert.AreEquivalent(
            new[] { $"{app.Config}: warning WC1006: bundleconfig.json is ignored", $"{app.File("Styles/site.scss")}(3,7): error WC2001: expected \"}}\"" },
            list.Entries);

        await BuildAsync(problems, app, run => run.Add("compile", app.Config, "css/site.css", false, []));

        Assert.IsEmpty(list.Entries);
    }

    [TestMethod]
    public async Task An_entry_that_was_left_as_it_was_keeps_the_problems_of_the_build_that_made_it()
    {
        using var temp = new TempDir();
        var app = new Project(temp, "app");
        var list = new FakeErrorList();
        var problems = new ProblemList(list, new FakeLog());
        var missing = Warning("js/two.js was not found", app.Config);
        var dropped = Warning("a rule was left out", app.File("css/a.css"), 12);

        await BuildAsync(problems, app, run => run.Add("bundle", app.Config, "out/a.min.css", false, [missing, dropped]));
        for (var i = 0; i < 3; i++)
        {
            await BuildAsync(problems, app, run => run.Add("bundle", app.Config, "out/a.min.css", true, [missing]));
        }

        CollectionAssert.AreEquivalent(new[] { missing.ToString(), dropped.ToString() }, list.Entries);
        Assert.AreEqual(2, list.Calls, "nothing changed after the first build");

        await BuildAsync(problems, app, run => run.Add("bundle", app.Config, "out/a.min.css", false, [missing]));

        CollectionAssert.AreEquivalent(new[] { missing.ToString() }, list.Entries);
    }

    [TestMethod]
    public async Task An_entry_that_left_the_config_takes_its_problems_along_once_a_build_gets_that_far()
    {
        using var temp = new TempDir();
        var app = new Project(temp, "app");
        var old = temp.Write("app/bundleconfig.json", "[]");
        var list = new FakeErrorList();
        var problems = new ProblemList(list, new FakeLog());
        var sass = Error("undefined variable", app.File("Styles/site.scss"), 2);
        var script = Error("unexpected token", app.File("js/a.js"), 9);

        await BuildAsync(problems, app, run =>
        {
            run.Add("compile", app.Config, "css/site.css", false, [sass]);
            run.Add("bundle", old, "out/a.min.js", false, [script]);
        });
        await BuildAsync(problems, app, run => run.Add(Error("The engine is not there.")), finished: false);

        Assert.HasCount(3, list.Entries, "a build that stopped early says nothing about the entries");

        await BuildAsync(problems, app, _ => { }, path: old);

        CollectionAssert.AreEquivalent(new[] { sass.ToString() }, list.Entries, "a build of one config file speaks for that file's entries only");

        await BuildAsync(problems, app, _ => { });

        Assert.IsEmpty(list.Entries);
    }

    [TestMethod]
    public async Task A_file_two_projects_have_problems_with_shows_both_until_each_is_gone()
    {
        using var temp = new TempDir();
        var one = new Project(temp, "one");
        var two = new Project(temp, "two");
        var shared = temp.File("shared/_mixins.scss");
        var list = new FakeErrorList();
        var problems = new ProblemList(list, new FakeLog());
        var same = Error("undefined mixin", shared, 4);
        var other = Warning("deprecated", shared, 8);

        await BuildAsync(problems, one, run => run.Add("compile", one.Config, "a.css", false, [same]));
        await BuildAsync(problems, two, run => run.Add("compile", two.Config, "b.css", false, [same, other]));

        CollectionAssert.AreEquivalent(new[] { same.ToString(), other.ToString() }, list.Entries, "the same problem is listed once");

        await BuildAsync(problems, two, run => run.Add("compile", two.Config, "b.css", false, []));

        CollectionAssert.AreEquivalent(new[] { same.ToString() }, list.Entries);

        await problems.ForgetAsync([one.Directory], default);

        Assert.IsEmpty(list.Entries);
    }

    [TestMethod]
    public async Task A_problem_without_a_full_path_is_given_one()
    {
        using var temp = new TempDir();
        var app = new Project(temp, "app");
        var list = new FakeErrorList();
        var problems = new ProblemList(list, new FakeLog());

        await BuildAsync(problems, app, run =>
        {
            var placed = run.Add(Error("esbuild did not produce the expected output."));
            Assert.AreEqual(app.Config, placed.File);
            run.Add("bundle", app.Config, "out/a.js", false, [Warning("odd", "js/a.js", 2), Warning("no file at all")]);
        });

        CollectionAssert.AreEquivalent(
            new[]
            {
                $"{app.Config}: error WC2001: esbuild did not produce the expected output.",
                $"{app.File("js/a.js")}(2): warning WC1006: odd",
                $"{app.Config}: warning WC1006: no file at all",
            },
            list.Entries);
    }

    [TestMethod]
    public async Task A_project_that_left_the_solution_or_lost_its_config_is_forgotten()
    {
        using var temp = new TempDir();
        var app = new Project(temp, "sln/app");
        var nested = new Project(temp, "sln/app/wwwroot/lib");
        var removed = new Project(temp, "sln/removed");
        var elsewhere = new Project(temp, "elsewhere");
        var list = new FakeErrorList();
        var problems = new ProblemList(list, new FakeLog());
        foreach (var project in new[] { app, nested, removed, elsewhere })
        {
            await BuildAsync(problems, project, run => run.Add(Error("broken")));
        }

        await problems.KeepAsync([app.Directory, removed.Directory, elsewhere.Directory], default);

        Assert.HasCount(4, list.Entries);

        File.Delete(removed.Config);
        await problems.KeepAsync([app.Directory, removed.Directory], default);

        CollectionAssert.AreEquivalent(new[] { $"{app.Config}: error WC2001: broken", $"{nested.Config}: error WC2001: broken" }, list.Entries);

        await problems.KeepAsync([], default);

        Assert.IsEmpty(list.Entries);
    }

    [TestMethod]
    public async Task A_list_that_cannot_be_reached_is_said_once_and_told_again_later()
    {
        using var temp = new TempDir();
        var app = new Project(temp, "app");
        var list = new FakeErrorList { Broken = true };
        var log = new FakeLog();
        var problems = new ProblemList(list, log);

        await BuildAsync(problems, app, run => run.Add(Error("broken")));
        await BuildAsync(problems, app, run => run.Add(Error("broken")));

        Assert.AreEqual(1, log.Count("The Error List could not be updated: The Error List is not there."));
        Assert.IsEmpty(list.Entries);

        list.Broken = false;
        await BuildAsync(problems, app, run => run.Add(Error("broken")));

        Assert.HasCount(1, list.Entries);
    }
}

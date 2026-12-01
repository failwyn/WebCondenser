using System;
using System.IO;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using WebCondenser.Tests;

namespace WebCondenser.Vsix.Tests;

[TestClass]
public class OutputGuardTests
{
    private static string Bundles(params string[] outputs) =>
        "{ \"bundles\": [ " + string.Join(", ", Array.ConvertAll(outputs, o => "{ \"outputFileName\": \"" + o + "\", \"inputFiles\": [ \"js/one.js\" ], \"minify\": { \"enabled\": false } }")) + " ] }";

    // A solution folder with one project in it, which has the given bundle outputs.
    private static string NewProject(TempDir temp, params string[] outputs)
    {
        temp.Write("sln/app/js/one.js", "var one = 1;\n");
        temp.Write("sln/app/webcondenser.json", Bundles(outputs));
        return temp.File("sln/app");
    }

    private static OutputGuard NewGuard(TempDir temp, FakePrompt prompt, FakeLog log) =>
        new OutputGuard(prompt, new FakeSolution { Directory = temp.File("sln") }, log, temp.File("user/settings.json"));

    [TestMethod]
    public void A_file_is_inside_only_below_one_of_the_folders()
    {
        using var temp = new TempDir();
        string[] folders = { temp.File("sln/app"), temp.File("sln") };

        Assert.IsTrue(OutputGuard.IsInside(temp.File("sln/app/wwwroot/site.min.js"), folders));
        Assert.IsTrue(OutputGuard.IsInside(temp.File("sln/other/wwwroot/site.js"), folders));
        Assert.IsFalse(OutputGuard.IsInside(temp.File("sln/app/../../outside/x.cmd"), folders));
        Assert.IsFalse(OutputGuard.IsInside(temp.File("outside/x.cmd"), folders));
        Assert.IsFalse(OutputGuard.IsInside(temp.File("sln-other/x.js"), folders), "a folder whose name only starts the same");
        Assert.IsFalse(OutputGuard.IsInside(temp.File("sln"), folders), "the folder itself is not a file in it");
    }

    [TestMethod]
    public void A_link_below_an_allowed_folder_is_not_followed()
    {
        using var temp = new TempDir();
        Directory.CreateDirectory(temp.File("sln/app"));
        Directory.CreateDirectory(temp.File("outside"));
        string link = temp.File("sln/app/link");
        try
        {
            Directory.CreateSymbolicLink(link, temp.File("outside"));
        }
        catch (IOException)
        {
            Assert.Inconclusive("This account may not create symbolic links.");
        }

        try
        {
            Assert.IsFalse(OutputGuard.IsInside(Path.Combine(link, "x.cmd"), new[] { temp.File("sln/app") }));
            Assert.IsTrue(OutputGuard.IsInside(Path.Combine(link, "x.cmd"), new[] { link }), "approved by name, the folder is allowed");
        }
        finally
        {
            Directory.Delete(link);
        }
    }

    [TestMethod]
    public async Task Outputs_in_the_project_or_elsewhere_in_the_solution_need_no_question()
    {
        using var temp = new TempDir();
        string app = NewProject(temp, "wwwroot/js/all.js", "../other/wwwroot/js/all.js");
        var prompt = new FakePrompt();

        Func<string, bool> allowed = await NewGuard(temp, prompt, new FakeLog()).ForAsync(app, app, ask: true, default);

        Assert.IsEmpty(prompt.Asked);
        Assert.IsTrue(allowed(temp.File("sln/app/wwwroot/js/all.js")));
        Assert.IsTrue(allowed(temp.File("sln/other/wwwroot/js/all.js")));
        Assert.IsFalse(allowed(temp.File("elsewhere/all.js")));
    }

    [TestMethod]
    public async Task A_folder_outside_is_asked_about_once_and_a_no_lasts_for_the_session()
    {
        using var temp = new TempDir();
        string app = NewProject(temp, "../../outside/all.js", "../../outside/other.js", "wwwroot/all.js");
        var prompt = new FakePrompt { Answer = false };
        var log = new FakeLog();
        OutputGuard guard = NewGuard(temp, prompt, log);

        Func<string, bool> first = await guard.ForAsync(app, app, ask: true, default);
        Func<string, bool> second = await guard.ForAsync(app, app, ask: true, default);

        Assert.HasCount(1, prompt.Asked, "one question for the folder, however many files go there and however often it is built");
        StringAssert.Contains(prompt.Asked[0], temp.File("outside"));
        StringAssert.Contains(prompt.Asked[0], "app is set up to write files outside");
        Assert.IsFalse(first(temp.File("outside/all.js")));
        Assert.IsFalse(second(temp.File("outside/all.js")));
        Assert.IsTrue(first(temp.File("sln/app/wwwroot/all.js")));
        Assert.AreEqual(1, log.Count("not allowed to write to " + temp.File("outside")));
        Assert.IsFalse(temp.Exists("user/settings.json"));
    }

    [TestMethod]
    public async Task A_yes_is_kept_in_the_settings_file_and_is_not_asked_for_again()
    {
        using var temp = new TempDir();
        string app = NewProject(temp, "../../outside/all.js");
        temp.Write("user/settings.json", "{ \"offline\": true }");
        var prompt = new FakePrompt { Answer = true };
        var log = new FakeLog();

        Func<string, bool> allowed = await NewGuard(temp, prompt, log).ForAsync(app, app, ask: true, default);
        Func<string, bool> later = await NewGuard(temp, prompt, new FakeLog()).ForAsync(app, app, ask: true, default);

        Assert.HasCount(1, prompt.Asked, "a guard started afterwards reads the answer from the file");
        Assert.IsTrue(allowed(temp.File("outside/all.js")));
        Assert.IsTrue(later(temp.File("outside/all.js")));
        Assert.IsFalse(later(temp.File("outside-too/all.js")));
        UserSettings saved = UserSettings.Load(temp.File("user/settings.json"));
        CollectionAssert.AreEqual(new[] { temp.File("outside") }, saved.OutputFolders);
        Assert.IsTrue(saved.Offline, "what else the file held is kept");
        Assert.AreEqual(1, log.Count("kept in " + temp.File("user/settings.json")));
    }

    [TestMethod]
    public async Task A_clean_never_asks()
    {
        using var temp = new TempDir();
        string app = NewProject(temp, "../../outside/all.js");
        var prompt = new FakePrompt { Answer = true };

        Func<string, bool> allowed = await NewGuard(temp, prompt, new FakeLog()).ForAsync(app, app, ask: false, default);

        Assert.IsEmpty(prompt.Asked);
        Assert.IsFalse(allowed(temp.File("outside/all.js")));
    }

    [TestMethod]
    public async Task With_a_settings_file_that_cannot_be_read_a_yes_lasts_for_the_session()
    {
        using var temp = new TempDir();
        string app = NewProject(temp, "../../outside/all.js");
        temp.Write("user/settings.json", "{ this is not JSON");
        var prompt = new FakePrompt { Answer = true };
        var log = new FakeLog();
        OutputGuard guard = NewGuard(temp, prompt, log);

        Func<string, bool> allowed = await guard.ForAsync(app, app, ask: true, default);
        await guard.ForAsync(app, app, ask: true, default);

        Assert.HasCount(1, prompt.Asked);
        Assert.IsTrue(allowed(temp.File("outside/all.js")));
        Assert.AreEqual("{ this is not JSON", temp.Read("user/settings.json"));
        Assert.AreEqual(1, log.Count("until Visual Studio closes"));
    }
}

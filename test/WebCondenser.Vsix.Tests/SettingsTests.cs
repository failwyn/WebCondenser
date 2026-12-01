using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using WebCondenser.Engines;
using WebCondenser.Tests;
using WebCondenser.Vsix.Settings;

namespace WebCondenser.Vsix.Tests;

[TestClass]
public class SettingsTests
{
    [TestMethod]
    public void The_users_settings_are_saved_and_the_approved_folders_are_kept()
    {
        using var temp = new TempDir();
        string file = temp.File("user/settings.json");
        var existing = new UserSettings();
        existing.OutputFolders.Add(@"D:\Sites\shared");
        existing.Save(file);
        var files = new SettingsFiles(file);

        string? problem = files.SaveUser(" https://mirror.example/npm ", @" D:\engines ", offline: true);

        Assert.IsNull(problem);
        UserSettings saved = files.LoadUser();
        Assert.AreEqual("https://mirror.example/npm", saved.MirrorUrl);
        Assert.AreEqual(@"D:\engines", saved.CacheDirectory);
        Assert.IsTrue(saved.Offline);
        CollectionAssert.AreEqual(new[] { @"D:\Sites\shared" }, saved.OutputFolders);
    }

    [TestMethod]
    [DataRow("ftp://mirror.example", "", "the package source must be an http or https address.")]
    [DataRow("", @"engines\here", "the engine cache folder must be a full path.")]
    public void What_cannot_be_used_is_refused_and_nothing_is_written(string mirror, string cache, string expected)
    {
        using var temp = new TempDir();
        var files = new SettingsFiles(temp.File("user/settings.json"));

        Assert.AreEqual(expected, files.SaveUser(mirror, cache, offline: false));
        Assert.IsFalse(temp.Exists("user/settings.json"));
    }

    [TestMethod]
    public void A_cache_folder_may_name_an_environment_variable()
    {
        using var temp = new TempDir();
        var files = new SettingsFiles(temp.File("user/settings.json"));

        Assert.IsNull(files.SaveUser(string.Empty, @"%LOCALAPPDATA%\WebCondenser\tools", offline: false));
        Assert.AreEqual(@"%LOCALAPPDATA%\WebCondenser\tools", files.LoadUser().CacheDirectory);
    }

    [TestMethod]
    public void An_engines_versions_are_listed_newest_first_with_the_cached_ones_marked()
    {
        var choice = new EngineChoice(EngineKind.Esbuild, "esbuild", "hint", _ => System.Threading.Tasks.Task.CompletedTask);
        string standard = EngineResolver.DefaultVersion(EngineKind.Esbuild);

        choice.Show(new[] { "0.25.0", "0.30.1", "0.27.2" }, new[] { "0.27.2" }, "0.27.2");

        CollectionAssert.AreEqual(
            new[] { $"Default ({standard})", "0.30.1", standard, "0.27.2 (cached)", "0.25.0" },
            choice.Versions.Select(v => v.Label).ToArray());
        Assert.AreEqual("0.27.2", choice.Chosen);
        Assert.IsTrue(choice.CanRemove);

        choice.Mark(new string[0]);

        Assert.AreEqual("0.27.2", choice.Chosen, "marking again leaves the selection alone");
        Assert.IsFalse(choice.CanRemove);
        Assert.IsFalse(choice.Versions.Any(v => v.Label.Contains("cached")));

        choice.Show(new string[0], new string[0], null);

        Assert.IsNull(choice.Chosen, "nothing pinned selects the default entry");
        Assert.AreEqual(0, choice.Selected);
    }
}

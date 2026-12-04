using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using WebCondenser.Engines;

namespace WebCondenser.Tests;

[TestClass]
public class SettingsTests
{
    private const string Existing = "{\n  // pinned for the team\n  \"engines\": {\n    \"esbuild\": \"0.28.2\", // do not float\n    \"sass\": \"1.104.1\"\n  },\n  \"bundles\": [\n    // JS\n    { \"outputFileName\": \"out/a.min.js\", \"inputFiles\": [ \"a.js\" ] }\n  ]\n}\n";

    private static string Rid => System.Runtime.InteropServices.RuntimeInformation.OSArchitecture == System.Runtime.InteropServices.Architecture.Arm64
        ? "win-arm64"
        : "win-x64";

    private static ProjectFileEdit Save(TempDir temp, string? esbuild, string? sass, string? target) =>
        ProjectSettingsEditor.Save(temp.Path, new ProjectSettingsValues { EsbuildVersion = esbuild, SassVersion = sass, Target = target });

    [TestMethod]
    public void A_missing_user_settings_file_gives_the_defaults()
    {
        using var temp = new TempDir();

        var settings = UserSettings.Load(temp.File("settings.json"));

        Assert.IsFalse(settings.HasErrors);
        Assert.IsNull(settings.MirrorUrl);
        Assert.IsNull(settings.CacheDirectory);
        Assert.IsFalse(settings.Offline);
    }

    [TestMethod]
    public void User_settings_are_saved_and_read_back()
    {
        using var temp = new TempDir();
        var file = temp.File("nested/settings.json");

        new UserSettings { MirrorUrl = " https://mirror.example/npm ", CacheDirectory = @"D:\engines", Offline = true }.Save(file);
        var read = UserSettings.Load(file);

        Assert.IsFalse(read.HasErrors);
        Assert.AreEqual("https://mirror.example/npm", read.MirrorUrl);
        Assert.AreEqual(@"D:\engines", read.CacheDirectory);
        Assert.IsTrue(read.Offline);

        new UserSettings().Save(file);
        Assert.AreEqual("{" + Environment.NewLine + "}" + Environment.NewLine, File.ReadAllText(file));
        Assert.IsNull(UserSettings.Load(file).MirrorUrl);
    }

    [TestMethod]
    public void Approved_output_folders_are_saved_and_read_back()
    {
        using var temp = new TempDir();
        var file = temp.File("settings.json");
        var settings = new UserSettings { Offline = true };
        settings.OutputFolders.Add(@"D:\Sites\shared\wwwroot");
        settings.OutputFolders.Add(@"E:\out ""quoted""");

        settings.Save(file);
        var read = UserSettings.Load(file);

        Assert.IsFalse(read.HasErrors);
        Assert.IsTrue(read.Offline);
        CollectionAssert.AreEqual(new[] { @"D:\Sites\shared\wwwroot", @"E:\out ""quoted""" }, read.OutputFolders);
        Assert.IsEmpty(UserSettings.Load(temp.File("missing.json")).OutputFolders);
    }

    [TestMethod]
    [DataRow("{")]
    [DataRow("[]")]
    [DataRow("{ \"offline\": \"yes\" }")]
    [DataRow("{ \"engineMirror\": \"ftp://mirror.example\" }")]
    [DataRow("{ \"engineCache\": 5 }")]
    [DataRow("{ \"outputFolders\": \"D:\\\\out\" }")]
    [DataRow("{ \"outputFolders\": [ 5 ] }")]
    public async Task A_broken_user_settings_file_is_an_error_and_stops_engine_resolution(string content)
    {
        using var temp = new TempDir();
        var file = temp.Write("settings.json", content);

        var settings = UserSettings.Load(file);
        var options = EngineResolverOptions.From(_ => null, settings);
        options.CacheDirectory = temp.File("cache");

        Assert.IsTrue(settings.HasErrors);
        Assert.AreEqual(DiagnosticCodes.SettingsInvalid, settings.Diagnostics[0].Code);
        Assert.AreEqual(file, settings.Diagnostics[0].File);
        Assert.IsNull(settings.MirrorUrl);
        var error = await Assert.ThrowsExactlyAsync<EngineResolutionException>(
            () => new EngineResolver(options).ResolveAsync(EngineKind.Esbuild));
        StringAssert.StartsWith(error.Message, file + ": ");
    }

    [TestMethod]
    public void Environment_variables_win_over_the_user_settings_file()
    {
        var user = new UserSettings { MirrorUrl = "https://file.example/npm", CacheDirectory = @"%TEMP%\wc-engines" };
        var variables = new Dictionary<string, string>
        {
            [EngineResolverOptions.CacheVariable] = @"D:\from-variable",
            [EngineResolverOptions.MirrorVariable] = "https://variable.example/npm",
        };

        var fromFile = EngineResolverOptions.From(_ => null, user);
        var fromVariables = EngineResolverOptions.From(name => variables.TryGetValue(name, out var value) ? value : null, user);
        var offline = EngineResolverOptions.From(_ => null, new UserSettings { Offline = true });

        Assert.AreEqual("https://file.example/npm", fromFile.MirrorUrl);
        Assert.AreEqual(Path.Combine(Environment.GetEnvironmentVariable("TEMP")!, "wc-engines"), fromFile.CacheDirectory);
        Assert.IsTrue(fromFile.AllowDownload);
        Assert.IsNull(fromFile.ConfirmDownload, "the file cannot approve an unlisted version");

        Assert.AreEqual("https://variable.example/npm", fromVariables.MirrorUrl);
        Assert.AreEqual(@"D:\from-variable", fromVariables.CacheDirectory);
        Assert.IsFalse(offline.AllowDownload);
    }

    [TestMethod]
    public void Versions_sort_by_number_with_a_pre_release_after_its_release()
    {
        var sorted = EngineManifest.NewestFirst(["1.2.3", "1.10.0-rc.1", "1.9.9", "1.10.0", "1.2.3", "0.28.2"]);

        CollectionAssert.AreEqual(new[] { "1.10.0", "1.10.0-rc.1", "1.9.9", "1.2.3", "0.28.2" }, sorted);
    }

    [TestMethod]
    public void Local_versions_are_the_default_the_known_and_the_cached()
    {
        using var temp = new TempDir();
        temp.Write($"cache/esbuild/0.30.1/{Rid}/esbuild.exe", "x");
        temp.Write($"cache/esbuild/0.9.0/{Rid}/esbuild.exe", "x");
        temp.Write($"cache/esbuild/not-a-version/{Rid}/esbuild.exe", "x");
        temp.Write($"cache/esbuild/0.31.0/{Rid}/readme.txt", "incomplete");
        var resolver = new EngineResolver(new EngineResolverOptions { CacheDirectory = temp.File("cache") });

        CollectionAssert.AreEqual(new[] { "0.30.1", "0.28.2", "0.9.0" }, resolver.GetLocalVersions(EngineKind.Esbuild).ToArray());
        CollectionAssert.AreEqual(new[] { "1.108.2", "1.104.1" }, resolver.GetLocalVersions(EngineKind.Sass).ToArray());
    }

    [TestMethod]
    public async Task Published_versions_come_from_the_mirror_first_and_npm_after()
    {
        using var temp = new TempDir();
        var packument = Encoding.UTF8.GetBytes("{ \"name\": \"x\", \"versions\": { \"0.9.0\": {}, \"0.28.2\": {}, \"0.10.0\": {}, \"0.29.0-beta.1\": {}, \"1.0.0\": {}, \"junk\": {} } }");
        var asked = new List<Uri>();
        var mirror = new FakeHttpHandler(uri =>
        {
            asked.Add(uri);
            return FakeHttpHandler.Bytes(packument);
        });
        var npmOnly = new FakeHttpHandler(uri => uri.Host == "registry.npmjs.org" ? FakeHttpHandler.Bytes(packument) : FakeHttpHandler.NotFound());

        var fromMirror = await new EngineResolver(
            new EngineResolverOptions { CacheDirectory = temp.File("cache"), MirrorUrl = "https://mirror.example/npm/", HttpHandler = mirror })
            .GetPublishedVersionsAsync(EngineKind.Esbuild);
        var fromNpm = await new EngineResolver(
            new EngineResolverOptions { CacheDirectory = temp.File("cache"), MirrorUrl = "https://mirror.example/npm/", HttpHandler = npmOnly })
            .GetPublishedVersionsAsync(EngineKind.Esbuild);

        string[] expected = ["1.0.0", "0.28.2", "0.10.0", "0.9.0"];
        CollectionAssert.AreEqual(expected, fromMirror.ToArray());
        Assert.AreEqual("https://mirror.example/npm/" + EngineInfo.Of(EngineKind.Esbuild).PackageName(Rid).Replace("/", "%2F"), asked.Single().AbsoluteUri);
        CollectionAssert.AreEqual(expected, fromNpm.ToArray());
        Assert.AreEqual(2, npmOnly.Requests);
    }

    [TestMethod]
    public async Task Published_versions_are_not_looked_up_when_downloads_are_off()
    {
        using var temp = new TempDir();
        var handler = new FakeHttpHandler(_ => FakeHttpHandler.NotFound());
        var resolver = new EngineResolver(new EngineResolverOptions { CacheDirectory = temp.File("cache"), AllowDownload = false, HttpHandler = handler });

        await Assert.ThrowsExactlyAsync<EngineResolutionException>(() => resolver.GetPublishedVersionsAsync(EngineKind.Sass));

        Assert.AreEqual(0, handler.Requests);
    }

    [TestMethod]
    public void Pins_and_target_are_written_into_a_new_file()
    {
        using var temp = new TempDir();
        var nl = Environment.NewLine;

        var edit = Save(temp, " 0.28.1 ", null, "es2020");

        Assert.IsTrue(edit.Success);
        Assert.IsTrue(edit.Changed);
        Assert.AreEqual(temp.File("webcondenser.json"), edit.File);
        Assert.AreEqual("{" + nl + "  \"engines\": { \"esbuild\": \"0.28.1\" }," + nl + "  \"target\": \"es2020\"" + nl + "}" + nl, temp.Read("webcondenser.json"));

        var read = ProjectSettingsEditor.Read(ProjectSettings.Load(temp.Path));
        Assert.AreEqual("0.28.1", read.EsbuildVersion);
        Assert.IsNull(read.SassVersion);
        Assert.AreEqual("es2020", read.Target);
    }

    [TestMethod]
    public void The_lightning_css_pin_and_the_css_minifier_are_saved_and_cleared_too()
    {
        using var temp = new TempDir();
        var nl = Environment.NewLine;

        var set = ProjectSettingsEditor.Save(temp.Path, new ProjectSettingsValues { EsbuildVersion = "0.28.2", LightningCssVersion = "1.33.0", CssMinifier = "lightningcss" });

        Assert.IsTrue(set.Changed, string.Join(nl, set.Diagnostics.Select(d => d.ToString())));
        Assert.AreEqual(
            "{" + nl + "  \"engines\": { \"esbuild\": \"0.28.2\", \"lightningcss\": \"1.33.0\" }," + nl + "  \"cssMinifier\": \"lightningcss\"" + nl + "}" + nl,
            temp.Read("webcondenser.json"));
        var read = ProjectSettingsEditor.Read(ProjectSettings.Load(temp.Path));
        Assert.AreEqual("1.33.0", read.LightningCssVersion);
        Assert.AreEqual("lightningcss", read.CssMinifier);

        Assert.IsTrue(ProjectSettingsEditor.Save(temp.Path, new ProjectSettingsValues { EsbuildVersion = "0.28.2" }).Changed);
        Assert.AreEqual("{" + nl + "  \"engines\": { \"esbuild\": \"0.28.2\" }" + nl + "}" + nl, temp.Read("webcondenser.json"));

        var refused = ProjectSettingsEditor.Save(temp.Path, new ProjectSettingsValues { EsbuildVersion = "0.28.2", CssMinifier = "sass" });
        Assert.IsFalse(refused.Success);
        Assert.IsFalse(refused.Changed);
    }

    [TestMethod]
    public void Saving_nothing_creates_no_file_and_saving_the_same_changes_nothing()
    {
        using var temp = new TempDir();

        var nothing = Save(temp, null, " ", null);
        Assert.IsTrue(nothing.Success);
        Assert.IsFalse(nothing.Changed);
        Assert.IsFalse(temp.Exists("webcondenser.json"));

        var file = temp.Write("webcondenser.json", Existing);
        var written = File.GetLastWriteTimeUtc(file);
        var same = Save(temp, "0.28.2", "1.104.1", null);

        Assert.IsTrue(same.Success);
        Assert.IsFalse(same.Changed);
        Assert.AreEqual(written, File.GetLastWriteTimeUtc(file));
    }

    [TestMethod]
    public void Pins_are_changed_and_removed_in_place_and_the_rest_is_left_as_written()
    {
        using var temp = new TempDir();
        temp.Write("webcondenser.json", Existing);

        Assert.IsTrue(Save(temp, "0.28.1", "1.104.1", null).Changed);
        Assert.AreEqual(Existing.Replace("0.28.2", "0.28.1"), temp.Read("webcondenser.json"));

        Assert.IsTrue(Save(temp, null, "1.104.1", null).Changed);
        Assert.AreEqual(
            Existing.Replace("    \"esbuild\": \"0.28.2\", // do not float\n", "    // do not float\n"),
            temp.Read("webcondenser.json"));

        Assert.IsTrue(Save(temp, null, null, null).Changed);
        var text = temp.Read("webcondenser.json");
        Assert.AreEqual("{\n  // pinned for the team\n  \"bundles\": [\n    // JS\n    { \"outputFileName\": \"out/a.min.js\", \"inputFiles\": [ \"a.js\" ] }\n  ]\n}\n", text);

        var bundles = BundleConfig.LoadProject(temp.Path);
        Assert.IsEmpty(bundles.AllDiagnostics.ToList());
        Assert.HasCount(1, bundles.Bundles);
    }

    [TestMethod]
    public void A_pin_is_added_to_engines_that_are_already_there()
    {
        using var temp = new TempDir();
        temp.Write("webcondenser.json", "{\r\n  \"engines\": {\r\n    \"esbuild\": \"0.28.2\"\r\n  }\r\n}\r\n");

        Assert.IsTrue(Save(temp, "0.28.2", "1.104.1", "es2019").Changed);

        Assert.AreEqual(
            "{\r\n  \"target\": \"es2019\",\r\n  \"engines\": {\r\n    \"esbuild\": \"0.28.2\",\r\n    \"sass\": \"1.104.1\"\r\n  }\r\n}\r\n",
            temp.Read("webcondenser.json"));
    }

    [TestMethod]
    [DataRow("{}", "{ \"engines\": { \"sass\": \"1.104.1\" }, \"target\": \"es2019\" }", "{  }")]
    [DataRow("{ \"bundles\": [] }", "{ \"engines\": { \"sass\": \"1.104.1\" }, \"target\": \"es2019\", \"bundles\": [] }", "{ \"bundles\": [] }")]
    [DataRow("{ \"engines\": null, \"target\": \"es5\" }", "{ \"engines\": { \"sass\": \"1.104.1\" }, \"target\": \"es2019\" }", "{  }")]
    [DataRow("{ \"Engines\": { 'esbuild': \"0.28.2\", }, }", "{ \"target\": \"es2019\", \"Engines\": { 'esbuild': \"0.28.2\", \"sass\": \"1.104.1\" }, }", "{ \"Engines\": { 'esbuild': \"0.28.2\" }, }")]
    public void Settings_are_edited_in_files_written_on_one_line(string existing, string afterSet, string afterClear)
    {
        using var temp = new TempDir();
        temp.Write("webcondenser.json", existing);
        var esbuild = existing.Contains("esbuild") ? "0.28.2" : null;

        var set = Save(temp, esbuild, "1.104.1", "es2019");
        Assert.IsTrue(set.Success, string.Join(Environment.NewLine, set.Diagnostics.Select(d => d.ToString())));
        Assert.AreEqual(afterSet, temp.Read("webcondenser.json"));

        var clear = Save(temp, esbuild, null, null);
        Assert.IsTrue(clear.Success, string.Join(Environment.NewLine, clear.Diagnostics.Select(d => d.ToString())));
        Assert.AreEqual(afterClear, temp.Read("webcondenser.json"));
        Assert.IsFalse(ProjectSettings.Load(temp.Path).HasErrors);
    }

    [TestMethod]
    [DataRow("latest", null, null)]
    [DataRow(null, "^1.104.0", null)]
    [DataRow(null, null, "not a target!")]
    public void Values_of_the_wrong_shape_are_refused(string? esbuild, string? sass, string? target)
    {
        using var temp = new TempDir();

        var edit = Save(temp, esbuild, sass, target);

        Assert.IsFalse(edit.Success);
        Assert.IsFalse(edit.Changed);
        Assert.AreEqual(DiagnosticCodes.SettingsInvalid, edit.Diagnostics.Single().Code);
        Assert.IsFalse(temp.Exists("webcondenser.json"));
    }

    [TestMethod]
    public void A_starter_file_is_created_and_reads_as_an_empty_project()
    {
        using var temp = new TempDir();

        var created = ProjectConfigEditor.Create(temp.Path);
        var again = ProjectConfigEditor.Create(temp.Path);

        Assert.IsTrue(created.Success);
        Assert.IsTrue(created.Changed);
        Assert.AreEqual(temp.File("webcondenser.json"), created.File);
        var settings = ProjectSettings.Load(temp.Path);
        Assert.IsEmpty(settings.Diagnostics);
        Assert.IsTrue(settings.DefinesBundles);
        Assert.IsTrue(settings.DefinesCompile);
        Assert.IsEmpty(BundleConfig.LoadProject(temp.Path).Bundles);
        Assert.IsEmpty(CompileConfig.LoadProject(temp.Path).Entries);
        StringAssert.Contains(temp.Read("webcondenser.json"), "// { \"inputFile\": \"Styles/site.scss\"");

        Assert.IsTrue(again.Success);
        Assert.IsFalse(again.Changed);
        Assert.AreEqual(DiagnosticCodes.AlreadyPresent, again.Diagnostics.Single().Code);
        Assert.AreEqual(DiagnosticSeverity.Info, again.Diagnostics.Single().Severity);
    }

    [TestMethod]
    public void A_starter_file_is_refused_where_the_old_files_are_in_use()
    {
        using var temp = new TempDir();
        temp.Write("bundleconfig.json", "[]");

        var edit = ProjectConfigEditor.Create(temp.Path);

        Assert.IsFalse(edit.Success);
        Assert.AreEqual(DiagnosticCodes.ImportInstead, edit.Diagnostics.Single().Code);
        StringAssert.Contains(edit.Diagnostics.Single().Message, "bundleconfig.json");
        Assert.IsFalse(temp.Exists("webcondenser.json"));
    }

    [TestMethod]
    public void Pins_can_be_saved_into_a_starter_file_and_entries_added_after()
    {
        using var temp = new TempDir();
        temp.Write("Styles/site.scss", ".a { color: red; }");
        temp.Write("Styles/other.sass", ".b\n  color: blue\n");
        ProjectConfigEditor.Create(temp.Path);

        Assert.IsTrue(Save(temp, "0.28.2", null, "es2020").Changed);
        var first = ProjectConfigEditor.AddCompileEntry(temp.Path, temp.File("Styles/site.scss"));
        var second = ProjectConfigEditor.AddCompileEntry(temp.Path, @"Styles\other.sass", "wwwroot/css/other.css");
        var repeat = ProjectConfigEditor.AddCompileEntry(temp.Path, "styles/SITE.scss");

        Assert.IsTrue(first.Changed && second.Changed, string.Join(Environment.NewLine, first.Diagnostics.Concat(second.Diagnostics).Select(d => d.ToString())));
        var nl = Environment.NewLine;
        StringAssert.StartsWith(temp.Read("webcondenser.json"), "{" + nl + "  \"engines\": { \"esbuild\": \"0.28.2\" }," + nl + "  \"target\": \"es2020\"," + nl + "  // Sass files to compile, each to one stylesheet." + nl + "  \"compile\": [" + nl + "    // { \"inputFile\": \"Styles/site.scss\", \"outputFile\": \"wwwroot/css/site.css\" }" + nl + "    { \"inputFile\": \"Styles/site.scss\", \"outputFile\": \"Styles/site.css\" }," + nl + "    { \"inputFile\": \"Styles/other.sass\", \"outputFile\": \"wwwroot/css/other.css\" }" + nl + "  ]," + nl);

        var compile = CompileConfig.LoadProject(temp.Path);
        Assert.IsEmpty(compile.AllDiagnostics.ToList());
        CollectionAssert.AreEqual(new[] { "Styles/site.css", "wwwroot/css/other.css" }, compile.Entries.Select(e => e.OutputFile).ToArray());
        Assert.IsFalse(repeat.Changed);
        Assert.AreEqual(DiagnosticCodes.AlreadyPresent, repeat.Diagnostics.Single().Code);
        Assert.IsEmpty(BundleConfig.LoadProject(temp.Path).Bundles);
    }

    [TestMethod]
    public void A_compile_entry_goes_into_the_file_that_holds_the_list()
    {
        using var legacy = new TempDir();
        legacy.Write("a.scss", ".a { color: red; }");
        legacy.Write("compilerconfig.json", "[\r\n  {\r\n    \"inputFile\": \"b.scss\",\r\n    \"outputFile\": \"b.css\"\r\n  }\r\n]");
        legacy.Write("webcondenser.json", "{ \"engines\": { \"sass\": \"1.104.1\" } }");

        var inLegacy = ProjectConfigEditor.AddCompileEntry(legacy.Path, "a.scss");

        Assert.IsTrue(inLegacy.Changed);
        Assert.AreEqual(legacy.File("compilerconfig.json"), inLegacy.File);
        Assert.AreEqual(
            "[\r\n  {\r\n    \"inputFile\": \"b.scss\",\r\n    \"outputFile\": \"b.css\"\r\n  },\r\n  { \"inputFile\": \"a.scss\", \"outputFile\": \"a.css\" }\r\n]",
            legacy.Read("compilerconfig.json"));
        Assert.AreEqual("{ \"engines\": { \"sass\": \"1.104.1\" } }", legacy.Read("webcondenser.json"));

        using var bundlesOnly = new TempDir();
        bundlesOnly.Write("a.scss", ".a { color: red; }");
        bundlesOnly.Write("bundleconfig.json", "[ { \"outputFileName\": \"out/a.min.js\", \"inputFiles\": [ \"a.js\" ] } ]");

        var created = ProjectConfigEditor.AddCompileEntry(bundlesOnly.Path, "a.scss");

        Assert.IsTrue(created.Changed);
        var nl = Environment.NewLine;
        Assert.AreEqual("{" + nl + "  \"compile\": [" + nl + "    { \"inputFile\": \"a.scss\", \"outputFile\": \"a.css\" }" + nl + "  ]" + nl + "}" + nl, bundlesOnly.Read("webcondenser.json"));
        Assert.HasCount(1, BundleConfig.LoadProject(bundlesOnly.Path).Bundles, "the old bundle list is still used");

        using var pinsOnly = new TempDir();
        pinsOnly.Write("a.scss", ".a { color: red; }");
        pinsOnly.Write("webcondenser.json", "{\n  \"target\": \"es2020\"\n}\n");

        Assert.IsTrue(ProjectConfigEditor.AddCompileEntry(pinsOnly.Path, "a.scss").Changed);
        Assert.AreEqual("{\n  \"target\": \"es2020\",\n  \"compile\": [\n    { \"inputFile\": \"a.scss\", \"outputFile\": \"a.css\" }\n  ]\n}\n", pinsOnly.Read("webcondenser.json"));
    }

    [TestMethod]
    public void A_script_is_added_with_its_output_beside_it()
    {
        using var temp = new TempDir();
        temp.Write("Scripts/app.jsx", "const el = <p />;");
        temp.Write("Scripts/_old.es6", "let a = 1;");

        var first = ProjectConfigEditor.AddCompileEntry(temp.Path, "Scripts/app.jsx");
        var second = ProjectConfigEditor.AddCompileEntry(temp.Path, "Scripts/_old.es6", "wwwroot/js/old.js");

        Assert.IsTrue(first.Changed && second.Changed, string.Join(Environment.NewLine, first.Diagnostics.Concat(second.Diagnostics).Select(d => d.ToString())));
        var entries = CompileConfig.LoadProject(temp.Path).Entries;
        CollectionAssert.AreEqual(new[] { "Scripts/app.js", "wwwroot/js/old.js" }, entries.Select(e => e.OutputFile).ToArray());
        Assert.IsTrue(entries.All(e => e.IsScript));
    }

    [TestMethod]
    [DataRow("_colors.scss")]
    [DataRow("site.less")]
    [DataRow("plain.js")]
    [DataRow("missing.scss")]
    [DataRow(@"..\outside.scss")]
    public void A_file_that_cannot_be_compiled_is_not_added(string input)
    {
        using var temp = new TempDir();
        temp.Write("project/_colors.scss", "$c: red;");
        temp.Write("project/site.less", ".a { }");
        temp.Write("project/plain.js", "var a = 1;");
        temp.Write("outside.scss", ".a { }");

        var edit = ProjectConfigEditor.AddCompileEntry(temp.File("project"), input);

        Assert.IsFalse(edit.Success);
        Assert.AreEqual(DiagnosticCodes.CompileEntryInvalid, edit.Diagnostics.Single().Code);
        Assert.IsFalse(temp.Exists("project/webcondenser.json"));
    }

    [TestMethod]
    public void A_broken_file_is_reported_and_not_touched()
    {
        using var temp = new TempDir();
        temp.Write("webcondenser.json", "{ \"engines\": ");

        var edit = Save(temp, "0.28.2", null, null);

        Assert.IsFalse(edit.Success);
        Assert.AreEqual("{ \"engines\": ", temp.Read("webcondenser.json"));
    }
}

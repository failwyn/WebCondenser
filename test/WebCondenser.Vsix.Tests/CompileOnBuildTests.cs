using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using WebCondenser.Tests;

namespace WebCondenser.Vsix.Tests;

[TestClass]
public class CompileOnBuildTests
{
    private const string Plain = "<Project Sdk=\"Microsoft.NET.Sdk.Web\">\r\n\r\n  <PropertyGroup>\r\n    <TargetFramework>net10.0</TargetFramework>\r\n  </PropertyGroup>\r\n\r\n</Project>\r\n";
    private const string Classic = "<?xml version=\"1.0\" encoding=\"utf-8\"?>\r\n<Project ToolsVersion=\"15.0\" xmlns=\"http://schemas.microsoft.com/developer/msbuild/2003\">\r\n  <ItemGroup>\r\n    <Content Include=\"packages.config\" />\r\n  </ItemGroup>\r\n</Project>\r\n";
    private const string Installed = "<?xml version=\"1.0\" encoding=\"utf-8\"?>\r\n<packages>\r\n  <package id=\"WebCondenser.Build\" version=\"0.1.0\" targetFramework=\"net48\" developmentDependency=\"true\" />\r\n</packages>\r\n";
    private const string NoPackages = "<?xml version=\"1.0\" encoding=\"utf-8\"?>\r\n<packages>\r\n</packages>\r\n";
    private const string NotFound = "NU1101: Unable to find package WebCondenser.Build. No packages exist with this id in source(s): nuget.org";

    private sealed class Parts
    {
        public Parts()
        {
            Switch = new CompileOnBuildSwitch(Packages, Prompt, Log) { LoadDelay = TimeSpan.Zero };
        }

        public FakePrompt Prompt { get; } = new FakePrompt();

        public FakeLog Log { get; } = new FakeLog();

        public FakePackages Packages { get; } = new FakePackages();

        public CompileOnBuildSwitch Switch { get; }
    }

    private static string ConfigOf(string project) => Path.Combine(Path.GetDirectoryName(project)!, "packages.config");

    [TestMethod]
    public async Task Turning_it_on_adds_the_package_and_turning_it_off_takes_it_out()
    {
        using var temp = new TempDir();
        var project = temp.Write("App/App.csproj", Plain);
        var parts = new Parts();

        await parts.Switch.SetAsync(project, on: true, default);

        Assert.AreEqual(BuildPackage.Version, ProjectPackageEditor.FindReference(project, BuildPackage.Id));
        StringAssert.Contains(parts.Prompt.Told.Single(), $"Compile on Build is on for App: WebCondenser.Build {BuildPackage.Version} was added to App.csproj.");

        await parts.Switch.SetAsync(project, on: false, default);

        Assert.AreEqual(Plain, temp.Read("App/App.csproj"));
        StringAssert.Contains(parts.Prompt.Told.Last(), "Compile on Build is off for App: WebCondenser.Build was taken out of App.csproj.");
        Assert.IsFalse(parts.Prompt.Told.Any(t => t.Contains("has not loaded", StringComparison.Ordinal)));
        Assert.AreEqual(0, parts.Prompt.Asked.Count, "the entry and the project agreed, so there was nothing to ask");
        Assert.AreEqual(1, parts.Log.Count("[App] Compile on Build is on"));
        Assert.AreEqual(1, parts.Log.Count("[App] Compile on Build is off"));
        Assert.AreEqual(0, parts.Packages.Calls.Count);
    }

    [TestMethod]
    public async Task An_entry_that_is_out_of_date_asks_before_it_does_the_opposite()
    {
        using var temp = new TempDir();
        var project = temp.Write("App/App.csproj", Plain);
        ProjectPackageEditor.AddReference(project, BuildPackage.Id, "1.2.3");
        var withPackage = temp.Read("App/App.csproj");
        var parts = new Parts();

        await parts.Switch.SetAsync(project, on: true, default);

        StringAssert.Contains(parts.Prompt.Asked.Single(), "Compile on Build is already on for App: it references WebCondenser.Build 1.2.3.");
        StringAssert.EndsWith(parts.Prompt.Asked.Single(), "Turn it off?");
        Assert.AreEqual(withPackage, temp.Read("App/App.csproj"), "the answer was no");
        Assert.AreEqual(0, parts.Prompt.Told.Count);

        parts.Prompt.Answer = true;
        await parts.Switch.SetAsync(project, on: true, default);

        Assert.AreEqual(Plain, temp.Read("App/App.csproj"));
        StringAssert.Contains(parts.Prompt.Told.Single(), "Compile on Build is off for App");

        await parts.Switch.SetAsync(project, on: false, default);

        StringAssert.Contains(parts.Prompt.Asked.Last(), "Compile on Build is already off for App");
        StringAssert.EndsWith(parts.Prompt.Asked.Last(), "Turn it on?");
        Assert.AreEqual(BuildPackage.Version, ProjectPackageEditor.FindReference(project, BuildPackage.Id));
        Assert.AreEqual(3, parts.Prompt.Asked.Count);
    }

    [TestMethod]
    public async Task A_package_from_a_shared_file_is_not_taken_out_for_one_project()
    {
        using var temp = new TempDir();
        var project = temp.Write("App/App.csproj", Plain);
        var parts = new Parts();
        parts.Packages.FromElsewhere = "1.2.3";

        await parts.Switch.SetAsync(project, on: false, default);

        Assert.AreEqual(Plain, temp.Read("App/App.csproj"));
        StringAssert.Contains(parts.Prompt.Told.Single(), "App gets WebCondenser.Build from a file it shares with other projects, such as Directory.Build.props");
        Assert.AreEqual(0, parts.Prompt.Asked.Count);
        Assert.AreEqual(0, parts.Log.Count("Compile on Build is off"));
    }

    [TestMethod]
    public async Task A_change_Visual_Studio_has_not_loaded_is_said_and_a_shared_version_is_left()
    {
        using var temp = new TempDir();
        var central = "<Project>\n  <ItemGroup>\n    <PackageVersion Include=\"WebCondenser.Build\" Version=\"1.2.3\" />\n  </ItemGroup>\n</Project>\n";
        temp.Write("Directory.Packages.props", central);
        var project = temp.Write("App/App.csproj", Plain);
        var parts = new Parts();
        parts.Packages.ReadsFiles = false;

        await parts.Switch.SetAsync(project, on: true, default);

        StringAssert.Contains(parts.Prompt.Told.Single(), "was added to App.csproj, with its version in Directory.Packages.props.");
        StringAssert.EndsWith(parts.Prompt.Told.Single(), "Visual Studio has not loaded the change yet; reload the project if it asks.");

        parts.Packages.ReadsFiles = true;
        await parts.Switch.SetAsync(project, on: false, default);

        Assert.AreEqual(Plain, temp.Read("App/App.csproj"));
        Assert.AreEqual(central, temp.Read("Directory.Packages.props"));
        StringAssert.EndsWith(parts.Prompt.Told.Last(), "Directory.Packages.props was not changed.");
    }

    [TestMethod]
    public async Task A_package_that_cannot_be_restored_is_taken_out_again()
    {
        using var temp = new TempDir();
        var central = "<Project>\n  <ItemGroup>\n    <PackageVersion Include=\"Other\" Version=\"1.0.0\" />\n  </ItemGroup>\n</Project>\n";
        temp.Write("Directory.Packages.props", central);
        var project = temp.Write("App/App.csproj", Plain);
        var parts = new Parts();
        parts.Packages.Restore = FakePackages.Result(PackageRestoreState.Failed, NotFound);

        await parts.Switch.SetAsync(project, on: true, default);

        Assert.AreEqual(Plain, temp.Read("App/App.csproj"));
        Assert.AreEqual(central, temp.Read("Directory.Packages.props"));
        Assert.AreEqual(
            $"Compile on Build is still off for App: Visual Studio could not restore WebCondenser.Build {BuildPackage.Version} "
                + "(NU1101: Unable to find package WebCondenser.Build. No packages exist with this id in source(s): nuget.org), so it was taken out of App.csproj again.",
            parts.Prompt.Told.Single());
        Assert.AreEqual(1, parts.Log.Count($"[App] Compile on Build: WebCondenser.Build {BuildPackage.Version} could not be restored. NU1101"));
        Assert.AreEqual(0, parts.Log.Count("Compile on Build is on"));

        // The same restore result as the time before is not written again.
        parts.Packages.RestoreIsOld = true;
        await parts.Switch.SetAsync(project, on: true, default);

        Assert.AreEqual(Plain, temp.Read("App/App.csproj"));
        Assert.AreEqual(2, parts.Prompt.Told.Count(t => t.StartsWith("Compile on Build is still off for App", StringComparison.Ordinal)));
        Assert.AreEqual(0, parts.Prompt.Asked.Count);
    }

    [TestMethod]
    public async Task A_file_changed_since_only_loses_the_package()
    {
        using var temp = new TempDir();
        var project = temp.Write("App/App.csproj", Plain);
        var parts = new Parts();
        parts.Packages.Restore = FakePackages.Result(PackageRestoreState.Failed, NotFound);
        parts.Packages.BeforeRestore = p => File.WriteAllText(p, File.ReadAllText(p).Replace("net10.0", "net9.0", StringComparison.Ordinal));

        await parts.Switch.SetAsync(project, on: true, default);

        Assert.AreEqual(Plain.Replace("net10.0", "net9.0", StringComparison.Ordinal), temp.Read("App/App.csproj"));
        StringAssert.EndsWith(parts.Prompt.Told.Single(), "so it was taken out of App.csproj again.");
    }

    [TestMethod]
    public async Task A_package_not_restored_for_another_reason_is_left_in()
    {
        using var temp = new TempDir();
        var project = temp.Write("App/App.csproj", Plain);
        var parts = new Parts();
        parts.Packages.Restore = null;

        await parts.Switch.SetAsync(project, on: true, default);

        Assert.AreEqual(BuildPackage.Version, ProjectPackageEditor.FindReference(project, BuildPackage.Id));
        StringAssert.Contains(parts.Prompt.Told.Single(), $"WebCondenser.Build {BuildPackage.Version} was added to App.csproj, but Visual Studio has not restored it yet.");
        StringAssert.EndsWith(parts.Prompt.Told.Single(), "choose Enable Compile on Build again to take the reference out.");

        temp.Write("App/App.csproj", Plain);
        parts.Packages.Restore = FakePackages.Result(PackageRestoreState.Blocked, "NU1101: Unable to find package Other.");
        await parts.Switch.SetAsync(project, on: true, default);

        Assert.AreEqual(BuildPackage.Version, ProjectPackageEditor.FindReference(project, BuildPackage.Id));
        StringAssert.EndsWith(
            parts.Prompt.Told.Last(),
            "was added to App.csproj, but the packages of App could not be restored (NU1101: Unable to find package Other). Compile on Build is on once they can be.");
        Assert.AreEqual(0, parts.Log.Count("Compile on Build is on"));
    }

    [TestMethod]
    public async Task A_package_listed_and_not_restored_is_offered_to_be_taken_out()
    {
        using var temp = new TempDir();
        var project = temp.Write("App/App.csproj", Plain);
        ProjectPackageEditor.AddReference(project, BuildPackage.Id, "1.2.3");
        var parts = new Parts();
        parts.Packages.Restore = FakePackages.Result(PackageRestoreState.Failed, NotFound);

        await parts.Switch.SetAsync(project, on: true, default);

        Assert.AreEqual(
            "App references WebCondenser.Build 1.2.3, but the package has not been restored "
                + "(NU1101: Unable to find package WebCondenser.Build. No packages exist with this id in source(s): nuget.org), so Compile on Build is not on. Take the reference out?",
            parts.Prompt.Asked.Single());
        Assert.AreEqual("1.2.3", ProjectPackageEditor.FindReference(project, BuildPackage.Id), "the answer was no");

        // A restore from before the package was listed says nothing of it.
        parts.Packages.Restore = FakePackages.Result(PackageRestoreState.Unknown);
        parts.Prompt.Answer = true;
        await parts.Switch.SetAsync(project, on: true, default);

        Assert.AreEqual("App references WebCondenser.Build 1.2.3, but the package has not been restored, so Compile on Build is not on. Take the reference out?", parts.Prompt.Asked.Last());
        Assert.AreEqual(Plain, temp.Read("App/App.csproj"));
        StringAssert.Contains(parts.Prompt.Told.Single(), "Compile on Build is off for App");
    }

    [TestMethod]
    public async Task A_project_with_a_packages_file_is_left_to_Visual_Studio()
    {
        using var temp = new TempDir();
        var project = temp.Write("Old/Old.csproj", Classic);
        temp.Write("Old/packages.config", Installed);
        var parts = new Parts();
        parts.Packages.ReadsFiles = false;

        await parts.Switch.SetAsync(project, on: false, default);

        StringAssert.Contains(parts.Prompt.Told.Last(), "Compile on Build is on for Old: it references WebCondenser.Build 0.1.0.");
        StringAssert.EndsWith(parts.Prompt.Told.Last(), "uninstall WebCondenser.Build through Manage NuGet Packages to turn it off.");

        await parts.Switch.SetAsync(project, on: true, default);

        StringAssert.Contains(parts.Prompt.Told.Last(), "Compile on Build is already on for Old: it references WebCondenser.Build 0.1.0.");
        StringAssert.EndsWith(parts.Prompt.Told.Last(), "uninstall WebCondenser.Build through Manage NuGet Packages to turn it off.");
        Assert.AreEqual(Installed, temp.Read("Old/packages.config"));
        Assert.AreEqual(0, parts.Packages.Calls.Count, "nothing is asked of Visual Studio to take a package out");

        temp.Write("Old/packages.config", NoPackages);
        parts.Packages.OnInstall = p => File.WriteAllText(ConfigOf(p), Installed);
        await parts.Switch.SetAsync(project, on: true, default);

        StringAssert.Contains(parts.Prompt.Told.Last(), $"Compile on Build is on for Old: WebCondenser.Build {BuildPackage.Version} was installed.");
        Assert.AreEqual(Classic, temp.Read("Old/Old.csproj"), "the project file is Visual Studio's to change");
        CollectionAssert.AreEqual(new[] { $"install WebCondenser.Build {BuildPackage.Version}" }, parts.Packages.Calls);
        Assert.AreEqual(0, parts.Prompt.Asked.Count);
    }

    [TestMethod]
    public async Task An_install_Visual_Studio_refuses_names_the_way_to_do_it()
    {
        using var temp = new TempDir();
        var project = temp.Write("Old/Old.csproj", Classic);
        temp.Write("Old/packages.config", NoPackages);
        var parts = new Parts();
        parts.Packages.ReadsFiles = false;
        parts.Packages.OnInstall = _ => throw new NotSupportedException("'AddPackageReference' is not supported.");

        await parts.Switch.SetAsync(project, on: true, default);

        StringAssert.Contains(parts.Prompt.Told.Single(), "Visual Studio could not install WebCondenser.Build into Old from here ('AddPackageReference' is not supported).");
        StringAssert.EndsWith(parts.Prompt.Told.Single(), "through Manage NuGet Packages to turn Compile on Build on.");
        Assert.AreEqual(NoPackages, temp.Read("Old/packages.config"));
    }
}

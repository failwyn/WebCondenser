using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using WebCondenser.Internal;

namespace WebCondenser.Tests;

[TestClass]
public class PackageRestoreTests
{
    private const string Id = "WebCondenser.Build";
    private const string NoLogs = "";
    private const string NotFound =
        "{ \"code\": \"NU1101\", \"level\": \"Error\", \"message\": \"Unable to find package WebCondenser.Build. No packages exist with this id in source(s): nuget.org\", \"libraryId\": \"WebCondenser.Build\", \"targetGraphs\": [ \"net10.0\" ] }";

    // A result file as NuGet writes it, cut down to what is read.
    private static string Assets(TempDir temp, string project, string libraries, string dependencies, string logs) =>
        "{ \"version\": 3, \"targets\": { \"net10.0\": {} }, \"libraries\": { " + libraries + " }, "
            + "\"packageFolders\": { " + Json.Quote(temp.File("packages") + Path.DirectorySeparatorChar) + ": {} }, "
            + "\"project\": { \"version\": \"1.0.0\", \"restore\": { \"projectPath\": " + Json.Quote(project) + ", \"projectStyle\": \"PackageReference\" }, "
            + "\"frameworks\": { \"net10.0\": { \"targetAlias\": \"net10.0\", \"dependencies\": { " + dependencies + " } } } }, "
            + "\"logs\": [ " + logs + " ] }";

    private static string Asked(string id) => Json.Quote(id) + ": { \"suppressParent\": \"All\", \"target\": \"Package\", \"version\": \"[1.4.0, )\" }";

    private static string Library(string id) => Json.Quote(id + "/1.4.0") + ": { \"type\": \"package\", \"path\": " + Json.Quote(id.ToLowerInvariant() + "/1.4.0") + " }";

    [TestMethod]
    public void A_restored_package_is_read_with_its_version()
    {
        using var temp = new TempDir();
        var project = temp.Write("app/App.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\" />");
        temp.Write("packages/webcondenser.build/1.4.0/webcondenser.build.nuspec", "x");
        var assets = temp.Write("app/obj/project.assets.json", Assets(temp, project, Library("Other") + ", " + Library(Id), Asked("Other") + ", " + Asked(Id), NoLogs));

        var restore = PackageRestore.Read(project, "webcondenser.build");

        Assert.AreEqual(PackageRestoreState.Restored, restore.State);
        Assert.AreEqual("1.4.0", restore.Version);
        Assert.IsNull(restore.Problem);
        Assert.AreEqual(File.GetLastWriteTimeUtc(assets), restore.Written);
    }

    [TestMethod]
    public void An_error_for_the_package_is_a_failed_restore()
    {
        using var temp = new TempDir();
        var project = temp.Write("app/App.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\" />");
        var warning = "{ \"code\": \"NU1903\", \"level\": \"Warning\", \"message\": \"Package 'Other' 1.4.0 has a known high severity vulnerability\", \"libraryId\": \"Other\" }";
        temp.Write("app/obj/project.assets.json", Assets(temp, project, Library("Other"), Asked("Other") + ", " + Asked(Id), warning + ", " + NotFound));

        var restore = PackageRestore.Read(project, Id);

        Assert.AreEqual(PackageRestoreState.Failed, restore.State);
        Assert.AreEqual("NU1101: Unable to find package WebCondenser.Build. No packages exist with this id in source(s): nuget.org", restore.Problem);
        Assert.IsNull(restore.Version);
        Assert.IsNotNull(restore.Written);
    }

    [TestMethod]
    public void An_error_for_another_package_blocks_it()
    {
        using var temp = new TempDir();
        var project = temp.Write("app/App.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\" />");
        var other = "{ \"code\": \"NU1102\", \"level\": \"Error\", \"message\": \"Unable to find package Other with version (>= 9.0.0)\", \"libraryId\": \"Other\" }";
        temp.Write("app/obj/project.assets.json", Assets(temp, project, string.Empty, Asked("Other") + ", " + Asked(Id), other));

        var restore = PackageRestore.Read(project, Id);

        Assert.AreEqual(PackageRestoreState.Blocked, restore.State);
        Assert.AreEqual("NU1102: Unable to find package Other with version (>= 9.0.0)", restore.Problem);
    }

    [TestMethod]
    public void A_result_that_does_not_cover_the_package_says_nothing()
    {
        using var temp = new TempDir();
        var project = temp.Write("app/App.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\" />");

        var none = PackageRestore.Read(project, Id);

        Assert.AreEqual(PackageRestoreState.Unknown, none.State);
        Assert.IsNull(none.Written, "there is no result file");

        temp.Write("app/obj/project.assets.json", Assets(temp, project, Library("Other"), Asked("Other"), NotFound));
        var notAsked = PackageRestore.Read(project, Id);

        Assert.AreEqual(PackageRestoreState.Unknown, notAsked.State);
        Assert.IsNotNull(notAsked.Written, "the restore was run before the project listed the package");

        // Listed as restored, with its folder gone from the package cache.
        temp.Write("app/obj/project.assets.json", Assets(temp, project, Library(Id), Asked(Id), NoLogs));
        Assert.AreEqual(PackageRestoreState.Unknown, PackageRestore.Read(project, Id).State);

        temp.Write("app/obj/project.assets.json", Assets(temp, temp.File("app/Other.csproj"), string.Empty, Asked(Id), NotFound));
        var shared = PackageRestore.Read(project, Id);

        Assert.AreEqual(PackageRestoreState.Unknown, shared.State);
        Assert.IsNull(shared.Written, "the file is another project's");

        temp.Write("app/obj/project.assets.json", "{ \"version\": 3, \"libraries\": ");
        Assert.IsNull(PackageRestore.Read(project, Id).Written, "the file is half written");
    }
}

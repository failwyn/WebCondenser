using System.IO;
using System.Linq;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace WebCondenser.Tests;

[TestClass]
public class ProjectPackageTests
{
    private const string Id = "WebCondenser.Build";

    private static string Lines(params string[] lines) => string.Join("\r\n", lines) + "\r\n";

    [TestMethod]
    public void A_project_with_no_packages_gets_a_group_of_its_own()
    {
        using var temp = new TempDir();
        var project = temp.Write("App.csproj", Lines(
            "<Project Sdk=\"Microsoft.NET.Sdk.Web\">",
            "",
            "  <PropertyGroup>",
            "    <TargetFramework>net10.0</TargetFramework>",
            "  </PropertyGroup>",
            "",
            "</Project>"));

        var edit = ProjectPackageEditor.AddReference(project, Id, "1.2.3");

        Assert.IsTrue(edit.Changed);
        Assert.IsTrue(edit.Success);
        Assert.AreEqual(
            Lines(
                "<Project Sdk=\"Microsoft.NET.Sdk.Web\">",
                "",
                "  <PropertyGroup>",
                "    <TargetFramework>net10.0</TargetFramework>",
                "  </PropertyGroup>",
                "",
                "  <ItemGroup>",
                "    <PackageReference Include=\"WebCondenser.Build\" Version=\"1.2.3\" PrivateAssets=\"all\" />",
                "  </ItemGroup>",
                "",
                "</Project>"),
            temp.Read("App.csproj"));
        Assert.AreEqual("1.2.3", ProjectPackageEditor.FindReference(project, Id));
        Assert.IsTrue(ProjectPackageEditor.IsSdkStyle(project));
    }

    [TestMethod]
    public void It_joins_the_packages_a_project_already_has()
    {
        using var temp = new TempDir();
        var project = temp.Write("App.csproj",
            "<Project Sdk=\"Microsoft.NET.Sdk\">\n\t<ItemGroup Condition=\"'$(Configuration)' == 'Debug'\">\n\t\t<PackageReference Include=\"Debug.Only\" Version=\"1.0.0\" />\n\t</ItemGroup>\n"
            + "\t<ItemGroup>\n\t\t<PackageReference Include=\"First\" Version=\"1.0.0\" />\n\t\t<PackageReference Include=\"Second\" Version=\"2.0.0\">\n\t\t\t<PrivateAssets>all</PrivateAssets>\n\t\t</PackageReference>\n\t\t<ProjectReference Include=\"..\\Lib\\Lib.csproj\" />\n\t</ItemGroup>\n</Project>\n");

        var edit = ProjectPackageEditor.AddReference(project, Id, "1.2.3");

        Assert.IsTrue(edit.Changed);
        Assert.AreEqual(
            "<Project Sdk=\"Microsoft.NET.Sdk\">\n\t<ItemGroup Condition=\"'$(Configuration)' == 'Debug'\">\n\t\t<PackageReference Include=\"Debug.Only\" Version=\"1.0.0\" />\n\t</ItemGroup>\n"
            + "\t<ItemGroup>\n\t\t<PackageReference Include=\"First\" Version=\"1.0.0\" />\n\t\t<PackageReference Include=\"Second\" Version=\"2.0.0\">\n\t\t\t<PrivateAssets>all</PrivateAssets>\n\t\t</PackageReference>\n"
            + "\t\t<PackageReference Include=\"WebCondenser.Build\" Version=\"1.2.3\" PrivateAssets=\"all\" />\n\t\t<ProjectReference Include=\"..\\Lib\\Lib.csproj\" />\n\t</ItemGroup>\n</Project>\n",
            temp.Read("App.csproj"));
    }

    [TestMethod]
    public void A_group_with_a_condition_is_not_used()
    {
        using var temp = new TempDir();
        var project = temp.Write("App.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\">\n  <ItemGroup Condition=\"'$(OS)' == 'Windows_NT'\">\n    <PackageReference Include=\"Windows.Only\" Version=\"1.0.0\" />\n  </ItemGroup>\n</Project>\n");

        ProjectPackageEditor.AddReference(project, Id, "1.2.3");

        Assert.AreEqual(
            "<Project Sdk=\"Microsoft.NET.Sdk\">\n  <ItemGroup Condition=\"'$(OS)' == 'Windows_NT'\">\n    <PackageReference Include=\"Windows.Only\" Version=\"1.0.0\" />\n  </ItemGroup>\n"
            + "  <ItemGroup>\n    <PackageReference Include=\"WebCondenser.Build\" Version=\"1.2.3\" PrivateAssets=\"all\" />\n  </ItemGroup>\n</Project>\n",
            temp.Read("App.csproj"));
    }

    [TestMethod]
    public void A_project_that_already_has_the_package_is_left_alone()
    {
        using var temp = new TempDir();
        var listed = temp.Write("Listed.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\">\n  <ItemGroup>\n    <PackageReference Include=\"webcondenser.build\">\n      <Version>0.9.0</Version>\n    </PackageReference>\n  </ItemGroup>\n</Project>\n");
        var commented = temp.Write("Commented.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\">\n  <!-- <PackageReference Include=\"WebCondenser.Build\" Version=\"0.1.0\" /> -->\n</Project>\n");
        var before = temp.Read("Listed.csproj");

        var again = ProjectPackageEditor.AddReference(listed, Id, "1.2.3");
        var fresh = ProjectPackageEditor.AddReference(commented, Id, "1.2.3");

        Assert.IsFalse(again.Changed);
        Assert.IsTrue(again.Success);
        Assert.AreEqual(DiagnosticCodes.AlreadyPresent, again.Diagnostics.Single().Code);
        Assert.AreEqual(before, temp.Read("Listed.csproj"));
        Assert.AreEqual("0.9.0", ProjectPackageEditor.FindReference(listed, Id));
        Assert.IsTrue(fresh.Changed, "a reference inside a comment is not a reference");
        StringAssert.Contains(temp.Read("Commented.csproj"), "-->\n  <ItemGroup>\n    <PackageReference Include=\"WebCondenser.Build\" Version=\"1.2.3\" PrivateAssets=\"all\" />\n  </ItemGroup>\n</Project>");
    }

    [TestMethod]
    public void Versions_kept_in_one_place_get_the_version_there()
    {
        using var temp = new TempDir();
        temp.Write("Directory.Packages.props", "<Project>\n  <PropertyGroup>\n    <ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally>\n  </PropertyGroup>\n  <ItemGroup>\n    <PackageVersion Include=\"First\" Version=\"1.0.0\" />\n  </ItemGroup>\n</Project>\n");
        var project = temp.Write("src/App/App.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\">\n  <ItemGroup>\n    <PackageReference Include=\"First\" />\n  </ItemGroup>\n</Project>\n");
        var other = temp.Write("src/Other/Other.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\">\n</Project>\n");
        var optedOut = temp.Write("src/Own/Own.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\">\n  <PropertyGroup>\n    <ManagePackageVersionsCentrally>false</ManagePackageVersionsCentrally>\n  </PropertyGroup>\n</Project>\n");

        Assert.IsTrue(ProjectPackageEditor.AddReference(project, Id, "1.2.3").Changed);
        Assert.IsTrue(ProjectPackageEditor.AddReference(other, Id, "9.9.9").Changed);
        Assert.IsTrue(ProjectPackageEditor.AddReference(optedOut, Id, "1.2.3").Changed);

        Assert.AreEqual(temp.File("Directory.Packages.props"), ProjectPackageEditor.FindCentralFile(project));
        Assert.IsNull(ProjectPackageEditor.FindCentralFile(optedOut));
        StringAssert.Contains(temp.Read("src/App/App.csproj"), "    <PackageReference Include=\"First\" />\n    <PackageReference Include=\"WebCondenser.Build\" PrivateAssets=\"all\" />\n");
        Assert.AreEqual(string.Empty, ProjectPackageEditor.FindReference(project, Id));
        StringAssert.Contains(temp.Read("src/Other/Other.csproj"), "<PackageReference Include=\"WebCondenser.Build\" PrivateAssets=\"all\" />");
        StringAssert.Contains(temp.Read("src/Own/Own.csproj"), "<PackageReference Include=\"WebCondenser.Build\" Version=\"1.2.3\" PrivateAssets=\"all\" />");
        Assert.AreEqual(
            "<Project>\n  <PropertyGroup>\n    <ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally>\n  </PropertyGroup>\n  <ItemGroup>\n    <PackageVersion Include=\"First\" Version=\"1.0.0\" />\n    <PackageVersion Include=\"WebCondenser.Build\" Version=\"1.2.3\" />\n  </ItemGroup>\n</Project>\n",
            temp.Read("Directory.Packages.props"),
            "the version is written once; a second project uses the one that is there");
    }

    [TestMethod]
    public void A_project_that_names_no_sdk_is_refused_and_its_packages_file_is_read()
    {
        using var temp = new TempDir();
        var classic = "<?xml version=\"1.0\" encoding=\"utf-8\"?>\r\n<Project ToolsVersion=\"15.0\" xmlns=\"http://schemas.microsoft.com/developer/msbuild/2003\">\r\n  <ItemGroup>\r\n    <Content Include=\"packages.config\" />\r\n  </ItemGroup>\r\n</Project>\r\n";
        var project = temp.Write("Old.csproj", classic);
        var broken = temp.Write("Broken.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\">\n  <ItemGroup>\n</Project>\n");

        var refused = ProjectPackageEditor.AddReference(project, Id, "1.2.3");
        var alsoRefused = ProjectPackageEditor.AddReference(broken, Id, "1.2.3");
        var none = ProjectPackageEditor.FindReference(project, Id);
        temp.Write("packages.config", "<?xml version=\"1.0\" encoding=\"utf-8\"?>\r\n<packages>\r\n  <package id=\"WebCondenser.Build\" version=\"0.1.0\" targetFramework=\"net48\" developmentDependency=\"true\" />\r\n</packages>\r\n");

        Assert.IsFalse(refused.Success);
        Assert.AreEqual(DiagnosticCodes.ProjectFileNotEditable, refused.Diagnostics.Single().Code);
        Assert.AreEqual(classic, temp.Read("Old.csproj"));
        Assert.IsFalse(ProjectPackageEditor.IsSdkStyle(project));
        Assert.IsFalse(alsoRefused.Success);
        Assert.IsNull(none);
        Assert.AreEqual("0.1.0", ProjectPackageEditor.FindReference(project, Id));
    }

    [TestMethod]
    public void A_byte_order_mark_and_a_one_line_layout_are_kept()
    {
        using var temp = new TempDir();
        var marked = temp.File("Marked.csproj");
        File.WriteAllText(marked, "<Project Sdk=\"Microsoft.NET.Sdk\">\r\n  <PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup>\r\n</Project>\r\n", new UTF8Encoding(true));
        var oneLine = temp.Write("OneLine.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\"><ItemGroup><PackageReference Include=\"First\" Version=\"1.0.0\" /></ItemGroup></Project>");

        ProjectPackageEditor.AddReference(marked, Id, "1.2.3");
        ProjectPackageEditor.AddReference(oneLine, Id, "1.2.3");

        var bytes = File.ReadAllBytes(marked);
        CollectionAssert.AreEqual(new byte[] { 0xEF, 0xBB, 0xBF }, bytes.Take(3).ToArray());
        Assert.AreEqual(
            "<Project Sdk=\"Microsoft.NET.Sdk\">\r\n  <PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup>\r\n  <ItemGroup>\r\n    <PackageReference Include=\"WebCondenser.Build\" Version=\"1.2.3\" PrivateAssets=\"all\" />\r\n  </ItemGroup>\r\n</Project>\r\n",
            Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3));
        Assert.AreEqual(
            "<Project Sdk=\"Microsoft.NET.Sdk\"><ItemGroup><PackageReference Include=\"First\" Version=\"1.0.0\" /><PackageReference Include=\"WebCondenser.Build\" Version=\"1.2.3\" PrivateAssets=\"all\" /></ItemGroup></Project>",
            temp.Read("OneLine.csproj"));
    }

    [TestMethod]
    public void Taking_the_package_out_again_leaves_the_file_as_it_was()
    {
        using var temp = new TempDir();
        var layouts = new[]
        {
            Lines("<Project Sdk=\"Microsoft.NET.Sdk.Web\">", "", "  <PropertyGroup>", "    <TargetFramework>net10.0</TargetFramework>", "  </PropertyGroup>", "", "</Project>"),
            "<Project Sdk=\"Microsoft.NET.Sdk\">\n  <PropertyGroup>\n    <TargetFramework>net10.0</TargetFramework>\n  </PropertyGroup>\n</Project>\n",
            "<Project Sdk=\"Microsoft.NET.Sdk\">\n\t<ItemGroup>\n\t\t<PackageReference Include=\"First\" Version=\"1.0.0\" />\n\t\t<ProjectReference Include=\"..\\Lib\\Lib.csproj\" />\n\t</ItemGroup>\n</Project>\n",
            "<Project Sdk=\"Microsoft.NET.Sdk\"><ItemGroup><PackageReference Include=\"First\" Version=\"1.0.0\" /></ItemGroup></Project>",
        };

        for (var i = 0; i < layouts.Length; i++)
        {
            var project = temp.Write($"App{i}.csproj", layouts[i]);
            Assert.IsTrue(ProjectPackageEditor.AddReference(project, Id, "1.2.3").Changed, $"layout {i}");

            var edit = ProjectPackageEditor.RemoveReference(project, Id);

            Assert.IsTrue(edit.Changed, $"layout {i}");
            Assert.IsTrue(edit.Success, $"layout {i}");
            Assert.AreEqual(layouts[i], temp.Read($"App{i}.csproj"), $"layout {i}");
            Assert.IsNull(ProjectPackageEditor.FindReference(project, Id), $"layout {i}");
        }

        var marked = temp.File("Marked.csproj");
        File.WriteAllText(marked, layouts[0], new UTF8Encoding(true));
        ProjectPackageEditor.AddReference(marked, Id, "1.2.3");
        ProjectPackageEditor.RemoveReference(marked, Id);
        CollectionAssert.AreEqual(new UTF8Encoding(true).GetPreamble().Concat(Encoding.UTF8.GetBytes(layouts[0])).ToArray(), File.ReadAllBytes(marked));
    }

    [TestMethod]
    public void Only_the_package_is_taken_out()
    {
        using var temp = new TempDir();
        var project = temp.Write("App.csproj", Lines(
            "<Project Sdk=\"Microsoft.NET.Sdk\">",
            "  <ItemGroup>",
            "    <!-- <PackageReference Include=\"WebCondenser.Build\" Version=\"0.0.1\" /> -->",
            "    <PackageReference Include=\"WebCondenser.Build\" Version=\"1.2.3\">",
            "      <PrivateAssets>all</PrivateAssets>",
            "    </PackageReference>",
            "  </ItemGroup>",
            "  <ItemGroup Condition=\"'$(Configuration)' == 'Release'\">",
            "    <PackageReference Include=\"webcondenser.build\" Version=\"1.2.3\" /><PackageReference Include=\"Other\" Version=\"1.0.0\" />",
            "  </ItemGroup>",
            "</Project>"));

        var edit = ProjectPackageEditor.RemoveReference(project, Id);

        Assert.IsTrue(edit.Changed);
        Assert.AreEqual(
            Lines(
                "<Project Sdk=\"Microsoft.NET.Sdk\">",
                "  <ItemGroup>",
                "    <!-- <PackageReference Include=\"WebCondenser.Build\" Version=\"0.0.1\" /> -->",
                "  </ItemGroup>",
                "  <ItemGroup Condition=\"'$(Configuration)' == 'Release'\">",
                "    <PackageReference Include=\"Other\" Version=\"1.0.0\" />",
                "  </ItemGroup>",
                "</Project>"),
            temp.Read("App.csproj"));
        Assert.IsNull(ProjectPackageEditor.FindReference(project, Id));
    }

    [TestMethod]
    public void What_cannot_be_taken_out_is_left_as_it_is()
    {
        using var temp = new TempDir();
        var updated = "<Project Sdk=\"Microsoft.NET.Sdk\">\n  <ItemGroup>\n    <PackageReference Update=\"WebCondenser.Build\" PrivateAssets=\"all\" />\n  </ItemGroup>\n</Project>\n";
        var classic = "<?xml version=\"1.0\" encoding=\"utf-8\"?>\r\n<Project ToolsVersion=\"15.0\" xmlns=\"http://schemas.microsoft.com/developer/msbuild/2003\">\r\n  <ItemGroup>\r\n    <PackageReference Include=\"WebCondenser.Build\" Version=\"1.2.3\" />\r\n  </ItemGroup>\r\n</Project>\r\n";

        var notListed = ProjectPackageEditor.RemoveReference(temp.Write("Shared.csproj", updated), Id);
        var refused = ProjectPackageEditor.RemoveReference(temp.Write("Old.csproj", classic), Id);

        Assert.IsFalse(notListed.Changed);
        Assert.IsTrue(notListed.Success);
        Assert.AreEqual(DiagnosticCodes.NotPresent, notListed.Diagnostics.Single().Code);
        Assert.AreEqual(updated, temp.Read("Shared.csproj"), "an Update line belongs to a reference made elsewhere");
        Assert.IsFalse(refused.Success);
        Assert.AreEqual(DiagnosticCodes.ProjectFileNotEditable, refused.Diagnostics.Single().Code);
        Assert.AreEqual(classic, temp.Read("Old.csproj"));
    }

    [TestMethod]
    public void A_version_kept_in_one_place_stays_when_the_package_is_taken_out()
    {
        using var temp = new TempDir();
        var central = "<Project>\n  <ItemGroup>\n    <PackageVersion Include=\"WebCondenser.Build\" Version=\"1.2.3\" />\n  </ItemGroup>\n</Project>\n";
        temp.Write("Directory.Packages.props", central);
        var project = temp.Write("src/App/App.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\">\n  <ItemGroup>\n    <PackageReference Include=\"WebCondenser.Build\" PrivateAssets=\"all\" />\n  </ItemGroup>\n</Project>\n");

        var edit = ProjectPackageEditor.RemoveReference(project, Id);

        Assert.IsTrue(edit.Changed);
        Assert.AreEqual("<Project Sdk=\"Microsoft.NET.Sdk\">\n</Project>\n", temp.Read("src/App/App.csproj"));
        Assert.AreEqual(central, temp.Read("Directory.Packages.props"));
    }

    [TestMethod]
    public void The_package_version_is_this_release()
    {
        StringAssert.Matches(BuildPackage.Version, new System.Text.RegularExpressions.Regex(@"^\d+\.\d+\.\d+(-[0-9A-Za-z.]+)?$"));
        Assert.AreNotEqual("0.0.0", BuildPackage.Version);
    }
}

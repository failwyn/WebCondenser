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
        string project = temp.Write("App.csproj", Lines(
            "<Project Sdk=\"Microsoft.NET.Sdk.Web\">",
            "",
            "  <PropertyGroup>",
            "    <TargetFramework>net10.0</TargetFramework>",
            "  </PropertyGroup>",
            "",
            "</Project>"));

        ProjectFileEdit edit = ProjectPackageEditor.AddReference(project, Id, "1.2.3");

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
        string project = temp.Write("App.csproj",
            "<Project Sdk=\"Microsoft.NET.Sdk\">\n\t<ItemGroup Condition=\"'$(Configuration)' == 'Debug'\">\n\t\t<PackageReference Include=\"Debug.Only\" Version=\"1.0.0\" />\n\t</ItemGroup>\n"
            + "\t<ItemGroup>\n\t\t<PackageReference Include=\"First\" Version=\"1.0.0\" />\n\t\t<PackageReference Include=\"Second\" Version=\"2.0.0\">\n\t\t\t<PrivateAssets>all</PrivateAssets>\n\t\t</PackageReference>\n\t\t<ProjectReference Include=\"..\\Lib\\Lib.csproj\" />\n\t</ItemGroup>\n</Project>\n");

        ProjectFileEdit edit = ProjectPackageEditor.AddReference(project, Id, "1.2.3");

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
        string project = temp.Write("App.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\">\n  <ItemGroup Condition=\"'$(OS)' == 'Windows_NT'\">\n    <PackageReference Include=\"Windows.Only\" Version=\"1.0.0\" />\n  </ItemGroup>\n</Project>\n");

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
        string listed = temp.Write("Listed.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\">\n  <ItemGroup>\n    <PackageReference Include=\"webcondenser.build\">\n      <Version>0.9.0</Version>\n    </PackageReference>\n  </ItemGroup>\n</Project>\n");
        string commented = temp.Write("Commented.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\">\n  <!-- <PackageReference Include=\"WebCondenser.Build\" Version=\"0.1.0\" /> -->\n</Project>\n");
        string before = temp.Read("Listed.csproj");

        ProjectFileEdit again = ProjectPackageEditor.AddReference(listed, Id, "1.2.3");
        ProjectFileEdit fresh = ProjectPackageEditor.AddReference(commented, Id, "1.2.3");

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
        string project = temp.Write("src/App/App.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\">\n  <ItemGroup>\n    <PackageReference Include=\"First\" />\n  </ItemGroup>\n</Project>\n");
        string other = temp.Write("src/Other/Other.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\">\n</Project>\n");
        string optedOut = temp.Write("src/Own/Own.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\">\n  <PropertyGroup>\n    <ManagePackageVersionsCentrally>false</ManagePackageVersionsCentrally>\n  </PropertyGroup>\n</Project>\n");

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
        string classic = "<?xml version=\"1.0\" encoding=\"utf-8\"?>\r\n<Project ToolsVersion=\"15.0\" xmlns=\"http://schemas.microsoft.com/developer/msbuild/2003\">\r\n  <ItemGroup>\r\n    <Content Include=\"packages.config\" />\r\n  </ItemGroup>\r\n</Project>\r\n";
        string project = temp.Write("Old.csproj", classic);
        string broken = temp.Write("Broken.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\">\n  <ItemGroup>\n</Project>\n");

        ProjectFileEdit refused = ProjectPackageEditor.AddReference(project, Id, "1.2.3");
        ProjectFileEdit alsoRefused = ProjectPackageEditor.AddReference(broken, Id, "1.2.3");
        string? none = ProjectPackageEditor.FindReference(project, Id);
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
        string marked = temp.File("Marked.csproj");
        File.WriteAllText(marked, "<Project Sdk=\"Microsoft.NET.Sdk\">\r\n  <PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup>\r\n</Project>\r\n", new UTF8Encoding(true));
        string oneLine = temp.Write("OneLine.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\"><ItemGroup><PackageReference Include=\"First\" Version=\"1.0.0\" /></ItemGroup></Project>");

        ProjectPackageEditor.AddReference(marked, Id, "1.2.3");
        ProjectPackageEditor.AddReference(oneLine, Id, "1.2.3");

        byte[] bytes = File.ReadAllBytes(marked);
        CollectionAssert.AreEqual(new byte[] { 0xEF, 0xBB, 0xBF }, bytes.Take(3).ToArray());
        Assert.AreEqual(
            "<Project Sdk=\"Microsoft.NET.Sdk\">\r\n  <PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup>\r\n  <ItemGroup>\r\n    <PackageReference Include=\"WebCondenser.Build\" Version=\"1.2.3\" PrivateAssets=\"all\" />\r\n  </ItemGroup>\r\n</Project>\r\n",
            Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3));
        Assert.AreEqual(
            "<Project Sdk=\"Microsoft.NET.Sdk\"><ItemGroup><PackageReference Include=\"First\" Version=\"1.0.0\" /><PackageReference Include=\"WebCondenser.Build\" Version=\"1.2.3\" PrivateAssets=\"all\" /></ItemGroup></Project>",
            temp.Read("OneLine.csproj"));
    }

    [TestMethod]
    public void The_package_version_is_this_release()
    {
        StringAssert.Matches(BuildPackage.Version, new System.Text.RegularExpressions.Regex(@"^\d+\.\d+\.\d+(-[0-9A-Za-z.]+)?$"));
        Assert.AreNotEqual("0.0.0", BuildPackage.Version);
    }
}

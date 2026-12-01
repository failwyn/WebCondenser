using System;
using System.Diagnostics;
using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using WebCondenser.Tests;

namespace WebCondenser.Build.Tests;

// These run MSBuild on a project that imports the package's targets file.
[TestClass]
[TestCategory("Integration")]
public class TargetsFileTests
{
    private static string NewProject(TempDir temp)
    {
        string targets = Path.Combine(AppContext.BaseDirectory, "WebCondenser.Build.targets");
        return temp.Write("App.proj", $@"<Project>
  <ItemGroup>
    <Content Include=""webcondenser.json;bundleconfig.json;appsettings.json"" CopyToPublishDirectory=""PreserveNewest"" />
  </ItemGroup>
  <Import Project=""{targets}"" />
  <Target Name=""Show"">
    <Message Importance=""high"" Text=""@(Content->'%(Identity)=%(CopyToPublishDirectory)')"" />
  </Target>
  <Target Name=""MakeScripts"">
    <WriteLinesToFile File=""made/script.js"" Lines=""var made = 1%3B"" Overwrite=""true"" />
  </Target>
</Project>");
    }

    private static string Show(string project, string arguments = "", string targets = "Show")
    {
        string dotnet = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet";
        var start = new ProcessStartInfo(dotnet, $"msbuild \"{project}\" -nologo -v:m -nr:false -t:{targets} {arguments}")
        {
            RedirectStandardOutput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        using Process process = Process.Start(start)!;
        string output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        Assert.AreEqual(0, process.ExitCode, output);
        return output;
    }

    [TestMethod]
    public void Only_the_combined_file_is_kept_out_of_publishing()
    {
        using var temp = new TempDir();

        string output = Show(NewProject(temp));

        StringAssert.Contains(output, "webcondenser.json=Never;bundleconfig.json=PreserveNewest;appsettings.json=PreserveNewest");
    }

    [TestMethod]
    public void A_project_can_ask_for_the_combined_file_to_be_published()
    {
        using var temp = new TempDir();

        string output = Show(NewProject(temp), "-p:WebCondenserPublishConfig=true");

        StringAssert.Contains(output, "webcondenser.json=PreserveNewest;bundleconfig.json=PreserveNewest");
    }

    [TestMethod]
    public void A_web_project_counts_a_file_made_under_wwwroot_as_content_in_the_same_build()
    {
        using var temp = new TempDir();
        temp.Write("js/one.js", "var counter = 0;\n");
        temp.Write("bundleconfig.json", @"[ { ""outputFileName"": ""wwwroot/js/all.js"", ""inputFiles"": [ ""js/one.js"" ], ""minify"": { ""enabled"": false } } ]");
        string project = NewProject(temp);
        string task = "\"-p:WebCondenserTaskAssembly=" + Path.Combine(AppContext.BaseDirectory, "WebCondenser.Build.dll") + "\"";
        string made = Path.Combine("wwwroot", "js", "all.js") + "=PreserveNewest";

        string web = Show(project, task + " -p:UsingMicrosoftNETSdkWeb=true", "WebCondenserBuild;Show");
        string library = Show(project, task + " -p:UsingMicrosoftNETSdkRazor=true", "WebCondenserBuild;Show");
        string other = Show(project, task, "WebCondenserBuild;Show");
        string optedOut = Show(project, task + " -p:UsingMicrosoftNETSdkWeb=true -p:WebCondenserContentOutputs=false", "WebCondenserBuild;Show");

        Assert.IsTrue(temp.Exists("wwwroot/js/all.js"));
        StringAssert.Contains(web, made);
        StringAssert.Contains(library, made);
        Assert.IsFalse(other.Contains(made), other);
        Assert.IsFalse(optedOut.Contains(made), optedOut);
    }

    [TestMethod]
    public void A_project_can_name_targets_that_make_its_scripts_first()
    {
        using var temp = new TempDir();
        temp.Write("bundleconfig.json", @"[ { ""outputFileName"": ""wwwroot/js/all.js"", ""inputFiles"": [ ""made/script.js"" ], ""minify"": { ""enabled"": false } } ]");
        string project = NewProject(temp);
        string task = "\"-p:WebCondenserTaskAssembly=" + Path.Combine(AppContext.BaseDirectory, "WebCondenser.Build.dll") + "\"";

        string alone = Show(project, task, "WebCondenserBuild");
        Assert.IsFalse(temp.Exists("made/script.js"));
        Assert.IsFalse(temp.Exists("wwwroot/js/all.js"), alone);

        Show(project, task + " -p:WebCondenserBuildDependsOn=MakeScripts", "WebCondenserBuild");
        StringAssert.Contains(temp.Read("wwwroot/js/all.js"), "var made = 1;");

        File.Delete(temp.File("made/script.js"));
        Show(project, task + " -p:WebCondenserBuildDependsOn=MakeScripts -p:RunWebCondenser=false", "WebCondenserBuild");
        Assert.IsFalse(temp.Exists("made/script.js"), "turned off, it runs nothing");
    }
}

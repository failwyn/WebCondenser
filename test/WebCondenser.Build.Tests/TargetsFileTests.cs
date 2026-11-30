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
</Project>");
    }

    private static string Show(string project, string arguments = "")
    {
        string dotnet = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet";
        var start = new ProcessStartInfo(dotnet, $"msbuild \"{project}\" -nologo -v:m -nr:false -t:Show {arguments}")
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
}

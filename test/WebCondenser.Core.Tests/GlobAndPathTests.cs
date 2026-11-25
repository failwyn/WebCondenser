using Microsoft.VisualStudio.TestTools.UnitTesting;
using WebCondenser.Internal;

namespace WebCondenser.Tests;

[TestClass]
public class GlobAndPathTests
{
    [TestMethod]
    [DataRow("js/*.js", "js/a.js", true)]
    [DataRow("js/*.js", "js/sub/a.js", false)]
    [DataRow("js/*.js", "js/a.css", false)]
    [DataRow("js/**/*.js", "js/a.js", true)]
    [DataRow("js/**/*.js", "js/sub/deep/a.js", true)]
    [DataRow("js/**/*.js", "other/a.js", false)]
    [DataRow("**/*.min.js", "lib/x/a.min.js", true)]
    [DataRow("**/*.min.js", "a.min.js", true)]
    [DataRow("js/**", "js/sub/a.js", true)]
    [DataRow("js/a?.js", "js/ab.js", true)]
    [DataRow("js/a?.js", "js/a.js", false)]
    [DataRow("js/[ab].js", "js/b.js", true)]
    [DataRow("js/[!ab].js", "js/b.js", false)]
    [DataRow("js/*.{js,css}", "js/a.css", true)]
    [DataRow("js/*.{js,css}", "js/a.txt", false)]
    [DataRow("js/*.js", "js/.hidden.js", false)]
    [DataRow("js/**/*.js", "js/.git/a.js", false)]
    [DataRow(@"js\*.js", "js/a.js", true)]
    [DataRow("js/a+b(1).js", "js/a+b(1).js", true)]
    public void Glob_matches_like_minimatch(string pattern, string path, bool expected)
    {
        Assert.AreEqual(expected, new Glob(pattern).IsMatch(path));
    }

    [TestMethod]
    [DataRow(@"C:\app\wwwroot\css", @"C:\app\wwwroot\css\a.css", "a.css")]
    [DataRow(@"C:\app\wwwroot\css", @"C:\app\wwwroot\img\a.png", "../img/a.png")]
    [DataRow(@"C:\app\wwwroot\css\", @"C:\app\lib\x\a.js", "../../lib/x/a.js")]
    [DataRow(@"C:\app", @"C:\APP\Sub\a.js", "Sub/a.js")]
    [DataRow(@"C:\app", @"C:\app", ".")]
    public void Relative_paths_use_forward_slashes(string from, string to, string expected)
    {
        if (!PathUtil.IsWindows)
        {
            Assert.Inconclusive("Windows paths only.");
        }

        Assert.AreEqual(expected, PathUtil.GetRelativePath(from, to));
    }

    [TestMethod]
    public void Relative_path_is_null_across_drives()
    {
        if (!PathUtil.IsWindows)
        {
            Assert.Inconclusive("Windows paths only.");
        }

        Assert.IsNull(PathUtil.GetRelativePath(@"C:\app", @"D:\app\a.js"));
    }

    [TestMethod]
    public void Url_paths_are_percent_encoded()
    {
        Assert.AreEqual("../my%20dir/a%23b%25.js", PathUtil.EscapeUrlPath("../my dir/a#b%.js"));
        Assert.AreEqual("plain/path-1.2_x.js", PathUtil.EscapeUrlPath("plain/path-1.2_x.js"));
        Assert.AreEqual("caf%C3%A9.js", PathUtil.EscapeUrlPath("caf\u00e9.js"));
    }

    [TestMethod]
    public void A_drive_letter_is_not_a_url_scheme()
    {
        Assert.IsFalse(PathUtil.HasUrlScheme(@"C:\a\b.js"));
        Assert.IsFalse(PathUtil.HasUrlScheme("../a/b.js"));
        Assert.IsTrue(PathUtil.HasUrlScheme("https://example.com/a.js"));
        Assert.IsTrue(PathUtil.HasUrlScheme("webpack:///src/a.js"));
    }

    [TestMethod]
    public void Exact_case_follows_the_disk()
    {
        if (!PathUtil.IsWindows)
        {
            Assert.Inconclusive("Case-insensitive file systems only.");
        }

        using var temp = new TempDir();
        string real = temp.Write("Lib/helpButton.js", "x");

        string asWritten = temp.File("lib/HELPBUTTON.js");

        Assert.AreEqual(real, PathUtil.GetExactCase(asWritten));
        Assert.AreEqual(temp.File("Lib/missing.js"), PathUtil.GetExactCase(temp.File("lib/missing.js")));
    }
}

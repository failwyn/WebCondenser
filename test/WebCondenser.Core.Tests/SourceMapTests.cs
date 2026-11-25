using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using WebCondenser.Internal;

namespace WebCondenser.Tests;

[TestClass]
public class SourceMapTests
{
    // Written by esbuild for a four-line script.
    private const string EsbuildMap = @"{
  ""version"": 3,
  ""sources"": [""../js/one.js""],
  ""mappings"": ""AAAA,cACA,IAAI,QAAU,EACd,SAAS,YAAYA,EAAM,CAAE,IAAIC,EAAYD,GAAQ,EAAG,gBAAWC,EAAkB,OAAQ,CAC7F,MAAM,IAAM;"",
  ""names"": [""step"", ""localName""]
}";

    private static string Root => Path.Combine(Path.GetTempPath(), "wc-map");

    [TestMethod]
    public void Resolves_sources_against_the_map_folder()
    {
        SourceMap map = SourceMap.Parse(EsbuildMap, Path.Combine(Root, "out"));

        Assert.HasCount(1, map.Sources);
        Assert.AreEqual(Path.Combine(Root, "js", "one.js"), map.Sources[0]);
        Assert.HasCount(2, map.Lines);
        Assert.HasCount(2, map.Names);
    }

    [TestMethod]
    public void Decoding_and_encoding_round_trip()
    {
        string outDirectory = Path.Combine(Root, "out");
        SourceMap map = SourceMap.Parse(EsbuildMap, outDirectory);
        var copy = new SourceMap();
        copy.Append(map, map.Lines.Count);

        string json = copy.ToJson(outDirectory, "one.min.js", null);
        SourceMap again = SourceMap.Parse(json, outDirectory);

        StringAssert.Contains(json, "\"mappings\":\"AAAA,cACA,IAAI,QAAU,EACd,SAAS,YAAYA,EAAM,CAAE,IAAIC,EAAYD,GAAQ,EAAG,gBAAWC,EAAkB,OAAQ,CAC7F,MAAM,IAAM;\"");
        StringAssert.Contains(json, "\"sources\":[\"../js/one.js\"]");
        StringAssert.Contains(json, "\"file\":\"one.min.js\"");
        Assert.HasCount(map.Lines[0].Count, again.Lines[0]);
    }

    [TestMethod]
    public void Reads_file_urls_and_percent_escapes()
    {
        const string Map = @"{ ""version"": 3, ""sources"": [""file:///C:/proj/js/sub%20dir/t%23wo.js"", ""../a%25b.js""], ""mappings"": ""AAAA"", ""names"": [] }";
        if (!PathUtil.IsWindows)
        {
            Assert.Inconclusive("Windows paths only.");
        }

        SourceMap map = SourceMap.Parse(Map, @"C:\proj\out");

        Assert.AreEqual(@"C:\proj\js\sub dir\t#wo.js", map.Sources[0]);
        Assert.AreEqual(@"C:\proj\a%b.js", map.Sources[1]);
    }

    [TestMethod]
    public void Append_offsets_lines_and_merges_sources_and_names()
    {
        string outDirectory = Path.Combine(Root, "out");
        SourceMap first = SourceMap.Parse(@"{ ""version"": 3, ""sources"": [""../a.js""], ""names"": [""x""], ""mappings"": ""AAAAA"" }", outDirectory);
        SourceMap second = SourceMap.Parse(@"{ ""version"": 3, ""sources"": [""../b.js"", ""../a.js""], ""names"": [""y"", ""x""], ""mappings"": ""AAAAA,ECAAC"" }", outDirectory);

        var merged = new SourceMap();
        merged.Append(first, 1);
        merged.Append(second, 2);

        Assert.HasCount(2, merged.Sources);
        Assert.HasCount(2, merged.Names);
        Assert.HasCount(3, merged.Lines);

        // Second file, first segment: its source 0 (b.js) is index 1 in the merged map, its name 0 (y) is index 1.
        Segment b = merged.Lines[1][0];
        Assert.AreEqual(1, b.Source);
        Assert.AreEqual(1, b.Name);

        // Second segment pointed at a.js / x, which already existed.
        Segment a = merged.Lines[1][1];
        Assert.AreEqual(0, a.Source);
        Assert.AreEqual(0, a.Name);
        Assert.AreEqual(2, a.GenCol);
    }

    [TestMethod]
    public void Lookup_finds_the_covering_segment()
    {
        SourceMap map = SourceMap.Parse(EsbuildMap, Path.Combine(Root, "out"));

        // Column 14 is where 'var' starts in the minified line: source line 1, column 0.
        Assert.IsTrue(map.TryLookup(0, 14, out Segment segment));
        Assert.AreEqual(1, segment.SrcLine);
        Assert.AreEqual(0, segment.SrcCol);
        Assert.IsFalse(map.TryLookup(9, 0, out _));
    }

    [TestMethod]
    public void An_edit_shifts_later_columns_only()
    {
        // Segments at generated columns 0, 4, 10 and 20.
        SourceMap map = SourceMap.Parse(@"{ ""version"": 3, ""sources"": [""a.css""], ""names"": [], ""mappings"": ""AAAA,IAAI,MAAM,UAAU"" }", Root);

        // Replace 6 characters at column 4 with 9.
        map.ApplyEdit(0, 4, 6, 9);

        Assert.AreEqual(0, map.Lines[0][0].GenCol);
        Assert.AreEqual(4, map.Lines[0][1].GenCol);
        Assert.AreEqual(13, map.Lines[0][2].GenCol);
        Assert.AreEqual(23, map.Lines[0][3].GenCol);
    }

    [TestMethod]
    public void Removing_text_drops_the_segments_inside_it()
    {
        SourceMap map = SourceMap.Parse(@"{ ""version"": 3, ""sources"": [""a.css""], ""names"": [], ""mappings"": ""AAAA,IAAI,MAAM,UAAU"" }", Root);

        // Remove the first 10 characters.
        map.ApplyEdit(0, 0, 10, 0);

        Assert.HasCount(2, map.Lines[0]);
        Assert.AreEqual(0, map.Lines[0][0].GenCol);
        Assert.AreEqual(10, map.Lines[0][1].GenCol);
    }
}

using System.Collections.Generic;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using WebCondenser.Internal;

namespace WebCondenser.Tests;

[TestClass]
public class JsonTests
{
    [TestMethod]
    public void Parses_comments_and_trailing_commas()
    {
        const string Text = @"
// leading comment
[
  /* block */
  { ""a"": 1, ""b"": [true, false, null,], },
]";

        List<object?> root = Json.Parse(Text).AsArray()!;
        Dictionary<string, object?> first = root[0].AsObject()!;

        Assert.HasCount(1, root);
        Assert.AreEqual(1L, first["a"]);
        Assert.HasCount(3, first["b"].AsArray()!);
    }

    [TestMethod]
    public void Parses_strings_and_numbers()
    {
        Dictionary<string, object?> root = Json.Parse(@"{ ""s"": ""a\""b\\c\n\u0041"", ""i"": -42, ""d"": 1.5e2, 'single': 'q' }").AsObject()!;

        Assert.AreEqual("a\"b\\c\nA", root["s"]);
        Assert.AreEqual(-42L, root["i"]);
        Assert.AreEqual(150d, root["d"]);
        Assert.AreEqual("q", root["single"]);
    }

    [TestMethod]
    public void Property_names_are_case_insensitive()
    {
        Dictionary<string, object?> root = Json.Parse(@"{ ""OutputFileName"": ""x"" }").AsObject()!;

        Assert.AreEqual("x", root.GetString("outputFileName"));
    }

    [TestMethod]
    public void Reports_where_a_document_is_broken()
    {
        JsonParseException error = Assert.ThrowsExactly<JsonParseException>(() => Json.Parse("[\n  { \"a\": }\n]"));

        Assert.AreEqual(2, error.Line);
        Assert.AreEqual(10, error.Column);
    }

    [TestMethod]
    public void Rejects_trailing_content()
    {
        Assert.ThrowsExactly<JsonParseException>(() => Json.Parse("[] []"));
    }

    [TestMethod]
    public void Quote_escapes_what_json_requires()
    {
        Assert.AreEqual("\"a\\\"b\\\\c\\n\\u0001\"", Json.Quote("a\"b\\c\n\u0001"));
    }
}

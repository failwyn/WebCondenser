using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using WebCondenser.Engines;
using WebCondenser.Internal;

namespace WebCondenser.Tests;

[TestClass]
public class SchemaTests
{
    private const string Everything = @"{
  ""$schema"": ""https://raw.githubusercontent.com/failwyn/WebCondenser/main/schema/webcondenser.schema.json"",

  // Comments and trailing commas are allowed.
  ""engines"": { ""esbuild"": ""0.28.2"", ""sass"": ""1.108.2"", ""lightningcss"": ""1.33.0"" },
  ""target"": ""chrome100,safari15.4"",
  ""cssMinifier"": ""lightningcss"",
  ""compileDefaults"": {
    ""compilers"": {
      ""sass"": {
        ""sourceMap"": true,
        ""embedSources"": false,
        ""sourceMapUrls"": ""absolute"",
        ""style"": ""compressed"",
        ""loadPaths"": ""Styles/vendor;node_modules"",
        ""relativeUrls"": true,
        ""quietDeps"": true,
        ""autoPrefix"": ""last 2 versions, > 5%""
      },
      ""babel"": { ""sourceMap"": false, ""target"": ""es2017"", ""compact"": true }
    },
    ""minifiers"": {
      ""css"": { ""enabled"": true, ""termSemicolons"": true, ""gzip"": false },
      ""javascript"": { ""enabled"": true, ""termSemicolons"": true, ""gzip"": false }
    }
  },
  ""compile"": [
    {
      ""inputFile"": ""Styles/site.scss"",
      ""outputFile"": ""wwwroot/css/site.css"",
      ""minify"": { ""enabled"": false },
      ""sourceMap"": true,
      ""options"": { ""relativeUrls"": false, ""quietDeps"": false },
      ""outputUTF8Identifier"": false,
      ""includeInProject"": false
    },
    {
      ""inputFile"": ""Scripts/app.jsx"",
      ""outputFile"": ""wwwroot/js/app.js"",
      ""minify"": { ""renameLocals"": false },
      ""options"": { ""sourceMap"": true, ""target"": ""chrome100,safari15.4"" }
    },
  ],
  ""bundles"": [
    {
      ""outputFileName"": ""wwwroot/js/site.min.js"",
      ""inputFiles"": [ ""wwwroot/js/one.js"", ""wwwroot/js/parts"", ""wwwroot/js/**/*.js"", ""!wwwroot/js/**/*.min.js"" ],
      ""minify"": {
        ""enabled"": true,
        ""target"": ""es2017"",
        ""outputMode"": ""multipleLines"",
        ""gzip"": true,
        ""renameLocals"": false,
        ""preserveImportantComments"": false,
        ""alwaysEscapeNonAscii"": true,
        ""evalTreatment"": ""ignore"",
        ""decodeEscapes"": true,
        ""indent"": ""  "",
        ""indentSize"": 4
      },
      ""sourceMap"": true,
      ""sourceMapRootPath"": ""/src"",
      ""includeInProject"": false,
      ""ignoreAllErrors"": true
    },
    {
      ""outputFileName"": ""wwwroot/css/site.css"",
      ""inputFiles"": [ ""wwwroot/css/a.css"" ],
      ""minify"": { ""engine"": ""esbuild"", ""commentMode"": ""none"", ""adjustRelativePaths"": false, ""colorNames"": ""hex"" }
    },
  ],
}";

    private static readonly string[] Checked = ["$ref", "type", "enum", "pattern", "minLength", "required", "properties", "additionalProperties", "items"];
    private static readonly string[] Notes = ["$schema", "$id", "title", "description", "default", "definitions", "allowComments", "allowTrailingCommas", "doNotSuggest"];
    private static readonly Lazy<Dictionary<string, object?>> Schema = new Lazy<Dictionary<string, object?>>(() => Json.Parse(Repository("webcondenser.schema.json")).AsObject()!);

    [TestMethod]
    public void Every_part_of_the_schema_is_one_these_tests_check()
    {
        var problems = new List<string>();

        Walk(Schema.Value, "#", problems);

        Assert.AreEqual(string.Empty, string.Join(Environment.NewLine, problems));
        Assert.AreEqual("http://json-schema.org/draft-07/schema#", Schema.Value.GetString("$schema"));
#if NET
        using var strict = System.Text.Json.JsonDocument.Parse(Repository("webcondenser.schema.json"));
#endif
    }

    [TestMethod]
    public void A_file_that_uses_every_setting_is_accepted_and_is_one_the_code_reads()
    {
        using var temp = new TempDir();
        temp.Write("webcondenser.json", Everything);

        var bundles = BundleConfig.LoadProject(temp.Path);
        var compile = CompileConfig.LoadProject(temp.Path);

        Assert.AreEqual(string.Empty, string.Join(Environment.NewLine, Problems(Everything)));
        Assert.IsEmpty(bundles.AllDiagnostics.ToList());
        Assert.IsEmpty(compile.AllDiagnostics.ToList());
        Assert.HasCount(2, bundles.Bundles);
        Assert.HasCount(2, compile.Entries);
        Assert.AreEqual("chrome100,safari15.4", compile.Entries[1].GetOption("target"));
        Assert.AreEqual("1.33.0", bundles.Settings.GetEngineVersion(EngineKind.LightningCss));
    }

    [TestMethod]
    [DataRow(@"[ ]", "$: not object")]
    [DataRow(@"{ ""bundle"": [ ] }", "$.bundle: not a known setting")]
    [DataRow(@"{ ""engines"": { ""esbuild"": ""latest"" } }", "$.engines.esbuild: does not match the pattern")]
    [DataRow(@"{ ""engines"": { ""node"": ""20.0.0"" } }", "$.engines.node: not a known setting")]
    [DataRow(@"{ ""target"": ""es2017 --bundle"" }", "$.target: does not match the pattern")]
    [DataRow(@"{ ""cssMinifier"": ""sass"" }", "$.cssMinifier: not one of the listed values")]
    [DataRow(@"{ ""bundles"": [ { ""inputFiles"": [ ""a.js"" ] } ] }", "$.bundles[0]: outputFileName is missing")]
    [DataRow(@"{ ""bundles"": [ { ""outputFileName"": """", ""inputFiles"": [ ] } ] }", "$.bundles[0].outputFileName: too short")]
    [DataRow(@"{ ""bundles"": [ { ""outputFileName"": ""a.js"", ""inputFiles"": ""a.js"" } ] }", "$.bundles[0].inputFiles: not array")]
    [DataRow(@"{ ""bundles"": [ { ""outputFileName"": ""a.js"", ""inputFiles"": [ ], ""sourceMap"": ""yes"" } ] }", "$.bundles[0].sourceMap: not boolean")]
    [DataRow(@"{ ""bundles"": [ { ""outputFileName"": ""a.js"", ""inputFiles"": [ ], ""minify"": { ""enable"": true } } ] }", "$.bundles[0].minify.enable: not a known setting")]
    [DataRow(@"{ ""compile"": [ { ""inputFile"": ""a.scss"" } ] }", "$.compile[0]: outputFile is missing")]
    [DataRow(@"{ ""compile"": [ { ""inputFile"": ""a.scss"", ""outputFile"": ""a.css"", ""options"": { ""style"": ""nested"" } } ] }", "$.compile[0].options.style: not one of the listed values")]
    [DataRow(@"{ ""compile"": [ { ""inputFile"": ""a.jsx"", ""outputFile"": ""a.js"", ""options"": { ""target"": ""es5 --bundle"" } } ] }", "$.compile[0].options.target: does not match the pattern")]
    [DataRow(@"{ ""compileDefaults"": { ""compilers"": { ""less"": { } } } }", "$.compileDefaults.compilers.less: not a known setting")]
    public void A_mistake_is_pointed_out(string json, string expected)
    {
        Assert.AreEqual(expected, string.Join(Environment.NewLine, Problems(json)));
    }

    [TestMethod]
    public void The_starter_file_is_accepted()
    {
        using var temp = new TempDir();
        ProjectConfigEditor.Create(temp.Path);

        Assert.AreEqual(string.Empty, string.Join(Environment.NewLine, Problems(temp.Read("webcondenser.json"))));
    }

    [TestMethod]
    [DataRow("CONFIGURATION.md")]
    [DataRow("README.md")]
    public void Every_example_in_the_documentation_is_accepted(string document)
    {
        var parts = new Dictionary<string, object?>
        {
            ["additionalProperties"] = false,
            ["properties"] = new Dictionary<string, object?>
            {
                ["minify"] = Definition("minify"),
                ["options"] = Definition("compileOptions"),
                ["compileDefaults"] = Property("compileDefaults"),
            },
        };
        var examples = Regex.Matches(Repository(document), "```jsonc?\r?\n(.*?)```", RegexOptions.Singleline).Cast<Match>().Select(m => m.Groups[1].Value).ToList();

        Assert.IsNotEmpty(examples);
        foreach (var example in examples)
        {
            // An example is a whole file, one entry, or members of an entry.
            var whole = example.TrimStart().StartsWith("{", StringComparison.Ordinal);
            var value = Json.Parse(whole ? example : "{" + example + "}").AsObject()!;
            var schema = !whole ? parts
                : value.ContainsKey("outputFileName") ? Definition("bundle")
                : value.ContainsKey("inputFile") ? Definition("compileEntry")
                : Schema.Value;
            var problems = new List<string>();

            Check(value, schema, "$", problems);

            Assert.AreEqual(string.Empty, string.Join(Environment.NewLine, problems), example);
        }
    }

    [TestMethod]
    public void The_documentation_gives_the_address_the_schema_has()
    {
        StringAssert.Contains(Repository("CONFIGURATION.md"), "\"$schema\": \"" + Schema.Value.GetString("$id") + "\"");
    }

    [TestMethod]
    public void Engines_and_minifiers_are_the_ones_the_code_knows()
    {
        string[] minifiers = [CssMinifier.Esbuild, CssMinifier.LightningCss];

        CollectionAssert.AreEquivalent(EngineInfo.All.Select(e => e.Name).ToArray(), Property("engines").Get("properties").AsObject()!.Keys.ToArray());
        CollectionAssert.AreEquivalent(minifiers, Property("cssMinifier").Get("enum").AsArray());
        CollectionAssert.AreEquivalent(minifiers, Definition("minify").Get("properties").AsObject()!.Get("engine").AsObject()!.Get("enum").AsArray());
    }

    [TestMethod]
    [DataRow("0.28.2")]
    [DataRow("1.108.2")]
    [DataRow("1.0.0-beta.1")]
    [DataRow("latest")]
    [DataRow("^0.28.0")]
    [DataRow("0.28")]
    [DataRow("0.28.2.1")]
    [DataRow("v0.28.2")]
    [DataRow("0.28.2/../../x")]
    [DataRow("")]
    public void A_version_is_checked_the_way_the_code_checks_it(string version)
    {
        var pattern = Property("engines").Get("properties").AsObject()!.Values.Select(e => e.AsObject()!.GetString("pattern")).Distinct().Single()!;

        Assert.AreEqual(EngineManifest.IsValidVersion(version), Regex.IsMatch(version, pattern, RegexOptions.ECMAScript));
    }

    [TestMethod]
    [DataRow("esnext")]
    [DataRow("es2020")]
    [DataRow("chrome100,safari15.4,firefox102")]
    [DataRow("es2020,")]
    [DataRow("es2017 --bundle")]
    [DataRow("--minify")]
    [DataRow("")]
    public void A_target_is_checked_the_way_the_code_checks_it(string target)
    {
        var project = Property("target").GetString("pattern")!;
        var bundle = Definition("minify").Get("properties").AsObject()!.Get("target").AsObject()!.GetString("pattern");
        var script = Definition("compileOptions").Get("properties").AsObject()!.Get("target").AsObject()!.GetString("pattern");

        Assert.AreEqual(project, bundle);
        Assert.AreEqual(project, script);
        Assert.AreEqual(ProjectSettings.IsValidTarget(target), Regex.IsMatch(target, project, RegexOptions.ECMAScript));
    }

    private static string Repository(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "repository", name));

    private static Dictionary<string, object?> Property(string name) => Member(Schema.Value.Get("properties"), name);

    private static Dictionary<string, object?> Definition(string name) => Member(Schema.Value.Get("definitions"), name);

    // Names in a schema are matched exactly, unlike the reader's.
    private static Dictionary<string, object?> Member(object? group, string name)
    {
        var found = group.AsObject()!.FirstOrDefault(m => m.Key == name).Value.AsObject();
        Assert.IsNotNull(found, name);
        return found;
    }

    private static Dictionary<string, object?> Resolve(string reference)
    {
        const string Local = "#/definitions/";
        StringAssert.StartsWith(reference, Local);
        return Definition(reference.Substring(Local.Length));
    }

    private static List<string> Problems(string json)
    {
        var problems = new List<string>();
        Check(Json.Parse(json), Schema.Value, "$", problems);
        return problems;
    }

    // Checks a value against a schema, for the keywords listed in Checked.
    private static void Check(object? value, Dictionary<string, object?> schema, string path, List<string> problems)
    {
        if (schema.GetString("$ref") is string reference)
        {
            Check(value, Resolve(reference), path, problems);
        }

        if (schema.GetString("type") is string type && !IsType(value, type))
        {
            problems.Add($"{path}: not {type}");
            return;
        }

        if (schema.Get("enum").AsArray() is List<object?> allowed && !allowed.Contains(value))
        {
            problems.Add($"{path}: not one of the listed values");
        }

        if (value is string text)
        {
            if (schema.GetString("pattern") is string pattern && !Regex.IsMatch(text, pattern, RegexOptions.ECMAScript))
            {
                problems.Add($"{path}: does not match the pattern");
            }

            if (schema.Get("minLength") is long length && text.Length < length)
            {
                problems.Add($"{path}: too short");
            }
        }

        if (value is Dictionary<string, object?> members)
        {
            foreach (var name in (schema.Get("required").AsArray() ?? []).OfType<string>().Where(n => !members.Keys.Any(k => k == n)))
            {
                problems.Add($"{path}: {name} is missing");
            }

            var properties = schema.Get("properties").AsObject() ?? [];
            foreach (var member in members)
            {
                var known = properties.FirstOrDefault(p => p.Key == member.Key).Value.AsObject();
                if (known != null)
                {
                    Check(member.Value, known, path + "." + member.Key, problems);
                }
                else if (schema.Get("additionalProperties") is false)
                {
                    problems.Add($"{path}.{member.Key}: not a known setting");
                }
            }
        }

        if (value is List<object?> items && schema.Get("items").AsObject() is Dictionary<string, object?> each)
        {
            for (var i = 0; i < items.Count; i++)
            {
                Check(items[i], each, $"{path}[{i}]", problems);
            }
        }
    }

    private static bool IsType(object? value, string type) => type switch
    {
        "object" => value is Dictionary<string, object?>,
        "array" => value is List<object?>,
        "string" => value is string,
        "boolean" => value is bool,
        _ => throw new NotSupportedException(type),
    };

    // Reports keywords Check does not know, references that lead nowhere, defaults that are not allowed and settings without a description.
    private static void Walk(Dictionary<string, object?> schema, string path, List<string> problems, bool described = true)
    {
        problems.AddRange(schema.Keys.Where(k => !Checked.Contains(k) && !Notes.Contains(k)).Select(k => $"{path}: '{k}' is not checked"));
        if (schema.GetString("$ref") is string reference)
        {
            Resolve(reference);
        }
        else if (described && schema.GetString("description") == null)
        {
            problems.Add($"{path}: no description");
        }

        if (schema.ContainsKey("default"))
        {
            Check(schema.Get("default"), schema, path + " default", problems);
        }

        foreach (var group in new[] { "properties", "definitions" })
        {
            foreach (var member in schema.Get(group).AsObject() ?? [])
            {
                Walk(member.Value.AsObject()!, path + "/" + member.Key, problems);
            }
        }

        if (schema.Get("items").AsObject() is Dictionary<string, object?> items)
        {
            Walk(items, path + "/items", problems, described: false);
        }
    }
}

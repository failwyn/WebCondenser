using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace WebCondenser;

public enum AssetKind
{
    Unknown,
    JavaScript,
    Css,
    Html,
}

// One entry of bundleconfig.json.
public sealed class Bundle
{
    public Bundle(
        string configFile,
        string outputFileName,
        IEnumerable<string> inputFiles,
        MinifySettings? minify = null,
        bool sourceMap = false,
        string? sourceMapRootPath = null,
        bool ignoreAllErrors = false,
        bool includeInProject = true)
    {
        if (string.IsNullOrWhiteSpace(configFile))
        {
            throw new ArgumentException("A config file path is required.", nameof(configFile));
        }

        if (string.IsNullOrWhiteSpace(outputFileName))
        {
            throw new ArgumentException("An output file name is required.", nameof(outputFileName));
        }

        ConfigFile = Path.GetFullPath(configFile);
        OutputFileName = outputFileName;
        InputFiles = (inputFiles ?? throw new ArgumentNullException(nameof(inputFiles))).ToList();
        Minify = minify ?? new MinifySettings();
        SourceMap = sourceMap;
        SourceMapRootPath = sourceMapRootPath;
        IgnoreAllErrors = ignoreAllErrors;
        IncludeInProject = includeInProject;
    }

    public string ConfigFile { get; }

    // As written in the config, relative to the config file.
    public string OutputFileName { get; }

    public IReadOnlyList<string> InputFiles { get; }

    public MinifySettings Minify { get; }

    public bool SourceMap { get; }

    public string? SourceMapRootPath { get; }

    public bool IgnoreAllErrors { get; }

    public bool IncludeInProject { get; }

    internal bool Utf8Identifier { get; set; }

    public string BaseDirectory => Path.GetDirectoryName(ConfigFile)!;

    public string OutputFile => Internal.PathUtil.Resolve(BaseDirectory, OutputFileName);

    public string MinFile => GetMinFileName(OutputFile);

    public bool OutputIsMinFile => IsMinFileName(OutputFileName);

    public AssetKind Kind
    {
        get
        {
            switch (Path.GetExtension(OutputFileName).ToUpperInvariant())
            {
                case ".JS": return AssetKind.JavaScript;
                case ".CSS": return AssetKind.Css;
                case ".HTML":
                case ".HTM": return AssetKind.Html;
                default: return AssetKind.Unknown;
            }
        }
    }

    public static bool IsMinFileName(string file) =>
        Path.GetFileName(file).IndexOf(".min.", StringComparison.OrdinalIgnoreCase) > 0;

    // site.js -> site.min.js; a name that already contains ".min." is returned unchanged.
    public static string GetMinFileName(string file)
    {
        if (IsMinFileName(file))
        {
            return file;
        }

        string extension = Path.GetExtension(file);
        return file.Substring(0, file.Length - extension.Length) + ".min" + extension;
    }
}

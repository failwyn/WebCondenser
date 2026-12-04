using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using WebCondenser.Internal;

namespace WebCondenser;

// One entry of compilerconfig.json.
public sealed class CompileEntry
{
    private readonly Dictionary<string, object?> _options = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, object?> _defaults = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);

    public CompileEntry(
        string configFile,
        string inputFile,
        string outputFile,
        MinifySettings? minify = null,
        IDictionary<string, object?>? options = null,
        IDictionary<string, object?>? defaultOptions = null,
        bool sourceMap = false,
        bool includeInProject = true,
        bool outputUtf8Identifier = true)
    {
        if (string.IsNullOrWhiteSpace(configFile))
        {
            throw new ArgumentException("A config file path is required.", nameof(configFile));
        }

        if (string.IsNullOrWhiteSpace(inputFile))
        {
            throw new ArgumentException("An input file is required.", nameof(inputFile));
        }

        if (string.IsNullOrWhiteSpace(outputFile))
        {
            throw new ArgumentException("An output file is required.", nameof(outputFile));
        }

        ConfigFile = Path.GetFullPath(configFile);
        InputFile = inputFile;
        OutputFile = outputFile;
        Minify = minify ?? new MinifySettings();
        SourceMap = sourceMap;
        IncludeInProject = includeInProject;
        OutputUtf8Identifier = outputUtf8Identifier;
        Copy(options, _options);
        Copy(defaultOptions, _defaults);
    }

    public string ConfigFile { get; }

    // As written in the config, relative to the config file.
    public string InputFile { get; }

    // As written in the config, relative to the config file.
    public string OutputFile { get; }

    public MinifySettings Minify { get; }

    // The entry's own "options".
    public IReadOnlyDictionary<string, object?> Options => _options;

    // Options from the defaults file for this entry's compiler.
    public IReadOnlyDictionary<string, object?> DefaultOptions => _defaults;

    public bool SourceMap { get; }

    public bool IncludeInProject { get; }

    // Start the output with a UTF-8 byte order mark.
    public bool OutputUtf8Identifier { get; }

    public string BaseDirectory => Path.GetDirectoryName(ConfigFile)!;

    public string InputPath => PathUtil.Resolve(BaseDirectory, InputFile);

    public string OutputPath => PathUtil.Resolve(BaseDirectory, OutputFile);

    public bool IsSass => IsSassFile(InputFile);

    // A .js, .jsx or .es6 file, which becomes plain JavaScript.
    public bool IsScript => IsScriptFile(InputFile);

    // False for a language that is not compiled here, such as LESS.
    public bool IsSupported => IsSass || IsScript;

    // True when a .min copy is written beside the output.
    public bool MinifiesOutput => Minify.Enabled && OutputFile.EndsWith(IsScript ? ".js" : ".css", StringComparison.OrdinalIgnoreCase);

    // The browsers to add vendor prefixes for, as a browserslist query; null when the entry asks for none.
    public string? AutoPrefix => GetOption("autoPrefix") is string query && query.Trim().Length > 0 ? query.Trim() : null;

    // The entry's own value, or else the default; null when neither sets it.
    public string? GetOption(string key)
    {
        if (!_options.TryGetValue(key, out var value) && !_defaults.TryGetValue(key, out value))
        {
            return null;
        }

        if (value is List<object?> list)
        {
            return string.Join(";", list.Where(v => v != null).Select(v => Convert.ToString(v, CultureInfo.InvariantCulture)));
        }

        return value == null ? null : Convert.ToString(value, CultureInfo.InvariantCulture);
    }

    internal static bool IsSassFile(string file) =>
        file.EndsWith(".scss", StringComparison.OrdinalIgnoreCase) || file.EndsWith(".sass", StringComparison.OrdinalIgnoreCase);

    internal static bool IsScriptFile(string file) =>
        file.EndsWith(".js", StringComparison.OrdinalIgnoreCase) || IsJsxOrEs6File(file);

    // A script whose name says it is compiled, which a plain .js file's does not.
    internal static bool IsJsxOrEs6File(string file) =>
        file.EndsWith(".jsx", StringComparison.OrdinalIgnoreCase) || file.EndsWith(".es6", StringComparison.OrdinalIgnoreCase);

    private static void Copy(IDictionary<string, object?>? from, Dictionary<string, object?> to)
    {
        if (from == null)
        {
            return;
        }

        foreach (var pair in from)
        {
            to[pair.Key] = pair.Value;
        }
    }
}

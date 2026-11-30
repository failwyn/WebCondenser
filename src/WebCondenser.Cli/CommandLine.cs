using System;
using System.Collections.Generic;
using System.Linq;

namespace WebCondenser.Cli;

// A mistake in the arguments; reported with exit code 2.
internal sealed class UsageException : Exception
{
    public UsageException(string message)
        : base(message)
    {
    }
}

// The arguments split into a verb, paths and options.
internal sealed class CommandLine
{
    public const string Build = "build";
    public const string Clean = "clean";
    public const string Import = "import";
    public const string Init = "init";
    public const string Engines = "engines";
    public const string SeedEngines = "seed-engines";
    public const string Help = "help";

    private static readonly string[] Verbs = { Build, Clean, Import, Init, Engines, SeedEngines, Help };

    private static readonly string[] Flags =
    {
        "force", "quiet", "verbose", "engine-warnings", "offline", "allow-unlisted-engines",
        "keep", "delete", "no-bundles", "no-compile", "help", "version",
    };

    private static readonly string[] Values =
    {
        "target", "esbuild-version", "sass-version", "lightningcss-version", "esbuild-path", "sass-path", "lightningcss-path",
        "engine-cache", "mirror", "arch", "tools",
    };

    private static readonly Dictionary<string, string> Aliases = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["-f"] = "force",
        ["-q"] = "quiet",
        ["-v"] = "verbose",
        ["-h"] = "help",
        ["-?"] = "help",
    };

    private readonly Dictionary<string, string?> _options = new Dictionary<string, string?>(StringComparer.Ordinal);
    private readonly List<string> _paths = new List<string>();

    private CommandLine(string verb)
    {
        Verb = verb;
    }

    public string Verb { get; private set; }

    public IReadOnlyList<string> Paths => _paths;

    public bool Has(string option) => _options.ContainsKey(option);

    public string? Get(string option) => _options.TryGetValue(option, out string? value) ? value : null;

    public static CommandLine Parse(string[] args)
    {
        var result = new CommandLine(Build);
        bool verbSeen = false;
        bool optionsEnded = false;

        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            if (!optionsEnded && arg == "--")
            {
                optionsEnded = true;
            }
            else if (!optionsEnded && arg.Length > 1 && arg[0] == '-')
            {
                i = result.ReadOption(args, i);
            }
            else if (!verbSeen && result._paths.Count == 0 && Verbs.Contains(arg, StringComparer.OrdinalIgnoreCase))
            {
                result.Verb = arg.ToLowerInvariant();
                verbSeen = true;
            }
            else
            {
                result._paths.Add(arg);
            }
        }

        return result;
    }

    // Rejects options that mean nothing for the verb.
    public void Allow(params string[] options)
    {
        foreach (string name in _options.Keys)
        {
            if (name != "help" && name != "version" && !options.Contains(name))
            {
                throw new UsageException($"Option '--{name}' cannot be used with '{Verb}'.");
            }
        }
    }

    private int ReadOption(string[] args, int index)
    {
        string arg = args[index];
        string? value = null;
        int equals = arg.IndexOf('=');
        if (equals > 0)
        {
            value = arg.Substring(equals + 1);
            arg = arg.Substring(0, equals);
        }

        string? name = Aliases.TryGetValue(arg, out string? alias) ? alias
            : arg.StartsWith("--", StringComparison.Ordinal) ? arg.Substring(2)
            : null;

        if (name != null && Flags.Contains(name))
        {
            if (value != null)
            {
                throw new UsageException($"Option '{arg}' does not take a value.");
            }

            _options[name] = null;
            return index;
        }

        if (name == null || !Values.Contains(name))
        {
            throw new UsageException($"Unknown option '{arg}'.");
        }

        if (value == null)
        {
            if (index + 1 >= args.Length)
            {
                throw new UsageException($"Option '{arg}' needs a value.");
            }

            value = args[++index];
        }

        if (value.Length == 0)
        {
            throw new UsageException($"Option '{arg}' needs a value.");
        }

        _options[name] = value;
        return index;
    }
}

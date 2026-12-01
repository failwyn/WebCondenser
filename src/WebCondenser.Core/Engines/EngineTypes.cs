using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace WebCondenser.Engines;

public enum EngineKind
{
    Esbuild,

    // Dart Sass.
    Sass,

    // Lightning CSS; only fetched for projects that ask for vendor prefixes.
    LightningCss,
}

public enum EngineSource
{
    // A path supplied by the host.
    Explicit,

    // The WebCondenser.Build package referenced by the project.
    NuGetPackage,

    // The per-user download cache.
    Cache,

    // Just downloaded into the cache.
    Download,

    // A read-only copy shipped next to the host.
    Embedded,
}

public sealed class EngineLocation
{
    internal EngineLocation(EngineKind kind, string path, string? version, EngineSource source)
    {
        Kind = kind;
        Path = path;
        Version = version;
        Source = source;
    }

    public EngineKind Kind { get; }

    public string Path { get; }

    // Null when the source does not record a version.
    public string? Version { get; }

    public EngineSource Source { get; }
}

public sealed class EngineDownloadRequest
{
    internal EngineDownloadRequest(EngineKind kind, string version, string package, Uri url)
    {
        Kind = kind;
        Version = version;
        Package = package;
        Url = url;
    }

    public EngineKind Kind { get; }

    public string Version { get; }

    public string Package { get; }

    public Uri Url { get; }
}

public sealed class EngineResolverOptions
{
    // Environment variables read by FromEnvironment.
    public const string CacheVariable = "WEBCONDENSER_ENGINE_CACHE";
    public const string MirrorVariable = "WEBCONDENSER_ENGINE_MIRROR";
    public const string OfflineVariable = "WEBCONDENSER_OFFLINE";
    public const string AllowUnlistedVariable = "WEBCONDENSER_ALLOW_UNLISTED_ENGINES";
    public const string EsbuildPathVariable = "WEBCONDENSER_ESBUILD";
    public const string SassPathVariable = "WEBCONDENSER_SASS";
    public const string LightningCssPathVariable = "WEBCONDENSER_LIGHTNINGCSS";

    // Defaults to %LOCALAPPDATA%\WebCondenser\tools.
    public string? CacheDirectory { get; set; }

    // npm-compatible registry tried before npmjs.org. Take it from user or machine settings only.
    public string? MirrorUrl { get; set; }

    public bool AllowDownload { get; set; } = true;

    // Folder holding engines shipped with the host, laid out as <engine>\<rid>\.
    public string? EmbeddedDirectory { get; set; }

    // The WebCondenser.Build package folder, when the host knows it; otherwise it is looked up from the project.
    public string? PackageDirectory { get; set; }

    // Engine paths supplied by the host; these win over every other source.
    public IDictionary<EngineKind, string> ExplicitPaths { get; } = new Dictionary<EngineKind, string>();

    // Asked before downloading a release without a known hash; no callback means no.
    public Func<EngineDownloadRequest, CancellationToken, Task<bool>>? ConfirmDownload { get; set; }

    public Action<string>? Log { get; set; }

    internal HttpMessageHandler? HttpHandler { get; set; }

    // Tests shorten the wait for an answer that never comes.
    internal TimeSpan? RequestTimeout { get; set; }

    // Set when the user's settings file cannot be used; resolving an engine then fails with it.
    internal string? SettingsProblem { get; set; }

    // Tests with stand-in engines turn the check of the engine's files off.
    internal bool VerifyFiles { get; set; } = true;

    // Settings a user or build agent supplies: environment variables, then the user's settings file.
    public static EngineResolverOptions FromEnvironment() => From(Environment.GetEnvironmentVariable, UserSettings.Load());

    internal static EngineResolverOptions From(Func<string, string?> variable, UserSettings? user = null)
    {
        string? Value(string name)
        {
            string? value = variable(name);
            return string.IsNullOrWhiteSpace(value) ? null : value!.Trim();
        }

        bool IsOn(string name)
        {
            string? value = Value(name);
            return value == "1" || string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);
        }

        Diagnostic? problem = user?.Diagnostics.FirstOrDefault(d => d.Severity == DiagnosticSeverity.Error);
        var options = new EngineResolverOptions
        {
            CacheDirectory = Value(CacheVariable) ?? (user?.CacheDirectory == null ? null : Environment.ExpandEnvironmentVariables(user.CacheDirectory)),
            MirrorUrl = Value(MirrorVariable) ?? user?.MirrorUrl,
            AllowDownload = !IsOn(OfflineVariable) && user?.Offline != true,
            SettingsProblem = problem == null ? null : $"{problem.File}: {problem.Message}",
        };

        if (Value(EsbuildPathVariable) is string esbuild)
        {
            options.ExplicitPaths[EngineKind.Esbuild] = esbuild;
        }

        if (Value(SassPathVariable) is string sass)
        {
            options.ExplicitPaths[EngineKind.Sass] = sass;
        }

        if (Value(LightningCssPathVariable) is string lightning)
        {
            options.ExplicitPaths[EngineKind.LightningCss] = lightning;
        }

        if (IsOn(AllowUnlistedVariable))
        {
            options.ConfirmDownload = (_, _) => Task.FromResult(true);
        }

        return options;
    }
}

public sealed class EngineResolutionException : Exception
{
    public EngineResolutionException(string message)
        : base(message)
    {
    }

    public EngineResolutionException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    // True when the engine was found but one of its files is not the published one.
    public bool FileMismatch { get; internal set; }

    // True when nothing is wrong except that the engine is not on this machine yet.
    public bool NotPresent { get; internal set; }
}

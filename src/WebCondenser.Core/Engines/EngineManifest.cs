using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace WebCondenser.Engines;

internal sealed class EngineRelease
{
    public EngineRelease(EngineKind kind, string version, string rid, string package, string integrity)
    {
        Kind = kind;
        Version = version;
        Rid = rid;
        Package = package;
        Integrity = integrity;
    }

    public EngineKind Kind { get; }

    public string Version { get; }

    public string Rid { get; }

    public string Package { get; }

    // npm "integrity" value: sha512-<base64>.
    public string Integrity { get; }
}

// Engine releases with known hashes; downloads are checked against these.
internal sealed class EngineManifest
{
    public static readonly EngineManifest Default = new EngineManifest(new[]
    {
        new EngineRelease(EngineKind.Esbuild, "0.28.2", "win-x64", "@esbuild/win32-x64",
            "sha512-5ebpxr3nWMzrL/rnUI755Jkuee0bHL/Gq0WTF9lvcpv73wAp5eu8MfBUgWK9bhWvZjj7yX8etf/8tI8Ney695g=="),
        new EngineRelease(EngineKind.Esbuild, "0.28.2", "win-arm64", "@esbuild/win32-arm64",
            "sha512-PIhhEkE9uPBleRBrQEJpUn7MBnibZzbGzYWPmY3x+YoVg/95zbjB4CxPPOQ8l5tYYM4mMaCthF8/1DIfBQQyWQ=="),
    });

    // Exact versions only; the value ends up in paths and URLs.
    private static readonly Regex VersionPattern = new Regex(@"^\d+\.\d+\.\d+(-[0-9A-Za-z.]+)?$", RegexOptions.CultureInvariant);

    private readonly List<EngineRelease> _releases;

    public EngineManifest(IEnumerable<EngineRelease> releases)
    {
        _releases = releases.ToList();
    }

    public static bool IsValidVersion(string version) => VersionPattern.IsMatch(version);

    public static string DefaultVersion(EngineKind kind) => "0.28.2";

    public static string DirectoryName(EngineKind kind) => "esbuild";

    public static string ExecutableName(EngineKind kind) => "esbuild.exe";

    // Path of the executable inside the npm tarball.
    public static string TarballEntry(EngineKind kind) => "package/esbuild.exe";

    public static string PackageName(EngineKind kind, string rid)
    {
        switch (rid)
        {
            case "win-x64": return "@esbuild/win32-x64";
            case "win-arm64": return "@esbuild/win32-arm64";
            default: throw new EngineResolutionException($"No esbuild package is known for '{rid}'.");
        }
    }

    public EngineRelease? Find(EngineKind kind, string version, string rid) =>
        _releases.FirstOrDefault(r => r.Kind == kind && r.Version == version && r.Rid == rid);
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace WebCondenser.Engines;

internal sealed class EngineRelease
{
    public EngineRelease(EngineKind kind, string version, string rid, string package, string integrity, params string[] files)
    {
        Kind = kind;
        Version = version;
        Rid = rid;
        Package = package;
        Integrity = integrity;
        Files = files.ToDictionary(f => f.Substring(0, f.LastIndexOf('=')), f => f.Substring(f.LastIndexOf('=') + 1), StringComparer.OrdinalIgnoreCase);
    }

    public EngineKind Kind { get; }

    public string Version { get; }

    public string Rid { get; }

    public string Package { get; }

    // npm "integrity" value: sha512-<base64>.
    public string Integrity { get; }

    // SHA-256 of each file that runs, by its path below the engine's folder; given as "path=hash".
    public IReadOnlyDictionary<string, string> Files { get; }
}

// Engine releases with known hashes; downloads are checked against these.
internal sealed class EngineManifest
{
    public static readonly EngineManifest Default = new EngineManifest(new[]
    {
        new EngineRelease(EngineKind.Esbuild, "0.28.2", "win-x64", "@esbuild/win32-x64",
            "sha512-5ebpxr3nWMzrL/rnUI755Jkuee0bHL/Gq0WTF9lvcpv73wAp5eu8MfBUgWK9bhWvZjj7yX8etf/8tI8Ney695g==",
            "esbuild.exe=c7bee37877d0aa6a046e52783fa0a2cf1a9ce5579d68bb3083bda99d4bff18ef"),
        new EngineRelease(EngineKind.Esbuild, "0.28.2", "win-arm64", "@esbuild/win32-arm64",
            "sha512-PIhhEkE9uPBleRBrQEJpUn7MBnibZzbGzYWPmY3x+YoVg/95zbjB4CxPPOQ8l5tYYM4mMaCthF8/1DIfBQQyWQ==",
            "esbuild.exe=530fb3933af14eefe85dfd06502f826e6ef60fdf4e75228ea67c696db312ecb1"),
        new EngineRelease(EngineKind.Sass, "1.108.2", "win-x64", "sass-embedded-win32-x64",
            "sha512-zgy9m/e47V0Ib2fDmpAqDO6seFqeVa+cgYitdsMEp704x8e+diybz2fg7rsdGXqa/XlGR2dzT7vtcFSbZkF44w==",
            "src/dart.exe=571488e253924b2d6ec010d3a87d59372c3a9b09c06792a6f7ca80a1e4aa0c77",
            "src/sass.snapshot=74d2ef57ddcb3c520a32a6f87f3d134163f1ee2ff82606f6c63b20a390b343f3"),
        new EngineRelease(EngineKind.Sass, "1.108.2", "win-arm64", "sass-embedded-win32-arm64",
            "sha512-7TGjLKlKjAwWIZhM+VrXzc1jj/Z/88bLqf3/jJSkzM2vbsj6kDp7F0DmIs9wJ0KBLAMnu5ZOCFDG61oJfJuT8Q==",
            "src/dart.exe=1c03cebefa9b23b122a8457f5e1b412505ae09b2683d7ed4e7187566bb25ff77",
            "src/sass.snapshot=1c8335633654fcf232ee99aac92b2c9e3f2573144691b30ab9f3d4c37f234620"),
        new EngineRelease(EngineKind.Sass, "1.104.1", "win-x64", "sass-embedded-win32-x64",
            "sha512-/c4N2A93Ckms6DuRFVftKYISuI1tyC8gmlVJ8WaWFzgCBN/Swq2rARJIBUNeuxlmxjmYXfd3+2f/u887K63wbA==",
            "src/dart.exe=a74a5c7483a1a6fb8bca9276bb5246b7bfb0afe4d0b3e052c4ad0084fad0d4e6",
            "src/sass.snapshot=184a3a7ec3f1dbd3092d5c308b4a33150b22bd9673c61443c35aa78c17386dda"),
        new EngineRelease(EngineKind.Sass, "1.104.1", "win-arm64", "sass-embedded-win32-arm64",
            "sha512-fS6DL7lcnTPclqGLF4xRt8egZlFY9cU23d57ufbWqaUbCFu9JTu0+8qB4jMxfx1la6byi3GoSTfbnNOLfWv8sw==",
            "src/dart.exe=44ce558f60e62082fb7d762d83844e4443a1eb802a3bfca3b0709d3e4da75115",
            "src/sass.snapshot=7749952c67c5cb475f72108310d52adbeeffc936daab2b2ff098fa9d4ab447a9"),
        new EngineRelease(EngineKind.LightningCss, "1.33.0", "win-x64", "lightningcss-cli-win32-x64-msvc",
            "sha512-sgtNPw2gxnY8OzCCMTKCkHSIiBYb/wfXLpLMmDIJFzcX2OETY+VOnQd7OBHx+hVSlrMU7iWL6oJ5rc+nQwteVA==",
            "lightningcss.exe=be3ed8a564eea2cf8e8d0a92d807834ef00380b6889566b35ef2c68ff6426b34"),
        new EngineRelease(EngineKind.LightningCss, "1.33.0", "win-arm64", "lightningcss-cli-win32-arm64-msvc",
            "sha512-iwQ+8rHQy3ewC4c43Ik3UZ8TCC/rjShP3r/8TOPw4fT8wQmW7dS3BNNHPK+LWz9qNrObATJ4MZEEZVRneckOBw==",
            "lightningcss.exe=9fac85064fd278747fd2be09853c78db334f494d474a5f39ea573475f29cab10"),
    });

    // Exact versions only; the value ends up in paths and URLs.
    private static readonly Regex VersionPattern = new Regex(@"^\d+\.\d+\.\d+(-[0-9A-Za-z.]+)?\z", RegexOptions.CultureInvariant);

    private readonly List<EngineRelease> _releases;

    public EngineManifest(IEnumerable<EngineRelease> releases)
    {
        _releases = releases.ToList();
    }

    public static bool IsValidVersion(string version) => VersionPattern.IsMatch(version);

    public static string DefaultVersion(EngineKind kind) =>
        kind == EngineKind.Sass ? "1.108.2" : kind == EngineKind.LightningCss ? "1.33.0" : "0.28.2";

    public static string DirectoryName(EngineKind kind) =>
        kind == EngineKind.Sass ? "sass" : kind == EngineKind.LightningCss ? "lightningcss" : "esbuild";

    // The program to start, below the folder for one runtime identifier.
    public static string ExecutablePath(EngineKind kind) =>
        kind == EngineKind.Sass ? Path.Combine("src", "dart.exe") : kind == EngineKind.LightningCss ? "lightningcss.exe" : "esbuild.exe";

    // Files, written with forward slashes, without which the engine cannot run.
    public static string[] RequiredFiles(EngineKind kind) =>
        kind == EngineKind.Sass ? new[] { "src/dart.exe", "src/sass.snapshot" } : new[] { ExecutablePath(kind) };

    // What a package carries: the files that run, and the licence where the download has one.
    public static string[] PackagedFiles(EngineKind kind) =>
        kind == EngineKind.Sass ? new[] { "src/dart.exe", "src/sass.snapshot", "src/LICENSE" }
        : kind == EngineKind.LightningCss ? new[] { "lightningcss.exe", "LICENSE" }
        : new[] { "esbuild.exe" };

    // Folder inside the npm tarball that holds the engine.
    public static string ArchiveRoot(EngineKind kind) => kind == EngineKind.Sass ? "package/dart-sass/" : "package/";

    public static string PackageName(EngineKind kind, string rid)
    {
        if (rid != "win-x64" && rid != "win-arm64")
        {
            throw new EngineResolutionException($"No {DirectoryName(kind)} package is known for '{rid}'.");
        }

        string arch = rid.Substring(4);
        return kind == EngineKind.Sass ? "sass-embedded-win32-" + arch
            : kind == EngineKind.LightningCss ? "lightningcss-cli-win32-" + arch + "-msvc"
            : "@esbuild/win32-" + arch;
    }

    public static bool IsComplete(EngineKind kind, string folder) =>
        RequiredFiles(kind).All(f => File.Exists(Path.Combine(folder, f.Replace('/', Path.DirectorySeparatorChar))));

    // Highest version first; a pre-release comes after its release.
    public static List<string> NewestFirst(IEnumerable<string> versions) =>
        versions.Distinct(StringComparer.Ordinal).OrderByDescending(v => v, VersionOrder.Instance).ToList();

    public EngineRelease? Find(EngineKind kind, string version, string rid) =>
        _releases.FirstOrDefault(r => r.Kind == kind && r.Version == version && r.Rid == rid);

    // The versions with a known hash for any of the given platforms.
    public IEnumerable<string> Versions(EngineKind kind, IEnumerable<string> rids) =>
        _releases.Where(r => r.Kind == kind && rids.Contains(r.Rid)).Select(r => r.Version).Distinct();

    private sealed class VersionOrder : IComparer<string>
    {
        public static readonly VersionOrder Instance = new VersionOrder();

        public int Compare(string? x, string? y)
        {
            string[] a = Split(x ?? string.Empty, out string preA);
            string[] b = Split(y ?? string.Empty, out string preB);
            for (int i = 0; i < Math.Max(a.Length, b.Length); i++)
            {
                int order = CompareNumbers(i < a.Length ? a[i] : "0", i < b.Length ? b[i] : "0");
                if (order != 0)
                {
                    return order;
                }
            }

            if (preA.Length == 0 || preB.Length == 0)
            {
                return (preA.Length == 0 ? 1 : 0) - (preB.Length == 0 ? 1 : 0);
            }

            return string.CompareOrdinal(preA, preB);
        }

        private static string[] Split(string version, out string preRelease)
        {
            int dash = version.IndexOf('-');
            preRelease = dash < 0 ? string.Empty : version.Substring(dash + 1);
            return (dash < 0 ? version : version.Substring(0, dash)).Split('.');
        }

        // Compares digit strings of any length.
        private static int CompareNumbers(string a, string b)
        {
            a = a.TrimStart('0');
            b = b.TrimStart('0');
            return a.Length != b.Length ? a.Length.CompareTo(b.Length) : string.CompareOrdinal(a, b);
        }
    }
}

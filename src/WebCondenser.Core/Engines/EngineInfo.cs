using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace WebCondenser.Engines;

// What differs from one engine to the next.
public sealed class EngineInfo
{
    private static readonly EngineInfo[] Known =
    {
        new EngineInfo(
            EngineKind.Esbuild, "esbuild", "esbuild", "0.28.2", "@esbuild/win32-{0}", "package/", "esbuild.exe",
            new[] { "esbuild.exe" },
            new[] { "esbuild.exe" }),
        new EngineInfo(
            EngineKind.Sass, "sass", "Dart Sass", "1.108.2", "sass-embedded-win32-{0}", "package/dart-sass/", "src/dart.exe",
            new[] { "src/dart.exe", "src/sass.snapshot" },
            new[] { "src/dart.exe", "src/sass.snapshot", "src/LICENSE" }),
        new EngineInfo(
            EngineKind.LightningCss, "lightningcss", "Lightning CSS", "1.33.0", "lightningcss-cli-win32-{0}-msvc", "package/", "lightningcss.exe",
            new[] { "lightningcss.exe" },
            new[] { "lightningcss.exe", "LICENSE" }),
    };

    private readonly string _package;

    private EngineInfo(
        EngineKind kind,
        string name,
        string displayName,
        string defaultVersion,
        string package,
        string archiveRoot,
        string executable,
        string[] requiredFiles,
        string[] packagedFiles)
    {
        Kind = kind;
        Name = name;
        DisplayName = displayName;
        DefaultVersion = defaultVersion;
        _package = package;
        ArchiveRoot = archiveRoot;
        Executable = executable.Replace('/', Path.DirectorySeparatorChar);
        RequiredFiles = requiredFiles;
        PackagedFiles = packagedFiles;
    }

    // Every engine, esbuild first.
    public static IReadOnlyList<EngineInfo> All => Known;

    public EngineKind Kind { get; }

    // Names its cache folder, its pin in webcondenser.json and its command-line options.
    public string Name { get; }

    // The name to show a person.
    public string DisplayName { get; }

    // The version used when nothing pins another.
    public string DefaultVersion { get; }

    // Folder inside the npm tarball that holds the engine.
    internal string ArchiveRoot { get; }

    // The program to start, below the folder for one runtime identifier.
    internal string Executable { get; }

    // Files, written with forward slashes, without which the engine cannot run.
    internal IReadOnlyList<string> RequiredFiles { get; }

    // What a build package carries: the files that run, and the licence where the download has one.
    internal IReadOnlyList<string> PackagedFiles { get; }

    public static EngineInfo Of(EngineKind kind) => Known.First(e => e.Kind == kind);

    // Null when no engine goes by that name.
    public static EngineInfo? Named(string name) =>
        Known.FirstOrDefault(e => string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase));

    internal string PackageName(string rid)
    {
        if (rid != "win-x64" && rid != "win-arm64")
        {
            throw new EngineResolutionException($"No {Name} package is known for '{rid}'.");
        }

        return string.Format(System.Globalization.CultureInfo.InvariantCulture, _package, rid.Substring(4));
    }

    internal bool IsComplete(string folder) =>
        RequiredFiles.All(f => File.Exists(Path.Combine(folder, f.Replace('/', Path.DirectorySeparatorChar))));
}

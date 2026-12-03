using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using WebCondenser.Engines;
using WebCondenser.Internal;

namespace WebCondenser;

public enum PackageRestoreState
{
    // There is no restore result for the project, or it did not ask for the package.
    Unknown,
    Restored,

    // NuGet gave an error for the package.
    Failed,

    // The package was asked for and not brought, for an error with another one.
    Blocked,
}

// What NuGet's last restore of an SDK-style project says about one package, read from obj\project.assets.json.
public sealed class PackageRestore
{
    internal static readonly PackageRestore None = new PackageRestore(PackageRestoreState.Unknown, null, null, null);

    internal PackageRestore(PackageRestoreState state, DateTime? written, string? version, string? problem)
    {
        State = state;
        Written = written;
        Version = version;
        Problem = problem;
    }

    public PackageRestoreState State { get; }

    // When the result was written; null when there is none for the project.
    public DateTime? Written { get; }

    public string? Version { get; }

    // NuGet's error with its code, when the package was not restored.
    public string? Problem { get; }

    public static PackageRestore Read(string projectFile, string packageId)
    {
        try
        {
            var project = Path.GetFullPath(projectFile);
            var assets = Path.Combine(Path.GetDirectoryName(project)!, "obj", "project.assets.json");
            if (!File.Exists(assets))
            {
                return None;
            }

            var written = File.GetLastWriteTimeUtc(assets);
            var root = Json.Parse(File.ReadAllText(assets)).AsObject();
            var restored = root?.Get("project").AsObject();
            if (root == null || !IsFor(restored, project))
            {
                return None;
            }

            var library = NuGetPackageProbe.FindLibrary(root, packageId);
            if (library != null)
            {
                return new PackageRestore(PackageRestoreState.Restored, written, library.Version, null);
            }

            if (!AsksFor(restored, packageId))
            {
                return new PackageRestore(PackageRestoreState.Unknown, written, null, null);
            }

            string? other = null;
            foreach (var entry in root.Get("logs").AsArray() ?? [])
            {
                var log = entry.AsObject();
                if (log == null || !string.Equals(log.GetString("level"), "Error", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var problem = $"{log.GetString("code")}: {log.GetString("message")}";
                if (string.Equals(log.GetString("libraryId"), packageId, StringComparison.OrdinalIgnoreCase))
                {
                    return new PackageRestore(PackageRestoreState.Failed, written, null, problem);
                }

                other ??= problem;
            }

            return new PackageRestore(other == null ? PackageRestoreState.Unknown : PackageRestoreState.Blocked, written, null, other);
        }
        catch (Exception ex) when (FileProblem.Is(ex) || ex is FormatException)
        {
            return None;
        }
    }

    // Projects that share a folder share the file; it belongs to the one restored last.
    private static bool IsFor(Dictionary<string, object?>? restored, string project)
    {
        var path = restored?.Get("restore").AsObject()?.GetString("projectPath");
        return path == null || string.Equals(Path.GetFullPath(path), project, StringComparison.OrdinalIgnoreCase);
    }

    private static bool AsksFor(Dictionary<string, object?>? restored, string packageId)
    {
        var frameworks = restored?.Get("frameworks").AsObject();
        if (frameworks == null)
        {
            return false;
        }

        foreach (var framework in frameworks.Values)
        {
            var dependencies = framework.AsObject()?.Get("dependencies").AsObject();
            if (dependencies != null && dependencies.Keys.Any(k => string.Equals(k, packageId, StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }
        }

        return false;
    }
}

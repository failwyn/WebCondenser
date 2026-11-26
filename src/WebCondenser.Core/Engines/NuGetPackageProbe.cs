using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using WebCondenser.Internal;

namespace WebCondenser.Engines;

internal sealed class BuildPackage
{
    public BuildPackage(string directory, string version)
    {
        Directory = directory;
        Version = version;
    }

    public string Directory { get; }

    public string Version { get; }

    public string ToolsDirectory => Path.Combine(Directory, "tools");

    // A package folder is named after its version, or after the id and version.
    public static BuildPackage At(string directory)
    {
        string full = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string name = Path.GetFileName(full);
        string prefix = NuGetPackageProbe.PackageId + ".";
        return new BuildPackage(full, name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? name.Substring(prefix.Length) : name);
    }

    public static void WriteEngineVersion(string toolsDirectory, EngineKind kind, string version)
    {
        string file = Path.Combine(toolsDirectory, "engines.json");
        var versions = new SortedDictionary<string, string>(StringComparer.Ordinal);
        if (File.Exists(file))
        {
            foreach (KeyValuePair<string, object?> pair in Json.Parse(File.ReadAllText(file)).AsObject() ?? new Dictionary<string, object?>())
            {
                if (pair.Value is string value)
                {
                    versions[pair.Key] = value;
                }
            }
        }

        versions[EngineManifest.DirectoryName(kind)] = version;
        string body = string.Join(", ", versions.Select(v => Json.Quote(v.Key) + ": " + Json.Quote(v.Value)));
        File.WriteAllText(file, "{ " + body + " }" + Environment.NewLine);
    }

    // The package records its engine versions in tools\engines.json: { "esbuild": "0.28.2" }.
    public string? GetEngineVersion(EngineKind kind)
    {
        string file = Path.Combine(ToolsDirectory, "engines.json");
        if (!File.Exists(file))
        {
            return null;
        }

        try
        {
            return Json.Parse(File.ReadAllText(file)).AsObject()?.GetString(EngineManifest.DirectoryName(kind));
        }
        catch (Exception ex) when (ex is IOException || ex is FormatException)
        {
            return null;
        }
    }
}

// Finds the WebCondenser.Build package a project references, without evaluating the project.
internal static class NuGetPackageProbe
{
    public const string PackageId = "WebCondenser.Build";

    public static BuildPackage? Find(string projectDirectory)
    {
        try
        {
            return FromAssetsFile(projectDirectory) ?? FromPackagesConfig(projectDirectory);
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is FormatException || ex is System.Xml.XmlException)
        {
            return null;
        }
    }

    // SDK-style projects: read obj\project.assets.json.
    private static BuildPackage? FromAssetsFile(string projectDirectory)
    {
        string assets = Path.Combine(projectDirectory, "obj", "project.assets.json");
        if (!File.Exists(assets))
        {
            return null;
        }

        Dictionary<string, object?>? root = Json.Parse(File.ReadAllText(assets)).AsObject();
        Dictionary<string, object?>? libraries = root?.Get("libraries").AsObject();
        Dictionary<string, object?>? folders = root?.Get("packageFolders").AsObject();
        if (libraries == null || folders == null)
        {
            return null;
        }

        foreach (KeyValuePair<string, object?> library in libraries)
        {
            int slash = library.Key.IndexOf('/');
            if (slash < 0 || !string.Equals(library.Key.Substring(0, slash), PackageId, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string version = library.Key.Substring(slash + 1);
            string? relative = library.Value.AsObject()?.GetString("path");
            if (relative == null)
            {
                continue;
            }

            foreach (string folder in folders.Keys)
            {
                string directory = Path.Combine(folder, relative.Replace('/', Path.DirectorySeparatorChar));
                if (Directory.Exists(directory))
                {
                    return new BuildPackage(directory, version);
                }
            }
        }

        return null;
    }

    // Classic projects: packages.config plus a "packages" folder at or above the project.
    private static BuildPackage? FromPackagesConfig(string projectDirectory)
    {
        string config = Path.Combine(projectDirectory, "packages.config");
        if (!File.Exists(config))
        {
            return null;
        }

        string? version = XDocument.Load(config).Root?
            .Elements("package")
            .Where(e => string.Equals((string?)e.Attribute("id"), PackageId, StringComparison.OrdinalIgnoreCase))
            .Select(e => (string?)e.Attribute("version"))
            .FirstOrDefault();
        if (string.IsNullOrEmpty(version))
        {
            return null;
        }

        string folderName = PackageId + "." + version;
        DirectoryInfo? current = new DirectoryInfo(projectDirectory);
        for (int depth = 0; current != null && depth < 8; depth++, current = current.Parent)
        {
            string? repositoryPath = ReadRepositoryPath(current.FullName);
            foreach (string? packages in new string?[] { repositoryPath, Path.Combine(current.FullName, "packages") })
            {
                if (packages == null)
                {
                    continue;
                }

                string directory = Path.Combine(packages, folderName);
                if (Directory.Exists(directory))
                {
                    return new BuildPackage(directory, version!);
                }
            }
        }

        return null;
    }

    private static string? ReadRepositoryPath(string directory)
    {
        string file = Path.Combine(directory, "nuget.config");
        if (!File.Exists(file))
        {
            return null;
        }

        string? value = XDocument.Load(file).Root?
            .Elements("config")
            .Elements("add")
            .Where(e => string.Equals((string?)e.Attribute("key"), "repositoryPath", StringComparison.OrdinalIgnoreCase))
            .Select(e => (string?)e.Attribute("value"))
            .FirstOrDefault();
        return string.IsNullOrEmpty(value) ? null : Path.GetFullPath(Path.Combine(directory, value!));
    }
}

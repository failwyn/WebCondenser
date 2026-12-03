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
        var full = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var name = Path.GetFileName(full);
        var prefix = NuGetPackageProbe.PackageId + ".";
        return new BuildPackage(full, name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? name.Substring(prefix.Length) : name);
    }

    public static void WriteEngineVersion(string toolsDirectory, EngineKind kind, string version)
    {
        var file = Path.Combine(toolsDirectory, "engines.json");
        var versions = new SortedDictionary<string, string>(StringComparer.Ordinal);
        if (File.Exists(file))
        {
            foreach (var pair in Json.Parse(File.ReadAllText(file)).AsObject() ?? [])
            {
                if (pair.Value is string value)
                {
                    versions[pair.Key] = value;
                }
            }
        }

        versions[EngineInfo.Of(kind).Name] = version;
        var body = string.Join(", ", versions.Select(v => Json.Quote(v.Key) + ": " + Json.Quote(v.Value)));
        File.WriteAllText(file, "{ " + body + " }" + Environment.NewLine);
    }

    // The package records its engine versions in tools\engines.json: { "esbuild": "0.28.2" }.
    public string? GetEngineVersion(EngineKind kind)
    {
        var file = Path.Combine(ToolsDirectory, "engines.json");
        if (!File.Exists(file))
        {
            return null;
        }

        try
        {
            return Json.Parse(File.ReadAllText(file)).AsObject()?.GetString(EngineInfo.Of(kind).Name);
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
        catch (Exception ex) when (FileProblem.Is(ex) || ex is FormatException || ex is System.Xml.XmlException)
        {
            return null;
        }
    }

    // SDK-style projects: read obj\project.assets.json.
    private static BuildPackage? FromAssetsFile(string projectDirectory)
    {
        var assets = Path.Combine(projectDirectory, "obj", "project.assets.json");
        return File.Exists(assets) ? FindLibrary(Json.Parse(File.ReadAllText(assets)).AsObject(), PackageId) : null;
    }

    // The package among the libraries a restore result lists, when its folder is there.
    public static BuildPackage? FindLibrary(Dictionary<string, object?>? root, string packageId)
    {
        var libraries = root?.Get("libraries").AsObject();
        var folders = root?.Get("packageFolders").AsObject();
        if (libraries == null || folders == null)
        {
            return null;
        }

        foreach (var library in libraries)
        {
            var slash = library.Key.IndexOf('/');
            if (slash < 0 || !string.Equals(library.Key.Substring(0, slash), packageId, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var version = library.Key.Substring(slash + 1);
            var relative = library.Value.AsObject()?.GetString("path");
            if (relative == null)
            {
                continue;
            }

            foreach (var folder in folders.Keys)
            {
                var directory = Path.Combine(folder, relative.Replace('/', Path.DirectorySeparatorChar));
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
        var config = Path.Combine(projectDirectory, "packages.config");
        if (!File.Exists(config))
        {
            return null;
        }

        var version = XDocument.Load(config).Root?
            .Elements("package")
            .Where(e => string.Equals((string?)e.Attribute("id"), PackageId, StringComparison.OrdinalIgnoreCase))
            .Select(e => (string?)e.Attribute("version"))
            .FirstOrDefault();
        if (string.IsNullOrEmpty(version))
        {
            return null;
        }

        var folderName = PackageId + "." + version;
        var current = new DirectoryInfo(projectDirectory);
        for (var depth = 0; current != null && depth < 8; depth++, current = current.Parent)
        {
            var repositoryPath = ReadRepositoryPath(current.FullName);
            foreach (var packages in new string?[] { repositoryPath, Path.Combine(current.FullName, "packages") })
            {
                if (packages == null)
                {
                    continue;
                }

                var directory = Path.Combine(packages, folderName);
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
        var file = Path.Combine(directory, "nuget.config");
        if (!File.Exists(file))
        {
            return null;
        }

        var value = XDocument.Load(file).Root?
            .Elements("config")
            .Elements("add")
            .Where(e => string.Equals((string?)e.Attribute("key"), "repositoryPath", StringComparison.OrdinalIgnoreCase))
            .Select(e => (string?)e.Attribute("value"))
            .FirstOrDefault();
        return string.IsNullOrEmpty(value) ? null : Path.GetFullPath(Path.Combine(directory, value!));
    }
}

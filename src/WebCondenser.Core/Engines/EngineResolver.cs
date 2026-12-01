using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using WebCondenser.Internal;

namespace WebCondenser.Engines;

// Finds the engine to run: host path, build package, cache, download, then the embedded copy.
public sealed class EngineResolver
{
    private readonly EngineResolverOptions _options;
    private readonly EngineManifest _manifest;
    private readonly string _cacheDirectory;
    private readonly EngineFiles _files;
    private readonly EngineDownloader _downloader;

    public EngineResolver(EngineResolverOptions? options = null)
        : this(options, EngineManifest.Default)
    {
    }

    internal EngineResolver(EngineResolverOptions? options, EngineManifest manifest)
    {
        _options = options ?? new EngineResolverOptions();
        _manifest = manifest;
        _cacheDirectory = _options.CacheDirectory ?? DefaultCacheDirectory;
        _files = new EngineFiles(manifest, _options.VerifyFiles);
        _downloader = new EngineDownloader(_options, manifest, _cacheDirectory);
    }

    public static string DefaultCacheDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WebCondenser", "tools");

    public static string DefaultVersion(EngineKind kind) => EngineInfo.Of(kind).DefaultVersion;

    public static IReadOnlyList<string> SupportedRuntimeIdentifiers { get; } = new[] { "win-x64", "win-arm64" };

    // The platform this machine's engines are for.
    public static string CurrentRuntimeIdentifier => RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "win-arm64" : "win-x64";

    public string CacheDirectory => _cacheDirectory;

    // Highest version first, each version once.
    public static IReadOnlyList<string> NewestFirst(IEnumerable<string> versions) => EngineManifest.NewestFirst(versions);

    // Versions that need no lookup: the default, those with a built-in hash and those in the cache. Newest first.
    public IReadOnlyList<string> GetLocalVersions(EngineKind kind)
    {
        string[] rids = GetRuntimeIdentifiers();
        var versions = new List<string> { EngineInfo.Of(kind).DefaultVersion };
        versions.AddRange(_manifest.Versions(kind, rids));
        versions.AddRange(GetCachedVersions(kind));
        return EngineManifest.NewestFirst(versions);
    }

    // The versions that are in the cache for this machine, newest first.
    public IReadOnlyList<string> GetCachedVersions(EngineKind kind)
    {
        string[] rids = GetRuntimeIdentifiers();
        string folder = Path.Combine(_cacheDirectory, EngineInfo.Of(kind).Name);
        if (!Directory.Exists(folder))
        {
            return Array.Empty<string>();
        }

        return EngineManifest.NewestFirst(Directory.GetDirectories(folder)
            .Select(d => Path.GetFileName(d))
            .Where(v => EngineManifest.IsValidVersion(v) && rids.Any(rid => EngineInfo.Of(kind).IsComplete(Path.Combine(folder, v, rid)))));
    }

    // Deletes one version of an engine from the cache, every platform of it. Returns the bytes freed; zero when it was not there.
    public long RemoveFromCache(EngineKind kind, string version)
    {
        if (!EngineManifest.IsValidVersion(version))
        {
            throw new EngineResolutionException($"'{version}' is not a valid engine version.");
        }

        string folder = Path.Combine(_cacheDirectory, EngineInfo.Of(kind).Name, version);
        if (!Directory.Exists(folder))
        {
            return 0;
        }

        string[] files = Directory.GetFiles(folder, "*", SearchOption.AllDirectories);
        long bytes = files.Sum(f => new FileInfo(f).Length);

        // Renamed first: that fails while a file is in use, and leaves the version whole.
        string aside = folder + ".removing";
        if (Directory.Exists(aside))
        {
            Directory.Delete(aside, recursive: true);
        }

        Directory.Move(folder, aside);
        EngineFiles.Forget(files);
        Directory.Delete(aside, recursive: true);
        return bytes;
    }

    // Released versions from the mirror or npmjs.org, newest first, without pre-releases.
    public async Task<IReadOnlyList<string>> GetPublishedVersionsAsync(EngineKind kind, CancellationToken cancellationToken = default)
    {
        CheckSettings();
        return await _downloader.GetPublishedVersionsAsync(kind, GetRuntimeIdentifiers()[0], cancellationToken).ConfigureAwait(false);
    }

    // Puts one engine build in the cache, downloading it when it is not there yet.
    public async Task<EngineLocation> InstallAsync(
        EngineKind kind,
        string? version = null,
        string? runtimeIdentifier = null,
        CancellationToken cancellationToken = default)
    {
        CheckSettings();
        version ??= EngineInfo.Of(kind).DefaultVersion;
        if (!EngineManifest.IsValidVersion(version))
        {
            throw new EngineResolutionException($"'{version}' is not a valid engine version.");
        }

        string rid = runtimeIdentifier ?? GetRuntimeIdentifiers()[0];
        if (!SupportedRuntimeIdentifiers.Contains(rid))
        {
            throw new EngineResolutionException($"'{rid}' is not a supported platform; use {string.Join(" or ", SupportedRuntimeIdentifiers)}.");
        }

        string folder = Path.Combine(_cacheDirectory, EngineInfo.Of(kind).Name, version, rid);
        if (EngineInfo.Of(kind).IsComplete(folder))
        {
            _files.Check(kind, folder, version, rid, FromCache(folder));
            return new EngineLocation(kind, Path.Combine(folder, EngineInfo.Of(kind).Executable), version, EngineSource.Cache);
        }

        string path = await _downloader.DownloadAsync(kind, version, rid, cancellationToken).ConfigureAwait(false);
        return new EngineLocation(kind, path, version, EngineSource.Download);
    }

    // Copies an engine into a tools folder laid out as the build package carries it.
    public async Task<EngineLocation> ExportAsync(
        EngineKind kind,
        string toolsDirectory,
        string? version = null,
        string? runtimeIdentifier = null,
        CancellationToken cancellationToken = default)
    {
        EngineLocation installed = await InstallAsync(kind, version, runtimeIdentifier, cancellationToken).ConfigureAwait(false);
        string name = EngineInfo.Of(kind).Name;
        string executable = EngineInfo.Of(kind).Executable;
        string source = installed.Path.Substring(0, installed.Path.Length - executable.Length - 1);
        string rid = Path.GetFileName(source);
        string tools = Path.GetFullPath(toolsDirectory);
        string target = Path.Combine(tools, name, rid);

        if (Directory.Exists(target))
        {
            Directory.Delete(target, recursive: true);
        }

        foreach (string relative in EngineInfo.Of(kind).PackagedFiles)
        {
            string file = Path.Combine(source, relative.Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(file))
            {
                string copy = Path.Combine(target, relative.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
                File.Copy(file, copy, overwrite: true);
            }
        }

        string record = Path.Combine(source, EngineFiles.RecordFileName);
        if (File.Exists(record))
        {
            File.Copy(record, Path.Combine(target, EngineFiles.RecordFileName), overwrite: true);
        }

        BuildPackage.WriteEngineVersion(tools, kind, installed.Version!);
        return new EngineLocation(kind, Path.Combine(target, executable), installed.Version, installed.Source);
    }

    public async Task<EngineLocation> ResolveAsync(
        EngineKind kind,
        string? projectDirectory = null,
        string? requestedVersion = null,
        CancellationToken cancellationToken = default)
    {
        CheckSettings();
        if (requestedVersion != null && !EngineManifest.IsValidVersion(requestedVersion))
        {
            throw new EngineResolutionException($"'{requestedVersion}' is not a valid engine version.");
        }

        // A version passed by the host beats the project's pin file.
        string? pinned = requestedVersion;
        if (pinned == null && !string.IsNullOrEmpty(projectDirectory))
        {
            ProjectSettings settings = ProjectSettings.Load(projectDirectory!);
            Diagnostic? problem = settings.Diagnostics.FirstOrDefault(d => d.Severity == DiagnosticSeverity.Error);
            if (problem != null)
            {
                throw new EngineResolutionException($"{ProjectSettings.FileName}: {problem.Message}");
            }

            pinned = settings.GetEngineVersion(kind);
        }

        string name = EngineInfo.Of(kind).Name;
        string executable = EngineInfo.Of(kind).Executable;

        if (_options.ExplicitPaths.TryGetValue(kind, out string? explicitPath) && !string.IsNullOrEmpty(explicitPath))
        {
            if (!File.Exists(explicitPath))
            {
                throw new EngineResolutionException($"The configured {name} path '{explicitPath}' does not exist.");
            }

            return new EngineLocation(kind, Path.GetFullPath(explicitPath), null, EngineSource.Explicit);
        }

        string[] rids = GetRuntimeIdentifiers();
        bool hasPackage = false;

        if (!string.IsNullOrEmpty(_options.PackageDirectory) || !string.IsNullOrEmpty(projectDirectory))
        {
            bool named = !string.IsNullOrEmpty(_options.PackageDirectory);
            BuildPackage? package = named ? BuildPackage.At(_options.PackageDirectory!) : NuGetPackageProbe.Find(projectDirectory!);
            if (package != null)
            {
                hasPackage = true;

                // The package's engine is used unless the project pins a different version.
                string? packageVersion = package.GetEngineVersion(kind);
                if (pinned == null || pinned == packageVersion)
                {
                    foreach (string rid in rids)
                    {
                        string folder = Path.Combine(package.ToolsDirectory, name, rid);
                        if (!EngineInfo.Of(kind).IsComplete(folder))
                        {
                            continue;
                        }

                        // A package found through the project's own files runs only an engine this release has hashes for.
                        if (named || !_options.VerifyFiles || _files.IsKnown(kind, packageVersion, rid))
                        {
                            _files.Check(kind, folder, packageVersion, rid, $"Restore the {NuGetPackageProbe.PackageId} package again.");
                            return new EngineLocation(kind, Path.Combine(folder, executable), packageVersion, EngineSource.NuGetPackage);
                        }

                        if (packageVersion != null && EngineManifest.IsValidVersion(packageVersion))
                        {
                            pinned = packageVersion;
                            _options.Log?.Invoke(
                                $"The project's {NuGetPackageProbe.PackageId} {package.Version} package carries {name} {packageVersion}, which this release has no hashes for, so it is not run from the package. {name} {packageVersion} is taken from the engine cache or downloaded instead.");
                        }
                        else
                        {
                            _options.Log?.Invoke(
                                $"The project's {NuGetPackageProbe.PackageId} {package.Version} package does not say which {name} it carries, so its copy cannot be checked and is not run.");
                        }

                        break;
                    }
                }
                else
                {
                    _options.Log?.Invoke(
                        $"The project pins {name} {pinned}; its {NuGetPackageProbe.PackageId} {package.Version} package carries {packageVersion ?? "an unrecorded version"}. Using {pinned}.");
                }
            }
        }

        string version = pinned ?? EngineInfo.Of(kind).DefaultVersion;
        foreach (string rid in rids)
        {
            string folder = Path.Combine(_cacheDirectory, name, version, rid);
            if (EngineInfo.Of(kind).IsComplete(folder))
            {
                _files.Check(kind, folder, version, rid, FromCache(folder));
                return new EngineLocation(kind, Path.Combine(folder, executable), version, EngineSource.Cache);
            }
        }

        EngineResolutionException? downloadError = null;
        if (_options.AllowDownload)
        {
            try
            {
                string path = await _downloader.DownloadAsync(kind, version, rids[0], cancellationToken).ConfigureAwait(false);
                return new EngineLocation(kind, path, version, EngineSource.Download);
            }
            catch (EngineResolutionException ex)
            {
                downloadError = ex;
            }
        }

        if (!string.IsNullOrEmpty(_options.EmbeddedDirectory))
        {
            foreach (string rid in rids)
            {
                string folder = Path.Combine(_options.EmbeddedDirectory!, name, rid);
                if (EngineInfo.Of(kind).IsComplete(folder))
                {
                    _files.Check(kind, folder, null, rid, "Install the extension again.");
                    if (downloadError != null)
                    {
                        _options.Log?.Invoke(downloadError.Message);
                    }

                    _options.Log?.Invoke($"{name} {version} is not available; using the copy shipped with the extension. Output may differ from the build server.");
                    return new EngineLocation(kind, Path.Combine(folder, executable), null, EngineSource.Embedded);
                }
            }
        }

        string reason = downloadError != null
            ? " " + downloadError.Message
            : _options.AllowDownload ? string.Empty : " Downloads are turned off.";
        string expected = Path.Combine(_cacheDirectory, name, version, rids[0]);
        string advice = hasPackage
            ? $"Put the engine in '{expected}'."
            : $"Reference the {NuGetPackageProbe.PackageId} package in the project, or put the engine in '{expected}'.";
        throw new EngineResolutionException(
            $"{name} {version} was not found.{reason} {advice}",
            (Exception?)downloadError ?? new FileNotFoundException(executable))
        {
            NotPresent = downloadError == null,
        };
    }

    private static string[] GetRuntimeIdentifiers()
    {
        if (!PathUtil.IsWindows)
        {
            throw new EngineResolutionException("Engines are only available for Windows in this version.");
        }

        // Windows on ARM can also run the x64 build.
        return CurrentRuntimeIdentifier == "win-x64" ? new[] { "win-x64" } : new[] { CurrentRuntimeIdentifier, "win-x64" };
    }

    private static string FromCache(string folder) =>
        $"Delete the folder '{folder}', or remove this version in the extension's settings window, and it is fetched again.";

    private void CheckSettings()
    {
        if (_options.SettingsProblem != null)
        {
            throw new EngineResolutionException(_options.SettingsProblem);
        }
    }
}
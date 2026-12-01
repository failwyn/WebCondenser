using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using WebCondenser.Internal;

namespace WebCondenser.Engines;

// Finds the engine to run: host path, build package, cache, download, then the embedded copy.
public sealed class EngineResolver
{
    private const string NpmRegistry = "https://registry.npmjs.org";
    private const long MaxDownloadBytes = 64L * 1024 * 1024;
    private const long MaxEngineBytes = 256L * 1024 * 1024;
    private const string RecordFileName = "webcondenser-engine.json";

    private static readonly ConcurrentDictionary<string, KeyValuePair<string, string>> Hashed =
        new ConcurrentDictionary<string, KeyValuePair<string, string>>(StringComparer.OrdinalIgnoreCase);

    private readonly EngineResolverOptions _options;
    private readonly EngineManifest _manifest;
    private readonly string _cacheDirectory;

    public EngineResolver(EngineResolverOptions? options = null)
        : this(options, EngineManifest.Default)
    {
    }

    internal EngineResolver(EngineResolverOptions? options, EngineManifest manifest)
    {
        _options = options ?? new EngineResolverOptions();
        _manifest = manifest;
        _cacheDirectory = _options.CacheDirectory ?? DefaultCacheDirectory;
    }

    public static string DefaultCacheDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WebCondenser", "tools");

    public static string DefaultVersion(EngineKind kind) => EngineManifest.DefaultVersion(kind);

    public static IReadOnlyList<string> SupportedRuntimeIdentifiers { get; } = new[] { "win-x64", "win-arm64" };

    public string CacheDirectory => _cacheDirectory;

    // Highest version first, each version once.
    public static IReadOnlyList<string> NewestFirst(IEnumerable<string> versions) => EngineManifest.NewestFirst(versions);

    // Versions that need no lookup: the default, those with a built-in hash and those in the cache. Newest first.
    public IReadOnlyList<string> GetLocalVersions(EngineKind kind)
    {
        string[] rids = GetRuntimeIdentifiers();
        var versions = new List<string> { EngineManifest.DefaultVersion(kind) };
        versions.AddRange(_manifest.Versions(kind, rids));
        versions.AddRange(GetCachedVersions(kind));
        return EngineManifest.NewestFirst(versions);
    }

    // The versions that are in the cache for this machine, newest first.
    public IReadOnlyList<string> GetCachedVersions(EngineKind kind)
    {
        string[] rids = GetRuntimeIdentifiers();
        string folder = Path.Combine(_cacheDirectory, EngineManifest.DirectoryName(kind));
        if (!Directory.Exists(folder))
        {
            return Array.Empty<string>();
        }

        return EngineManifest.NewestFirst(Directory.GetDirectories(folder)
            .Select(d => Path.GetFileName(d))
            .Where(v => EngineManifest.IsValidVersion(v) && rids.Any(rid => EngineManifest.IsComplete(kind, Path.Combine(folder, v, rid)))));
    }

    // Deletes one version of an engine from the cache, every platform of it. Returns the bytes freed; zero when it was not there.
    public long RemoveFromCache(EngineKind kind, string version)
    {
        if (!EngineManifest.IsValidVersion(version))
        {
            throw new EngineResolutionException($"'{version}' is not a valid engine version.");
        }

        string folder = Path.Combine(_cacheDirectory, EngineManifest.DirectoryName(kind), version);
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
        foreach (string file in files)
        {
            Hashed.TryRemove(file, out _);
        }

        Directory.Delete(aside, recursive: true);
        return bytes;
    }

    // Released versions from the mirror or npmjs.org, newest first, without pre-releases.
    public async Task<IReadOnlyList<string>> GetPublishedVersionsAsync(EngineKind kind, CancellationToken cancellationToken = default)
    {
        CheckSettings();
        string name = EngineManifest.DirectoryName(kind);
        if (!_options.AllowDownload)
        {
            throw new EngineResolutionException($"The versions of {name} were not looked up because downloads are turned off.");
        }

        string package = EngineManifest.PackageName(kind, GetRuntimeIdentifiers()[0]);
        using HttpClient http = CreateClient(TimeSpan.FromSeconds(30));
        http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.npm.install-v1+json");

        Exception? last = null;
        foreach (string registry in Registries())
        {
            var url = new Uri(registry + "/" + package.Replace("/", "%2F"));
            try
            {
                byte[] body = await GetBytesAsync(http, url, cancellationToken).ConfigureAwait(false);
                Dictionary<string, object?>? versions = Json.Parse(System.Text.Encoding.UTF8.GetString(body)).AsObject()?.Get("versions").AsObject();
                if (versions == null)
                {
                    throw new EngineResolutionException($"{url.Host} returned no version list for {package}.");
                }

                return EngineManifest.NewestFirst(versions.Keys.Where(v => EngineManifest.IsValidVersion(v) && v.IndexOf('-') < 0));
            }
            catch (Exception ex) when (ex is HttpRequestException || ex is IOException || ex is FormatException ||
                                       ex is EngineResolutionException || (ex is TaskCanceledException && !cancellationToken.IsCancellationRequested))
            {
                last = ex;
            }
        }

        throw last as EngineResolutionException
            ?? new EngineResolutionException($"The versions of {name} could not be listed: {last?.Message}", last ?? new IOException());
    }

    // Puts one engine build in the cache, downloading it when it is not there yet.
    public async Task<EngineLocation> InstallAsync(
        EngineKind kind,
        string? version = null,
        string? runtimeIdentifier = null,
        CancellationToken cancellationToken = default)
    {
        CheckSettings();
        version ??= EngineManifest.DefaultVersion(kind);
        if (!EngineManifest.IsValidVersion(version))
        {
            throw new EngineResolutionException($"'{version}' is not a valid engine version.");
        }

        string rid = runtimeIdentifier ?? GetRuntimeIdentifiers()[0];
        if (!SupportedRuntimeIdentifiers.Contains(rid))
        {
            throw new EngineResolutionException($"'{rid}' is not a supported platform; use {string.Join(" or ", SupportedRuntimeIdentifiers)}.");
        }

        string folder = Path.Combine(_cacheDirectory, EngineManifest.DirectoryName(kind), version, rid);
        if (EngineManifest.IsComplete(kind, folder))
        {
            CheckFiles(kind, folder, version, rid, FromCache(folder));
            return new EngineLocation(kind, Path.Combine(folder, EngineManifest.ExecutablePath(kind)), version, EngineSource.Cache);
        }

        string path = await DownloadAsync(kind, version, rid, cancellationToken).ConfigureAwait(false);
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
        string name = EngineManifest.DirectoryName(kind);
        string executable = EngineManifest.ExecutablePath(kind);
        string source = installed.Path.Substring(0, installed.Path.Length - executable.Length - 1);
        string rid = Path.GetFileName(source);
        string tools = Path.GetFullPath(toolsDirectory);
        string target = Path.Combine(tools, name, rid);

        if (Directory.Exists(target))
        {
            Directory.Delete(target, recursive: true);
        }

        foreach (string relative in EngineManifest.PackagedFiles(kind))
        {
            string file = Path.Combine(source, relative.Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(file))
            {
                string copy = Path.Combine(target, relative.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
                File.Copy(file, copy, overwrite: true);
            }
        }

        string record = Path.Combine(source, RecordFileName);
        if (File.Exists(record))
        {
            File.Copy(record, Path.Combine(target, RecordFileName), overwrite: true);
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

        string name = EngineManifest.DirectoryName(kind);
        string executable = EngineManifest.ExecutablePath(kind);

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
                        if (!EngineManifest.IsComplete(kind, folder))
                        {
                            continue;
                        }

                        // A package found through the project's own files runs only an engine this release has hashes for.
                        if (named || !_options.VerifyFiles || IsKnown(kind, packageVersion, rid))
                        {
                            CheckFiles(kind, folder, packageVersion, rid, $"Restore the {NuGetPackageProbe.PackageId} package again.");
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

        string version = pinned ?? EngineManifest.DefaultVersion(kind);
        foreach (string rid in rids)
        {
            string folder = Path.Combine(_cacheDirectory, name, version, rid);
            if (EngineManifest.IsComplete(kind, folder))
            {
                CheckFiles(kind, folder, version, rid, FromCache(folder));
                return new EngineLocation(kind, Path.Combine(folder, executable), version, EngineSource.Cache);
            }
        }

        EngineResolutionException? downloadError = null;
        if (_options.AllowDownload)
        {
            try
            {
                string path = await DownloadAsync(kind, version, rids[0], cancellationToken).ConfigureAwait(false);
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
                if (EngineManifest.IsComplete(kind, folder))
                {
                    CheckFiles(kind, folder, null, rid, "Install the extension again.");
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
        return RuntimeInformation.OSArchitecture == Architecture.Arm64
            ? new[] { "win-arm64", "win-x64" }
            : new[] { "win-x64" };
    }

    private async Task<string> DownloadAsync(EngineKind kind, string version, string rid, CancellationToken cancellationToken)
    {
        string name = EngineManifest.DirectoryName(kind);
        EngineRelease? known = _manifest.Find(kind, version, rid);
        string package = known?.Package ?? EngineManifest.PackageName(kind, rid);

        List<string> registries = Registries();
        using HttpClient http = CreateClient(TimeSpan.FromMinutes(5));

        string? integrity = known?.Integrity;
        if (integrity == null)
        {
            // Unknown release: require npm's signature, then consent.
            integrity = await GetSignedIntegrityAsync(http, registries, package, version, cancellationToken).ConfigureAwait(false);
            var request = new EngineDownloadRequest(kind, version, package, TarballUrl(registries[0], package, version));
            if (_options.ConfirmDownload == null || !await _options.ConfirmDownload(request, cancellationToken).ConfigureAwait(false))
            {
                throw new EngineResolutionException($"{name} {version} is not a version this release knows, and downloading it was not approved.");
            }
        }

        Exception? last = null;
        foreach (string registry in registries)
        {
            Uri url = TarballUrl(registry, package, version);
            try
            {
                _options.Log?.Invoke($"Downloading {name} {version} from {url.Host}...");
                byte[] tarball = await GetBytesAsync(http, url, cancellationToken).ConfigureAwait(false);
                if (!MatchesIntegrity(tarball, integrity))
                {
                    throw new EngineResolutionException($"The download of {name} {version} from {url.Host} does not match its expected hash and was discarded.");
                }

                Dictionary<string, byte[]> files = TarReader.ExtractFiles(tarball, EngineManifest.ArchiveRoot(kind), MaxEngineBytes);
                string[] missing = EngineManifest.RequiredFiles(kind).Where(f => !files.ContainsKey(f)).ToArray();
                if (missing.Length > 0)
                {
                    throw new EngineResolutionException($"The {package} package does not contain {string.Join(", ", missing)}.");
                }

                return Store(kind, version, rid, files);
            }
            catch (Exception ex) when (ex is HttpRequestException || ex is IOException || ex is InvalidDataException ||
                                       ex is EngineResolutionException || (ex is TaskCanceledException && !cancellationToken.IsCancellationRequested))
            {
                last = ex;
            }
        }

        throw last as EngineResolutionException
            ?? new EngineResolutionException($"{name} {version} could not be downloaded: {last?.Message}", last ?? new IOException());
    }

    // The mirror, when one is set, and then npmjs.org.
    private List<string> Registries()
    {
        var registries = new List<string>();
        if (!string.IsNullOrWhiteSpace(_options.MirrorUrl))
        {
            if (!UserSettings.IsValidMirrorUrl(_options.MirrorUrl!))
            {
                throw new EngineResolutionException($"The mirror URL '{_options.MirrorUrl}' is not a valid http(s) address.");
            }

            registries.Add(_options.MirrorUrl!.TrimEnd('/'));
        }

        registries.Add(NpmRegistry);
        return registries;
    }

    private HttpClient CreateClient(TimeSpan timeout)
    {
        HttpClient http = _options.HttpHandler != null ? new HttpClient(_options.HttpHandler, disposeHandler: false) : new HttpClient();
        http.Timeout = _options.RequestTimeout ?? timeout;
        http.DefaultRequestHeaders.UserAgent.ParseAdd("WebCondenser");
        return http;
    }

    private bool IsKnown(EngineKind kind, string? version, string rid) =>
        version != null && _manifest.Find(kind, version, rid)?.Files.Count > 0;

    private static string FromCache(string folder) =>
        $"Delete the folder '{folder}', or remove this version in the extension's settings window, and it is fetched again.";

    // Fails when a file of the engine is not the one this release knows, or the one noted when it was downloaded.
    private void CheckFiles(EngineKind kind, string folder, string? version, string rid, string remedy)
    {
        if (!_options.VerifyFiles)
        {
            return;
        }

        IReadOnlyDictionary<string, string>? expected = version == null ? null : _manifest.Find(kind, version, rid)?.Files;
        if (expected == null || expected.Count == 0)
        {
            expected = ReadRecord(folder);
        }

        if (expected == null)
        {
            return;
        }

        foreach (KeyValuePair<string, string> file in expected)
        {
            string path = Path.Combine(folder, file.Key.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(path) || !string.Equals(HashOf(path), file.Value, StringComparison.OrdinalIgnoreCase))
            {
                string name = EngineManifest.DirectoryName(kind) + (version == null ? string.Empty : " " + version);
                throw new EngineResolutionException($"{name} was not run: '{path}' is not the file that was published. {remedy}") { FileMismatch = true };
            }
        }
    }

    // The hashes noted beside an engine when it was downloaded; null when there are none.
    private static IReadOnlyDictionary<string, string>? ReadRecord(string folder)
    {
        string file = Path.Combine(folder, RecordFileName);
        if (!File.Exists(file))
        {
            return null;
        }

        try
        {
            Dictionary<string, object?>? files = Json.Parse(File.ReadAllText(file)).AsObject()?.Get("files").AsObject();
            return files?.Where(p => p.Value is string).ToDictionary(p => p.Key, p => (string)p.Value!, StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is FormatException)
        {
            return null;
        }
    }

    // SHA-256 of a file, worked out again only when its size or time has changed.
    private static string HashOf(string path)
    {
        var info = new FileInfo(path);
        string state = info.Length + "|" + info.LastWriteTimeUtc.Ticks;
        if (Hashed.TryGetValue(path, out KeyValuePair<string, string> known) && known.Key == state)
        {
            return known.Value;
        }

        string hash;
        using (SHA256 sha = SHA256.Create())
        using (FileStream stream = File.OpenRead(path))
        {
            hash = BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", string.Empty).ToLowerInvariant();
        }

        Hashed[path] = new KeyValuePair<string, string>(state, hash);
        return hash;
    }

    private static string Hex(byte[] content)
    {
        using SHA256 sha = SHA256.Create();
        return BitConverter.ToString(sha.ComputeHash(content)).Replace("-", string.Empty).ToLowerInvariant();
    }

    private void CheckSettings()
    {
        if (_options.SettingsProblem != null)
        {
            throw new EngineResolutionException(_options.SettingsProblem);
        }
    }

    private static async Task<string> GetSignedIntegrityAsync(HttpClient http, List<string> registries, string package, string version, CancellationToken cancellationToken)
    {
        Exception? last = null;
        foreach (string registry in registries)
        {
            var url = new Uri(registry + "/" + package.Replace("/", "%2F") + "/" + version);
            try
            {
                byte[] body = await GetBytesAsync(http, url, cancellationToken).ConfigureAwait(false);
                Dictionary<string, object?>? dist = Json.Parse(System.Text.Encoding.UTF8.GetString(body)).AsObject()?.Get("dist").AsObject();
                string? integrity = dist?.GetString("integrity");
                List<KeyValuePair<string, string>> signatures = (dist?.Get("signatures").AsArray() ?? new List<object?>())
                    .Select(s => s.AsObject())
                    .Where(s => s != null && s.GetString("keyid") != null && s.GetString("sig") != null)
                    .Select(s => new KeyValuePair<string, string>(s!.GetString("keyid")!, s!.GetString("sig")!))
                    .ToList();

                if (integrity == null || !integrity.StartsWith("sha512-", StringComparison.Ordinal))
                {
                    throw new EngineResolutionException($"{url.Host} returned no usable hash for {package} {version}.");
                }

                DateTime? published = NpmSignature.NeedsPublishTime(signatures)
                    ? await GetPublishTimeAsync(http, registry, package, version, cancellationToken).ConfigureAwait(false)
                    : null;
                if (!NpmSignature.Verify(package, version, integrity, signatures, published))
                {
                    throw new EngineResolutionException($"{package} {version} from {url.Host} carries no valid npm registry signature.");
                }

                return integrity;
            }
            catch (Exception ex) when (ex is HttpRequestException || ex is IOException || ex is FormatException ||
                                       ex is EngineResolutionException || (ex is TaskCanceledException && !cancellationToken.IsCancellationRequested))
            {
                last = ex;
            }
        }

        throw last as EngineResolutionException
            ?? new EngineResolutionException($"{package} {version} could not be verified: {last?.Message}", last ?? new IOException());
    }

    // When the registry says a version was published; null when it does not say.
    private static async Task<DateTime?> GetPublishTimeAsync(HttpClient http, string registry, string package, string version, CancellationToken cancellationToken)
    {
        var url = new Uri(registry + "/" + package.Replace("/", "%2F"));
        byte[] body = await GetBytesAsync(http, url, cancellationToken).ConfigureAwait(false);
        string? time = Json.Parse(System.Text.Encoding.UTF8.GetString(body)).AsObject()?.Get("time").AsObject()?.GetString(version);
        return DateTime.TryParse(time, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTime published)
            ? published
            : (DateTime?)null;
    }

    private static Uri TarballUrl(string registry, string package, string version)
    {
        // npm serves @scope/name at <registry>/@scope/name/-/name-<version>.tgz.
        string unscoped = package.Substring(package.LastIndexOf('/') + 1);
        return new Uri(registry + "/" + package + "/-/" + unscoped + "-" + version + ".tgz");
    }

    private static async Task<byte[]> GetBytesAsync(HttpClient http, Uri url, CancellationToken cancellationToken)
    {
        // The client's own timeout ends with the response headers; this one covers the body too.
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(http.Timeout);
        try
        {
            using HttpResponseMessage response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, limit.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                throw new HttpRequestException($"{url.Host} responded {(int)response.StatusCode} for {url.AbsolutePath}.");
            }

            if (response.Content.Headers.ContentLength > MaxDownloadBytes)
            {
                throw new IOException("The download is larger than expected.");
            }

            using Stream stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
            using var buffer = new MemoryStream();
            var chunk = new byte[81920];
            int read;
            while ((read = await stream.ReadAsync(chunk, 0, chunk.Length, limit.Token).ConfigureAwait(false)) > 0)
            {
                buffer.Write(chunk, 0, read);
                if (buffer.Length > MaxDownloadBytes)
                {
                    throw new IOException("The download is larger than expected.");
                }
            }

            return buffer.ToArray();
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new IOException($"{url.Host} did not finish answering in time.");
        }
    }

    private static bool MatchesIntegrity(byte[] data, string integrity)
    {
        const string Prefix = "sha512-";
        if (!integrity.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return false;
        }

        using SHA512 sha = SHA512.Create();
        return Convert.ToBase64String(sha.ComputeHash(data)) == integrity.Substring(Prefix.Length);
    }

    private string Store(EngineKind kind, string version, string rid, Dictionary<string, byte[]> files)
    {
        string target = Path.Combine(_cacheDirectory, EngineManifest.DirectoryName(kind), version, rid);
        string executable = Path.Combine(target, EngineManifest.ExecutablePath(kind));

        // Unpack beside the target, then rename.
        string staging = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        foreach (KeyValuePair<string, byte[]> file in files)
        {
            string path = Path.Combine(staging, file.Key.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, file.Value);
        }

        // Noted now, while the download is known to be genuine, and checked each time the engine is used.
        IEnumerable<string> hashes = EngineManifest.RequiredFiles(kind).Where(files.ContainsKey).Select(f => Json.Quote(f) + ": " + Json.Quote(Hex(files[f])));
        File.WriteAllText(Path.Combine(staging, RecordFileName), "{ \"version\": " + Json.Quote(version) + ", \"files\": { " + string.Join(", ", hashes) + " } }" + Environment.NewLine);

        try
        {
            if (Directory.Exists(target) && !EngineManifest.IsComplete(kind, target))
            {
                Directory.Delete(target, recursive: true);
            }

            Directory.Move(staging, target);
        }
        catch (IOException) when (EngineManifest.IsComplete(kind, target))
        {
            Directory.Delete(staging, recursive: true);
        }

        return executable;
    }
}
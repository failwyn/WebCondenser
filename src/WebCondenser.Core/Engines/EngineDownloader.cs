using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using WebCondenser.Internal;

namespace WebCondenser.Engines;

// Fetches engines from the mirror or npmjs.org into the cache, keeping only what matches a hash that can be trusted.
internal sealed class EngineDownloader
{
    private const string NpmRegistry = "https://registry.npmjs.org";
    private const long MaxDownloadBytes = 64L * 1024 * 1024;
    private const long MaxEngineBytes = 256L * 1024 * 1024;

    private readonly EngineResolverOptions _options;
    private readonly EngineManifest _manifest;
    private readonly string _cacheDirectory;

    public EngineDownloader(EngineResolverOptions options, EngineManifest manifest, string cacheDirectory)
    {
        _options = options;
        _manifest = manifest;
        _cacheDirectory = cacheDirectory;
    }

    // Released versions, newest first, without pre-releases.
    public async Task<IReadOnlyList<string>> GetPublishedVersionsAsync(EngineKind kind, string rid, CancellationToken cancellationToken)
    {
        string name = EngineInfo.Of(kind).Name;
        if (!_options.AllowDownload)
        {
            throw new EngineResolutionException($"The versions of {name} were not looked up because downloads are turned off.");
        }

        string package = EngineInfo.Of(kind).PackageName(rid);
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
            catch (Exception ex) when (IsFailedRequest(ex, cancellationToken) || ex is FormatException)
            {
                last = ex;
            }
        }

        throw last as EngineResolutionException
            ?? new EngineResolutionException($"The versions of {name} could not be listed: {last?.Message}", last ?? new IOException());
    }

    // Downloads one engine build into the cache and returns the program to start.
    public async Task<string> DownloadAsync(EngineKind kind, string version, string rid, CancellationToken cancellationToken)
    {
        string name = EngineInfo.Of(kind).Name;
        EngineRelease? known = _manifest.Find(kind, version, rid);
        string package = known?.Package ?? EngineInfo.Of(kind).PackageName(rid);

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

                Dictionary<string, byte[]> files = TarReader.ExtractFiles(tarball, EngineInfo.Of(kind).ArchiveRoot, MaxEngineBytes);
                string[] missing = EngineInfo.Of(kind).RequiredFiles.Where(f => !files.ContainsKey(f)).ToArray();
                if (missing.Length > 0)
                {
                    throw new EngineResolutionException($"The {package} package does not contain {string.Join(", ", missing)}.");
                }

                return Store(kind, version, rid, files);
            }
            catch (Exception ex) when (IsFailedRequest(ex, cancellationToken) || ex is InvalidDataException)
            {
                last = ex;
            }
        }

        throw last as EngineResolutionException
            ?? new EngineResolutionException($"{name} {version} could not be downloaded: {last?.Message}", last ?? new IOException());
    }

    // A source that did not deliver, which leaves the next one to try.
    private static bool IsFailedRequest(Exception ex, CancellationToken cancellationToken) =>
        ex is HttpRequestException || ex is IOException || ex is EngineResolutionException ||
        (ex is TaskCanceledException && !cancellationToken.IsCancellationRequested);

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
            catch (Exception ex) when (IsFailedRequest(ex, cancellationToken) || ex is FormatException)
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
        string target = Path.Combine(_cacheDirectory, EngineInfo.Of(kind).Name, version, rid);
        string executable = Path.Combine(target, EngineInfo.Of(kind).Executable);

        // Unpack beside the target, then rename.
        string staging = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        foreach (KeyValuePair<string, byte[]> file in files)
        {
            string path = Path.Combine(staging, file.Key.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, file.Value);
        }

        File.WriteAllText(Path.Combine(staging, EngineFiles.RecordFileName), EngineFiles.Record(kind, version, files));

        try
        {
            if (Directory.Exists(target) && !EngineInfo.Of(kind).IsComplete(target))
            {
                Directory.Delete(target, recursive: true);
            }

            Directory.Move(staging, target);
        }
        catch (IOException) when (EngineInfo.Of(kind).IsComplete(target))
        {
            Directory.Delete(staging, recursive: true);
        }

        return executable;
    }
}

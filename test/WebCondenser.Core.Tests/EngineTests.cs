using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using WebCondenser.Engines;

namespace WebCondenser.Tests;

[TestClass]
public class EngineTests
{
    // Published by registry.npmjs.org for @esbuild/win32-x64 0.28.2.
    private const string RealPackage = "@esbuild/win32-x64";
    private const string RealVersion = "0.28.2";
    private const string RealIntegrity = "sha512-5ebpxr3nWMzrL/rnUI755Jkuee0bHL/Gq0WTF9lvcpv73wAp5eu8MfBUgWK9bhWvZjj7yX8etf/8tI8Ney695g==";
    private const string RealKeyId = "SHA256:DhQ8wR5APBvFHLF/+Tc+AYvPOdTpcIDqOhxsBHRwC7U";
    private const string RealSignature = "MEUCIQCvMbnEGYMw4gc+GriY8NlPna2De2O/zCMEUe4RMSF2VAIgS+u3R+REjPY2C/uzQWmD/e2u5XAKDKES9lWl1mKaYws=";

    private static readonly byte[] FakeExecutable = Encoding.ASCII.GetBytes("MZ-not-really-an-executable");

    private static KeyValuePair<string, string>[] Signatures(string keyId, string signature) =>
        new[] { new KeyValuePair<string, string>(keyId, signature) };

    private static string Integrity(byte[] data)
    {
        using SHA512 sha = SHA512.Create();
        return "sha512-" + Convert.ToBase64String(sha.ComputeHash(data));
    }

    private static string Rid => System.Runtime.InteropServices.RuntimeInformation.OSArchitecture == System.Runtime.InteropServices.Architecture.Arm64
        ? "win-arm64"
        : "win-x64";

    private static string PackageFor(string rid) => rid == "win-arm64" ? "@esbuild/win32-arm64" : "@esbuild/win32-x64";

    [TestMethod]
    public void A_real_registry_signature_verifies()
    {
        Assert.IsTrue(NpmSignature.Verify(RealPackage, RealVersion, RealIntegrity, Signatures(RealKeyId, RealSignature)));
    }

    [TestMethod]
    public void A_signature_does_not_cover_a_different_hash_version_or_package()
    {
        string otherHash = "sha512-" + Convert.ToBase64String(new byte[64]);

        Assert.IsFalse(NpmSignature.Verify(RealPackage, RealVersion, otherHash, Signatures(RealKeyId, RealSignature)));
        Assert.IsFalse(NpmSignature.Verify(RealPackage, "0.28.3", RealIntegrity, Signatures(RealKeyId, RealSignature)));
        Assert.IsFalse(NpmSignature.Verify("@esbuild/win32-arm64", RealVersion, RealIntegrity, Signatures(RealKeyId, RealSignature)));
    }

    // Published by registry.npmjs.org for @esbuild/win32-x64 0.21.5, on 2024-06-09, with the key it retired on 2025-01-29.
    private const string OlderVersion = "0.21.5";
    private const string OlderIntegrity = "sha512-tQd/1efJuzPC6rCFwEvLtci/xNFcTZknmXs98FYDfGE4wP9ClFV98nyKrzJKVPMhdDnjzLhdUyMX4PsQAPjwIw==";
    private const string RetiredKeyId = "SHA256:jl3bwswu80PjjokCgh0o2w5c2U4LhQAE57gj9cz1kzA";
    private const string OlderSignature = "MEUCIGzbo9qCJMyjtNOa7usL73UQNWJjnXxdy/iCPWn8KMZWAiEAuJ1dlQCAeKYk98ablrtmKpm8CBezvhzXWRaQKif5crM=";

    [TestMethod]
    public void A_retired_key_stands_only_for_versions_published_before_it_was_retired()
    {
        KeyValuePair<string, string>[] signed = Signatures(RetiredKeyId, OlderSignature);
        var before = new DateTime(2024, 6, 9, 21, 16, 43, DateTimeKind.Utc);
        var after = new DateTime(2025, 2, 1, 0, 0, 0, DateTimeKind.Utc);

        Assert.IsTrue(NpmSignature.NeedsPublishTime(signed));
        Assert.IsFalse(NpmSignature.NeedsPublishTime(Signatures(RealKeyId, RealSignature)));
        Assert.IsFalse(NpmSignature.NeedsPublishTime(Signatures("SHA256:someone-else", OlderSignature)));
        Assert.IsTrue(NpmSignature.Verify(RealPackage, OlderVersion, OlderIntegrity, signed, before));
        Assert.IsFalse(NpmSignature.Verify(RealPackage, OlderVersion, OlderIntegrity, signed, after));
        Assert.IsFalse(NpmSignature.Verify(RealPackage, OlderVersion, OlderIntegrity, signed), "no date, no trust");
        Assert.IsFalse(NpmSignature.Verify(RealPackage, "0.21.4", OlderIntegrity, signed, before));
    }

    [TestMethod]
    [DataRow("2024-06-09T21:16:43.000Z", true)]
    [DataRow("2025-06-09T21:16:43.000Z", false)]
    [DataRow(null, false)]
    public async Task An_older_version_is_offered_when_the_registry_dates_it_before_the_key_was_retired(string? published, bool offered)
    {
        if (Rid != "win-x64")
        {
            Assert.Inconclusive("The recorded signature is for the x64 package.");
        }

        using var temp = new TempDir();
        string version = "{ \"dist\": { \"integrity\": \"" + OlderIntegrity + "\", \"signatures\": [ { \"keyid\": \"" + RetiredKeyId + "\", \"sig\": \"" + OlderSignature + "\" } ] } }";
        string package = published == null ? "{ \"name\": \"" + RealPackage + "\" }" : "{ \"time\": { \"" + OlderVersion + "\": \"" + published + "\" } }";
        bool asked = false;
        var options = new EngineResolverOptions
        {
            CacheDirectory = temp.File("cache"),
            HttpHandler = new FakeHttpHandler(uri =>
                uri.AbsolutePath.EndsWith(".tgz", StringComparison.Ordinal) ? FakeHttpHandler.Bytes(TarBuilder.Create(("package/esbuild.exe", FakeExecutable)))
                : uri.AbsolutePath.EndsWith("/" + OlderVersion, StringComparison.Ordinal) ? FakeHttpHandler.Bytes(Encoding.UTF8.GetBytes(version))
                : FakeHttpHandler.Bytes(Encoding.UTF8.GetBytes(package))),
            ConfirmDownload = (_, _) =>
            {
                asked = true;
                return Task.FromResult(false);
            },
        };

        EngineResolutionException error = await Assert.ThrowsExactlyAsync<EngineResolutionException>(
            () => new EngineResolver(options, new EngineManifest(new EngineRelease[0])).ResolveAsync(EngineKind.Esbuild, requestedVersion: OlderVersion));

        Assert.AreEqual(offered, asked);
        StringAssert.Contains(error.Message, offered ? "was not approved" : "no valid npm registry signature");
    }

    [TestMethod]
    public void Unknown_keys_and_garbage_signatures_are_rejected()
    {
        Assert.IsFalse(NpmSignature.Verify(RealPackage, RealVersion, RealIntegrity, Signatures("SHA256:someone-else", RealSignature)));
        Assert.IsFalse(NpmSignature.Verify(RealPackage, RealVersion, RealIntegrity, Signatures(RealKeyId, "not base64!")));
        Assert.IsFalse(NpmSignature.Verify(RealPackage, RealVersion, RealIntegrity, Signatures(RealKeyId, Convert.ToBase64String(new byte[70]))));
        Assert.IsFalse(NpmSignature.Verify(RealPackage, RealVersion, RealIntegrity, new KeyValuePair<string, string>[0]));
    }

    [TestMethod]
    public void A_file_is_read_out_of_a_tarball()
    {
        byte[] big = Enumerable.Range(0, 5000).Select(i => (byte)i).ToArray();
        byte[] tarball = TarBuilder.Create(
            ("package/package.json", Encoding.ASCII.GetBytes("{}")),
            ("package/esbuild.exe", big),
            ("package/README.md", Encoding.ASCII.GetBytes("readme")));

        CollectionAssert.AreEqual(big, TarReader.ExtractFile(tarball, "package/esbuild.exe", 1 << 20));
        Assert.IsNull(TarReader.ExtractFile(tarball, "package/missing.exe", 1 << 20));
        Assert.ThrowsExactly<InvalidDataException>(() => TarReader.ExtractFile(tarball, "package/esbuild.exe", 100));
    }

    [TestMethod]
    public async Task A_host_supplied_path_wins()
    {
        using var temp = new TempDir();
        string path = temp.Write("custom/esbuild.exe", "x");
        var options = new EngineResolverOptions { CacheDirectory = temp.File("cache"), AllowDownload = false };
        options.ExplicitPaths[EngineKind.Esbuild] = path;

        EngineLocation location = await new EngineResolver(options).ResolveAsync(EngineKind.Esbuild);

        Assert.AreEqual(EngineSource.Explicit, location.Source);
        Assert.AreEqual(path, location.Path);
    }

    [TestMethod]
    public async Task The_cache_is_used_without_touching_the_network()
    {
        using var temp = new TempDir();
        string cached = temp.Write($"cache/esbuild/0.28.2/{Rid}/esbuild.exe", "x");
        var handler = new FakeHttpHandler(_ => throw new InvalidOperationException("no network expected"));
        var options = new EngineResolverOptions { CacheDirectory = temp.File("cache"), HttpHandler = handler, VerifyFiles = false };

        EngineLocation location = await new EngineResolver(options).ResolveAsync(EngineKind.Esbuild);

        Assert.AreEqual(EngineSource.Cache, location.Source);
        Assert.AreEqual(cached, location.Path);
        Assert.AreEqual("0.28.2", location.Version);
        Assert.AreEqual(0, handler.Requests);
    }

    [TestMethod]
    public async Task A_known_release_is_downloaded_checked_and_cached()
    {
        using var temp = new TempDir();
        byte[] tarball = TarBuilder.Create(("package/esbuild.exe", FakeExecutable));
        var manifest = new EngineManifest(new[] { new EngineRelease(EngineKind.Esbuild, "9.9.9", Rid, PackageFor(Rid), Integrity(tarball)) });
        var requested = new List<string>();
        var handler = new FakeHttpHandler(uri =>
        {
            requested.Add(uri.AbsoluteUri);
            return FakeHttpHandler.Bytes(tarball);
        });
        var options = new EngineResolverOptions { CacheDirectory = temp.File("cache"), HttpHandler = handler };
        var resolver = new EngineResolver(options, manifest);

        EngineLocation first = await resolver.ResolveAsync(EngineKind.Esbuild, requestedVersion: "9.9.9");
        EngineLocation second = await resolver.ResolveAsync(EngineKind.Esbuild, requestedVersion: "9.9.9");

        Assert.AreEqual(EngineSource.Download, first.Source);
        CollectionAssert.AreEqual(FakeExecutable, File.ReadAllBytes(first.Path));
        Assert.AreEqual(temp.File($"cache/esbuild/9.9.9/{Rid}/esbuild.exe"), first.Path);
        Assert.AreEqual(EngineSource.Cache, second.Source);
        string unscoped = PackageFor(Rid).Substring(PackageFor(Rid).IndexOf('/') + 1);
        CollectionAssert.AreEqual(new[] { $"https://registry.npmjs.org/{PackageFor(Rid)}/-/{unscoped}-9.9.9.tgz" }, requested);
    }

    [TestMethod]
    public async Task A_download_that_does_not_match_its_hash_is_discarded()
    {
        using var temp = new TempDir();
        byte[] tarball = TarBuilder.Create(("package/esbuild.exe", FakeExecutable));
        byte[] tampered = TarBuilder.Create(("package/esbuild.exe", Encoding.ASCII.GetBytes("MZ-something-else-entirely")));
        var manifest = new EngineManifest(new[] { new EngineRelease(EngineKind.Esbuild, "9.9.9", Rid, PackageFor(Rid), Integrity(tarball)) });
        var options = new EngineResolverOptions { CacheDirectory = temp.File("cache"), HttpHandler = new FakeHttpHandler(_ => FakeHttpHandler.Bytes(tampered)) };

        EngineResolutionException error = await Assert.ThrowsExactlyAsync<EngineResolutionException>(
            () => new EngineResolver(options, manifest).ResolveAsync(EngineKind.Esbuild, requestedVersion: "9.9.9"));

        StringAssert.Contains(error.Message, "does not match its expected hash");
        Assert.IsFalse(Directory.Exists(temp.File("cache")) && Directory.EnumerateFiles(temp.File("cache"), "*", SearchOption.AllDirectories).Any());
    }

    [TestMethod]
    public async Task The_mirror_is_tried_first_and_npm_is_the_fallback()
    {
        using var temp = new TempDir();
        byte[] tarball = TarBuilder.Create(("package/esbuild.exe", FakeExecutable));
        var manifest = new EngineManifest(new[] { new EngineRelease(EngineKind.Esbuild, "9.9.9", Rid, PackageFor(Rid), Integrity(tarball)) });
        var hosts = new List<string>();
        var handler = new FakeHttpHandler(uri =>
        {
            hosts.Add(uri.Host);
            return uri.Host == "mirror.example" ? FakeHttpHandler.NotFound() : FakeHttpHandler.Bytes(tarball);
        });
        var options = new EngineResolverOptions { CacheDirectory = temp.File("cache"), MirrorUrl = "https://mirror.example/npm/", HttpHandler = handler };

        EngineLocation location = await new EngineResolver(options, manifest).ResolveAsync(EngineKind.Esbuild, requestedVersion: "9.9.9");

        CollectionAssert.AreEqual(new[] { "mirror.example", "registry.npmjs.org" }, hosts);
        Assert.AreEqual(EngineSource.Download, location.Source);
    }

    [TestMethod]
    public async Task A_download_that_stops_after_its_headers_gives_up_and_the_next_source_is_tried()
    {
        using var temp = new TempDir();
        byte[] tarball = TarBuilder.Create(("package/esbuild.exe", FakeExecutable));
        var manifest = new EngineManifest(new[] { new EngineRelease(EngineKind.Esbuild, "9.9.9", Rid, PackageFor(Rid), Integrity(tarball)) });
        var hosts = new List<string>();
        var handler = new FakeHttpHandler(uri =>
        {
            hosts.Add(uri.Host);
            return uri.Host == "mirror.example"
                ? new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StreamContent(new StalledStream()) }
                : FakeHttpHandler.Bytes(tarball);
        });
        var options = new EngineResolverOptions
        {
            CacheDirectory = temp.File("cache"),
            MirrorUrl = "https://mirror.example/npm/",
            HttpHandler = handler,
            RequestTimeout = TimeSpan.FromMilliseconds(400),
        };

        EngineLocation location = await new EngineResolver(options, manifest).ResolveAsync(EngineKind.Esbuild, requestedVersion: "9.9.9");

        CollectionAssert.AreEqual(new[] { "mirror.example", "registry.npmjs.org" }, hosts);
        Assert.AreEqual(EngineSource.Download, location.Source);

        var onlyStalled = new EngineResolverOptions
        {
            CacheDirectory = temp.File("other-cache"),
            HttpHandler = new FakeHttpHandler(_ => new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StreamContent(new StalledStream()) }),
            RequestTimeout = TimeSpan.FromMilliseconds(400),
        };
        EngineResolutionException error = await Assert.ThrowsExactlyAsync<EngineResolutionException>(
            () => new EngineResolver(onlyStalled, manifest).ResolveAsync(EngineKind.Esbuild, requestedVersion: "9.9.9"));
        StringAssert.Contains(error.Message, "did not finish answering in time");
    }

    // A response body that never arrives.
    private sealed class StalledStream : Stream
    {
        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, System.Threading.CancellationToken cancellationToken)
        {
            await Task.Delay(System.Threading.Timeout.Infinite, cancellationToken).ConfigureAwait(false);
            return 0;
        }

        public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer, offset, count, default).GetAwaiter().GetResult();

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [TestMethod]
    public async Task An_unknown_version_needs_a_valid_signature_and_consent()
    {
        using var temp = new TempDir();
        string packument = "{ \"name\": \"" + RealPackage + "\", \"version\": \"" + RealVersion + "\", \"dist\": { \"integrity\": \"" + RealIntegrity +
                           "\", \"signatures\": [ { \"keyid\": \"" + RealKeyId + "\", \"sig\": \"" + RealSignature + "\" } ] } }";
        var handler = new FakeHttpHandler(uri => uri.AbsolutePath.EndsWith(".tgz", StringComparison.Ordinal)
            ? FakeHttpHandler.Bytes(TarBuilder.Create(("package/esbuild.exe", FakeExecutable)))
            : FakeHttpHandler.Bytes(Encoding.UTF8.GetBytes(packument)));
        var nothingKnown = new EngineManifest(new EngineRelease[0]);
        if (Rid != "win-x64")
        {
            Assert.Inconclusive("The recorded signature is for the x64 package.");
        }

        // No callback: refused.
        var silent = new EngineResolverOptions { CacheDirectory = temp.File("cache"), HttpHandler = handler };
        EngineResolutionException refused = await Assert.ThrowsExactlyAsync<EngineResolutionException>(
            () => new EngineResolver(silent, nothingKnown).ResolveAsync(EngineKind.Esbuild, requestedVersion: RealVersion));
        StringAssert.Contains(refused.Message, "was not approved");

        // Approved, but the tarball is not what npm signed.
        EngineDownloadRequest? asked = null;
        var approving = new EngineResolverOptions
        {
            CacheDirectory = temp.File("cache"),
            HttpHandler = handler,
            ConfirmDownload = (request, _) =>
            {
                asked = request;
                return Task.FromResult(true);
            },
        };
        EngineResolutionException mismatch = await Assert.ThrowsExactlyAsync<EngineResolutionException>(
            () => new EngineResolver(approving, nothingKnown).ResolveAsync(EngineKind.Esbuild, requestedVersion: RealVersion));
        StringAssert.Contains(mismatch.Message, "does not match its expected hash");
        Assert.AreEqual(RealVersion, asked!.Version);
        Assert.AreEqual(RealPackage, asked.Package);
    }

    [TestMethod]
    public async Task An_unknown_version_without_a_valid_signature_is_never_offered()
    {
        using var temp = new TempDir();
        string packument = "{ \"dist\": { \"integrity\": \"" + Integrity(new byte[] { 1, 2, 3 }) +
                           "\", \"signatures\": [ { \"keyid\": \"" + RealKeyId + "\", \"sig\": \"" + RealSignature + "\" } ] } }";
        bool asked = false;
        var options = new EngineResolverOptions
        {
            CacheDirectory = temp.File("cache"),
            HttpHandler = new FakeHttpHandler(_ => FakeHttpHandler.Bytes(Encoding.UTF8.GetBytes(packument))),
            ConfirmDownload = (_, _) =>
            {
                asked = true;
                return Task.FromResult(true);
            },
        };

        EngineResolutionException error = await Assert.ThrowsExactlyAsync<EngineResolutionException>(
            () => new EngineResolver(options, new EngineManifest(new EngineRelease[0])).ResolveAsync(EngineKind.Esbuild, requestedVersion: "1.2.3"));

        StringAssert.Contains(error.Message, "no valid npm registry signature");
        Assert.IsFalse(asked);
    }

    [TestMethod]
    [DataRow("../../evil")]
    [DataRow("1.2")]
    [DataRow("1.2.3/../../x")]
    [DataRow("latest")]
    [DataRow("1.2.3 --flag")]
    [DataRow("1.2.3\n")]
    public async Task A_version_that_is_not_a_version_is_rejected(string version)
    {
        Assert.IsFalse(ProjectSettings.IsValidTarget("es2020\n"), "a target is checked the same way");
        var options = new EngineResolverOptions { AllowDownload = false };

        await Assert.ThrowsExactlyAsync<EngineResolutionException>(
            () => new EngineResolver(options).ResolveAsync(EngineKind.Esbuild, requestedVersion: version));
    }

    [TestMethod]
    public async Task Without_downloads_a_missing_engine_explains_what_to_do()
    {
        using var temp = new TempDir();
        var options = new EngineResolverOptions { CacheDirectory = temp.File("cache"), AllowDownload = false };

        EngineResolutionException error = await Assert.ThrowsExactlyAsync<EngineResolutionException>(
            () => new EngineResolver(options).ResolveAsync(EngineKind.Esbuild));

        StringAssert.Contains(error.Message, "WebCondenser.Build");
        StringAssert.Contains(error.Message, "Downloads are turned off");
    }

    [TestMethod]
    public async Task The_embedded_copy_is_the_last_resort()
    {
        using var temp = new TempDir();
        string embedded = temp.Write($"embedded/esbuild/{Rid}/esbuild.exe", "x");
        var messages = new List<string>();
        var options = new EngineResolverOptions
        {
            CacheDirectory = temp.File("cache"),
            AllowDownload = false,
            EmbeddedDirectory = temp.File("embedded"),
            Log = messages.Add,
        };

        EngineLocation location = await new EngineResolver(options).ResolveAsync(EngineKind.Esbuild);

        Assert.AreEqual(EngineSource.Embedded, location.Source);
        Assert.AreEqual(embedded, location.Path);
        Assert.HasCount(1, messages);
    }

    [TestMethod]
    public async Task A_restored_sdk_style_project_uses_its_build_package()
    {
        using var temp = new TempDir();
        string packages = temp.File("nuget-packages") + Path.DirectorySeparatorChar;
        string exe = temp.Write($"nuget-packages/webcondenser.build/1.4.0/tools/esbuild/{Rid}/esbuild.exe", "x");
        temp.Write("nuget-packages/webcondenser.build/1.4.0/tools/engines.json", "{ \"esbuild\": \"0.28.2\" }");
        temp.Write("app/obj/project.assets.json",
            "{ \"version\": 3, \"libraries\": { \"Other/1.0.0\": { \"path\": \"other/1.0.0\" }, \"WebCondenser.Build/1.4.0\": { \"type\": \"package\", \"path\": \"webcondenser.build/1.4.0\" } }, " +
            "\"packageFolders\": { " + WebCondenser.Internal.Json.Quote(packages) + ": {} } }");
        var options = new EngineResolverOptions { CacheDirectory = temp.File("cache"), AllowDownload = false, VerifyFiles = false };

        EngineLocation location = await new EngineResolver(options).ResolveAsync(EngineKind.Esbuild, temp.File("app"));

        Assert.AreEqual(EngineSource.NuGetPackage, location.Source);
        Assert.AreEqual(exe, location.Path);
        Assert.AreEqual("0.28.2", location.Version);
    }

    [TestMethod]
    public async Task A_classic_project_uses_the_package_from_its_packages_folder()
    {
        using var temp = new TempDir();
        string exe = temp.Write($"solution/packages/WebCondenser.Build.1.4.0/tools/esbuild/{Rid}/esbuild.exe", "x");
        temp.Write("solution/app/packages.config",
            "<?xml version=\"1.0\" encoding=\"utf-8\"?><packages><package id=\"jQuery\" version=\"3.7.1\" /><package id=\"WebCondenser.Build\" version=\"1.4.0\" targetFramework=\"net48\" /></packages>");
        var options = new EngineResolverOptions { CacheDirectory = temp.File("cache"), AllowDownload = false, VerifyFiles = false };

        EngineLocation location = await new EngineResolver(options).ResolveAsync(EngineKind.Esbuild, temp.File("solution/app"));

        Assert.AreEqual(EngineSource.NuGetPackage, location.Source);
        Assert.AreEqual(exe, location.Path);
    }

    [TestMethod]
    public async Task A_requested_version_is_never_served_by_a_package_carrying_another()
    {
        using var temp = new TempDir();
        temp.Write($"solution/packages/WebCondenser.Build.1.4.0/tools/esbuild/{Rid}/esbuild.exe", "x");
        temp.Write("solution/packages/WebCondenser.Build.1.4.0/tools/engines.json", "{ \"esbuild\": \"0.28.2\" }");
        temp.Write("solution/app/packages.config", "<packages><package id=\"WebCondenser.Build\" version=\"1.4.0\" /></packages>");
        var options = new EngineResolverOptions { CacheDirectory = temp.File("cache"), AllowDownload = false };

        EngineResolutionException error = await Assert.ThrowsExactlyAsync<EngineResolutionException>(
            () => new EngineResolver(options).ResolveAsync(EngineKind.Esbuild, temp.File("solution/app"), "0.27.0"));

        StringAssert.Contains(error.Message, "esbuild 0.27.0 was not found");
    }

    [TestMethod]
    [TestCategory("Integration")]
    public void The_real_engine_runs_and_reports_the_expected_version()
    {
        string version = new WebCondenser.Internal.EsbuildRunner(TestEngine.EsbuildPath).GetVersion(default);

        Assert.AreEqual(EngineResolver.DefaultVersion(EngineKind.Esbuild), version);
    }
}

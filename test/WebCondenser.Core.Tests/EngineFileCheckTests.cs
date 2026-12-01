using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using WebCondenser.Engines;

namespace WebCondenser.Tests;

[TestClass]
public class EngineFileCheckTests
{
    private const string Version = "9.9.9";

    private static string Rid => System.Runtime.InteropServices.RuntimeInformation.OSArchitecture == System.Runtime.InteropServices.Architecture.Arm64
        ? "win-arm64"
        : "win-x64";

    private static string Sha256(string text)
    {
        using SHA256 sha = SHA256.Create();
        return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(text))).Replace("-", string.Empty).ToLowerInvariant();
    }

    private static EngineManifest Knowing(string content) => new EngineManifest(new[]
    {
        new EngineRelease(EngineKind.Esbuild, Version, Rid, EngineManifest.PackageName(EngineKind.Esbuild, Rid), "sha512-unused", "esbuild.exe=" + Sha256(content)),
    });

    [TestMethod]
    public async Task A_cached_engine_is_run_only_while_its_file_is_the_published_one()
    {
        using var temp = new TempDir();
        string exe = temp.Write($"cache/esbuild/{Version}/{Rid}/esbuild.exe", "genuine");
        var resolver = new EngineResolver(new EngineResolverOptions { CacheDirectory = temp.File("cache"), AllowDownload = false }, Knowing("genuine"));

        EngineLocation found = await resolver.ResolveAsync(EngineKind.Esbuild, null, Version);
        Assert.AreEqual(exe, found.Path);
        Assert.AreEqual(exe, (await resolver.InstallAsync(EngineKind.Esbuild, Version)).Path);

        File.WriteAllText(exe, "something else entirely");
        EngineResolutionException refused = await Assert.ThrowsExactlyAsync<EngineResolutionException>(() => resolver.ResolveAsync(EngineKind.Esbuild, null, Version));
        EngineResolutionException alsoRefused = await Assert.ThrowsExactlyAsync<EngineResolutionException>(() => resolver.InstallAsync(EngineKind.Esbuild, Version));

        Assert.IsTrue(refused.FileMismatch);
        Assert.IsTrue(alsoRefused.FileMismatch);
        StringAssert.Contains(refused.Message, exe);
        StringAssert.Contains(refused.Message, "is not the file that was published");
        StringAssert.Contains(refused.Message, "Delete the folder '" + Path.GetDirectoryName(exe) + "'");

        File.WriteAllText(exe, "genuine");
        Assert.AreEqual(exe, (await resolver.ResolveAsync(EngineKind.Esbuild, null, Version)).Path, "put right, it runs again");
    }

    [TestMethod]
    public async Task A_download_notes_its_files_and_later_runs_are_checked_against_the_note()
    {
        using var temp = new TempDir();
        byte[] tarball = TarBuilder.Create(("package/esbuild.exe", Encoding.ASCII.GetBytes("downloaded")));
        string integrity;
        using (SHA512 sha = SHA512.Create())
        {
            integrity = "sha512-" + Convert.ToBase64String(sha.ComputeHash(tarball));
        }

        string package = EngineManifest.PackageName(EngineKind.Esbuild, Rid);
        var manifest = new EngineManifest(new[] { new EngineRelease(EngineKind.Esbuild, Version, Rid, package, integrity) });
        var options = new EngineResolverOptions { CacheDirectory = temp.File("cache"), HttpHandler = new FakeHttpHandler(_ => FakeHttpHandler.Bytes(tarball)) };
        var resolver = new EngineResolver(options, manifest);

        EngineLocation first = await resolver.ResolveAsync(EngineKind.Esbuild, null, Version);
        string note = temp.Read($"cache/esbuild/{Version}/{Rid}/webcondenser-engine.json");
        EngineLocation second = await resolver.ResolveAsync(EngineKind.Esbuild, null, Version);

        Assert.AreEqual(EngineSource.Download, first.Source);
        StringAssert.Contains(note, "\"esbuild.exe\": \"" + Sha256("downloaded") + "\"");
        StringAssert.Contains(note, "\"version\": \"" + Version + "\"");
        Assert.AreEqual(EngineSource.Cache, second.Source);

        File.WriteAllText(first.Path, "swapped for another program");
        EngineResolutionException refused = await Assert.ThrowsExactlyAsync<EngineResolutionException>(() => resolver.ResolveAsync(EngineKind.Esbuild, null, Version));
        Assert.IsTrue(refused.FileMismatch);
    }

    [TestMethod]
    public async Task An_engine_in_the_build_package_is_checked_too()
    {
        using var temp = new TempDir();
        string package = temp.File("packages/WebCondenser.Build.1.4.0");
        string exe = temp.Write($"packages/WebCondenser.Build.1.4.0/tools/esbuild/{Rid}/esbuild.exe", "not what the package shipped");
        temp.Write("packages/WebCondenser.Build.1.4.0/tools/engines.json", "{ \"esbuild\": \"" + Version + "\" }");
        var options = new EngineResolverOptions { CacheDirectory = temp.File("cache"), AllowDownload = false, PackageDirectory = package };

        EngineResolutionException refused = await Assert.ThrowsExactlyAsync<EngineResolutionException>(
            () => new EngineResolver(options, Knowing("genuine")).ResolveAsync(EngineKind.Esbuild));
        EngineLocation accepted = await new EngineResolver(options, Knowing("not what the package shipped")).ResolveAsync(EngineKind.Esbuild);

        Assert.IsTrue(refused.FileMismatch);
        StringAssert.Contains(refused.Message, "Restore the WebCondenser.Build package again.");
        Assert.AreEqual(exe, accepted.Path);
    }

    [TestMethod]
    public async Task A_package_found_through_the_project_runs_only_an_engine_this_release_knows()
    {
        using var temp = new TempDir();
        string package = temp.File("solution/packages/WebCondenser.Build.1.4.0");
        string exe = temp.Write($"solution/packages/WebCondenser.Build.1.4.0/tools/esbuild/{Rid}/esbuild.exe", "put there by the repository");
        string engines = temp.Write("solution/packages/WebCondenser.Build.1.4.0/tools/engines.json", "{ \"esbuild\": \"8.8.8\" }");
        temp.Write("solution/app/packages.config", "<packages><package id=\"WebCondenser.Build\" version=\"1.4.0\" /></packages>");
        string app = temp.File("solution/app");
        var log = new List<string>();
        var options = new EngineResolverOptions { CacheDirectory = temp.File("cache"), AllowDownload = false, Log = log.Add };
        var resolver = new EngineResolver(options, Knowing("genuine"));

        EngineResolutionException unknown = await Assert.ThrowsExactlyAsync<EngineResolutionException>(() => resolver.ResolveAsync(EngineKind.Esbuild, app));
        StringAssert.Contains(unknown.Message, "esbuild 8.8.8 was not found");
        StringAssert.Contains(log.Single(), "is not run from the package");

        string cached = temp.Write($"cache/esbuild/8.8.8/{Rid}/esbuild.exe", "the user's own copy");
        EngineLocation fromCache = await resolver.ResolveAsync(EngineKind.Esbuild, app);
        Assert.AreEqual(cached, fromCache.Path);
        Assert.AreEqual(EngineSource.Cache, fromCache.Source);
        Assert.AreEqual("8.8.8", fromCache.Version);

        File.Delete(engines);
        log.Clear();
        EngineResolutionException unnamed = await Assert.ThrowsExactlyAsync<EngineResolutionException>(() => resolver.ResolveAsync(EngineKind.Esbuild, app));
        StringAssert.Contains(unnamed.Message, "esbuild " + EngineResolver.DefaultVersion(EngineKind.Esbuild) + " was not found");
        StringAssert.Contains(log.Single(), "does not say which esbuild it carries");

        File.WriteAllText(engines, "{ \"esbuild\": \"" + Version + "\" }");
        EngineResolutionException changed = await Assert.ThrowsExactlyAsync<EngineResolutionException>(() => resolver.ResolveAsync(EngineKind.Esbuild, app));
        Assert.IsTrue(changed.FileMismatch);

        File.WriteAllText(exe, "genuine");
        EngineLocation fromPackage = await resolver.ResolveAsync(EngineKind.Esbuild, app);
        Assert.AreEqual(exe, fromPackage.Path);
        Assert.AreEqual(EngineSource.NuGetPackage, fromPackage.Source);

        File.WriteAllText(exe, "what the package shipped");
        File.WriteAllText(engines, "{ \"esbuild\": \"8.8.8\" }");
        var named = new EngineResolverOptions { CacheDirectory = temp.File("other-cache"), AllowDownload = false, PackageDirectory = package };
        Assert.AreEqual(exe, (await new EngineResolver(named, Knowing("genuine")).ResolveAsync(EngineKind.Esbuild)).Path, "a package the host names is the one that is running");
    }

    [TestMethod]
    public async Task An_engine_nothing_is_known_about_and_one_named_by_the_host_run_as_found()
    {
        using var temp = new TempDir();
        string cached = temp.Write($"cache/esbuild/8.8.8/{Rid}/esbuild.exe", "copied here by hand");
        string named = temp.Write("tools/esbuild.exe", "the host's own copy");
        var options = new EngineResolverOptions { CacheDirectory = temp.File("cache"), AllowDownload = false };
        var byPath = new EngineResolverOptions { CacheDirectory = temp.File("cache"), AllowDownload = false };
        byPath.ExplicitPaths[EngineKind.Esbuild] = named;

        Assert.AreEqual(cached, (await new EngineResolver(options, Knowing("genuine")).ResolveAsync(EngineKind.Esbuild, null, "8.8.8")).Path);
        Assert.AreEqual(named, (await new EngineResolver(byPath, Knowing("genuine")).ResolveAsync(EngineKind.Esbuild, null, Version)).Path);
    }

    [TestMethod]
    public async Task A_version_can_be_removed_from_the_cache_and_only_that_one_goes()
    {
        using var temp = new TempDir();
        string other = Rid == "win-x64" ? "win-arm64" : "win-x64";
        string exe = temp.Write($"cache/esbuild/{Version}/{Rid}/esbuild.exe", "genuine");
        temp.Write($"cache/esbuild/{Version}/{other}/esbuild.exe", "for the other platform");
        string kept = temp.Write($"cache/esbuild/8.8.8/{Rid}/esbuild.exe", "another version");
        temp.Write("cache/esbuild/7.7.7/readme.txt", "not an engine");
        temp.Write($"cache/sass/{Version}/{Rid}/src/dart.exe", "x");
        temp.Write($"cache/sass/{Version}/{Rid}/src/sass.snapshot", "x");
        var resolver = new EngineResolver(new EngineResolverOptions { CacheDirectory = temp.File("cache"), AllowDownload = false }, Knowing("genuine"));
        await resolver.ResolveAsync(EngineKind.Esbuild, null, Version);

        CollectionAssert.AreEqual(new[] { Version, "8.8.8" }, resolver.GetCachedVersions(EngineKind.Esbuild).ToArray());
        CollectionAssert.AreEqual(new[] { Version }, resolver.GetCachedVersions(EngineKind.Sass).ToArray());
        Assert.IsEmpty(resolver.GetCachedVersions(EngineKind.LightningCss).ToArray());

        long freed = resolver.RemoveFromCache(EngineKind.Esbuild, Version);

        Assert.AreEqual("genuine".Length + "for the other platform".Length, freed);
        Assert.IsFalse(Directory.Exists(temp.File($"cache/esbuild/{Version}")));
        Assert.IsTrue(File.Exists(kept));
        Assert.IsTrue(temp.Exists($"cache/sass/{Version}/{Rid}/src/dart.exe"));
        CollectionAssert.AreEqual(new[] { "8.8.8" }, resolver.GetCachedVersions(EngineKind.Esbuild).ToArray());
        Assert.AreEqual(0, resolver.RemoveFromCache(EngineKind.Esbuild, Version), "removing what is not there frees nothing");
        Assert.ThrowsExactly<EngineResolutionException>(() => resolver.RemoveFromCache(EngineKind.Esbuild, @"..\..\somewhere"));
        await Assert.ThrowsExactlyAsync<EngineResolutionException>(() => resolver.ResolveAsync(EngineKind.Esbuild, null, Version));

        temp.Write($"cache/esbuild/{Version}/{Rid}/esbuild.exe", "genuine");
        Assert.AreEqual(exe, (await resolver.ResolveAsync(EngineKind.Esbuild, null, Version)).Path, "fetched again, it is checked afresh and runs");
    }

    [TestMethod]
    public void A_version_that_is_in_use_is_not_removed_in_part()
    {
        using var temp = new TempDir();
        string dart = temp.Write($"cache/sass/{Version}/{Rid}/src/dart.exe", "the program");
        string snapshot = temp.Write($"cache/sass/{Version}/{Rid}/src/sass.snapshot", "its code");
        var resolver = new EngineResolver(new EngineResolverOptions { CacheDirectory = temp.File("cache"), AllowDownload = false }, Knowing("genuine"));

        using (new FileStream(dart, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Assert.Throws<IOException>(() => resolver.RemoveFromCache(EngineKind.Sass, Version));
        }

        Assert.IsTrue(File.Exists(dart));
        Assert.IsTrue(File.Exists(snapshot));
        CollectionAssert.AreEqual(new[] { Version }, resolver.GetCachedVersions(EngineKind.Sass).ToArray());

        Assert.AreEqual("the program".Length + "its code".Length, resolver.RemoveFromCache(EngineKind.Sass, Version));
        Assert.IsEmpty(resolver.GetCachedVersions(EngineKind.Sass).ToArray());
        Assert.IsFalse(Directory.Exists(temp.File("cache/sass/" + Version + ".removing")));
    }

    [TestMethod]
    [TestCategory("Integration")]
    public async Task The_engines_in_use_are_the_ones_this_release_knows()
    {
        var resolver = new EngineResolver();

        foreach (EngineKind kind in new[] { EngineKind.Esbuild, EngineKind.Sass, EngineKind.LightningCss })
        {
            EngineLocation engine = await resolver.ResolveAsync(kind);
            Assert.IsNotNull(EngineManifest.Default.Find(kind, engine.Version!, Rid), kind + " has no entry");
            Assert.IsNotEmpty(EngineManifest.Default.Find(kind, engine.Version!, Rid)!.Files, kind + " has no file hashes");
        }
    }
}

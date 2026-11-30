using System;
using System.IO;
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

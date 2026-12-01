using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using WebCondenser.Internal;

namespace WebCondenser.Engines;

// Checks, before an engine is run, that its files are the ones that were published.
internal sealed class EngineFiles
{
    // The hashes noted beside an engine when it was downloaded.
    public const string RecordFileName = "webcondenser-engine.json";

    private static readonly ConcurrentDictionary<string, KeyValuePair<string, string>> Hashed =
        new ConcurrentDictionary<string, KeyValuePair<string, string>>(StringComparer.OrdinalIgnoreCase);

    private readonly EngineManifest _manifest;
    private readonly bool _verify;

    public EngineFiles(EngineManifest manifest, bool verify)
    {
        _manifest = manifest;
        _verify = verify;
    }

    // What to write beside a download, while it is known to be genuine.
    public static string Record(EngineKind kind, string version, IReadOnlyDictionary<string, byte[]> files)
    {
        IEnumerable<string> hashes = EngineInfo.Of(kind).RequiredFiles.Where(files.ContainsKey).Select(f => Json.Quote(f) + ": " + Json.Quote(Hex(files[f])));
        return "{ \"version\": " + Json.Quote(version) + ", \"files\": { " + string.Join(", ", hashes) + " } }" + Environment.NewLine;
    }

    // Drops what is remembered about files that are being deleted.
    public static void Forget(IEnumerable<string> files)
    {
        foreach (string file in files)
        {
            Hashed.TryRemove(file, out _);
        }
    }

    // True when this release has the hashes of that engine's files.
    public bool IsKnown(EngineKind kind, string? version, string rid) =>
        version != null && _manifest.Find(kind, version, rid)?.Files.Count > 0;

    // Fails when a file of the engine is not the one this release knows, or the one noted when it was downloaded.
    public void Check(EngineKind kind, string folder, string? version, string rid, string remedy)
    {
        if (!_verify)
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
                string name = EngineInfo.Of(kind).Name + (version == null ? string.Empty : " " + version);
                throw new EngineResolutionException($"{name} was not run: '{path}' is not the file that was published. {remedy}") { FileMismatch = true };
            }
        }
    }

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
        catch (Exception ex) when (FileProblem.Is(ex) || ex is FormatException)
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
}

using System;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using WebCondenser.Engines;

namespace WebCondenser.Tests;

// A scratch folder that is removed when the test ends.
internal sealed class TempDir : IDisposable
{
    public TempDir()
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "wc-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public string File(string relative) => System.IO.Path.Combine(Path, relative.Replace('/', System.IO.Path.DirectorySeparatorChar));

    public string Write(string relative, string content)
    {
        string file = File(relative);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file)!);
        System.IO.File.WriteAllText(file, content, new UTF8Encoding(false));
        return file;
    }

    public string Read(string relative) => System.IO.File.ReadAllText(File(relative), Encoding.UTF8);

    public bool Exists(string relative) => System.IO.File.Exists(File(relative));

    public void Dispose()
    {
        try
        {
            Directory.Delete(Path, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}

internal static class TestEngine
{
    private static readonly Lazy<string> Esbuild = new Lazy<string>(() => Locate(EngineKind.Esbuild, "WEBCONDENSER_ESBUILD"));
    private static readonly Lazy<string> Sass = new Lazy<string>(() => Locate(EngineKind.Sass, "WEBCONDENSER_SASS"));
    private static readonly Lazy<string> LightningCss = new Lazy<string>(() => Locate(EngineKind.LightningCss, "WEBCONDENSER_LIGHTNINGCSS"));

    // WEBCONDENSER_ESBUILD if set, otherwise the cached engine (downloaded once).
    public static string EsbuildPath => Esbuild.Value;

    // WEBCONDENSER_SASS (a dart.exe) if set, otherwise the cached engine (downloaded once).
    public static string SassPath => Sass.Value;

    // WEBCONDENSER_LIGHTNINGCSS if set, otherwise the cached engine (downloaded once).
    public static string LightningCssPath => LightningCss.Value;

    private static string Locate(EngineKind kind, string variable)
    {
        string? fromEnvironment = Environment.GetEnvironmentVariable(variable);
        if (!string.IsNullOrEmpty(fromEnvironment) && System.IO.File.Exists(fromEnvironment))
        {
            return fromEnvironment!;
        }

        return new EngineResolver().ResolveAsync(kind).GetAwaiter().GetResult().Path;
    }
}

internal sealed class FakeHttpHandler : HttpMessageHandler
{
    private readonly Func<Uri, HttpResponseMessage> _respond;

    public FakeHttpHandler(Func<Uri, HttpResponseMessage> respond)
    {
        _respond = respond;
    }

    public int Requests { get; private set; }

    public static HttpResponseMessage Bytes(byte[] content) =>
        new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(content) };

    public static HttpResponseMessage NotFound() => new HttpResponseMessage(HttpStatusCode.NotFound);

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Requests++;
        return Task.FromResult(_respond(request.RequestUri!));
    }
}

internal static class TarBuilder
{
    // Builds a .tgz holding the given files, the way npm packs them.
    public static byte[] Create(params (string Name, byte[] Content)[] files)
    {
        using var buffer = new MemoryStream();
        using (var gzip = new GZipStream(buffer, CompressionLevel.Fastest, leaveOpen: true))
        {
            foreach ((string name, byte[] content) in files)
            {
                var header = new byte[512];
                Encoding.ASCII.GetBytes(name).CopyTo(header, 0);
                Encoding.ASCII.GetBytes("0000644\0").CopyTo(header, 100);
                Encoding.ASCII.GetBytes("0000000\0").CopyTo(header, 108);
                Encoding.ASCII.GetBytes("0000000\0").CopyTo(header, 116);
                Encoding.ASCII.GetBytes(Convert.ToString(content.Length, 8).PadLeft(11, '0') + "\0").CopyTo(header, 124);
                Encoding.ASCII.GetBytes("00000000000\0").CopyTo(header, 136);
                header[156] = (byte)'0';
                Encoding.ASCII.GetBytes("ustar\0" + "00").CopyTo(header, 257);

                // The checksum is computed with its own field filled with spaces.
                for (int i = 148; i < 156; i++)
                {
                    header[i] = (byte)' ';
                }

                int sum = 0;
                foreach (byte b in header)
                {
                    sum += b;
                }

                Encoding.ASCII.GetBytes(Convert.ToString(sum, 8).PadLeft(6, '0') + "\0 ").CopyTo(header, 148);

                gzip.Write(header, 0, header.Length);
                gzip.Write(content, 0, content.Length);
                int padding = (512 - (content.Length % 512)) % 512;
                gzip.Write(new byte[padding], 0, padding);
            }

            gzip.Write(new byte[1024], 0, 1024);
        }

        return buffer.ToArray();
    }
}

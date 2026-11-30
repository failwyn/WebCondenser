using System;
using System.IO;
using System.Text;

namespace WebCondenser.Internal;

// The "sourceMappingURL" comment at the end of a stylesheet.
internal static class SourceMapLink
{
    private const string Marker = "/*# sourceMappingURL=";

    // Returns the stylesheet without the link; the map it names is read when asked for and readable.
    public static string Strip(string css, string directory, bool read, out SourceMap? map)
    {
        map = null;
        int link = css.LastIndexOf(Marker, StringComparison.Ordinal);
        int end = link < 0 ? -1 : css.IndexOf("*/", link, StringComparison.Ordinal);
        if (end < 0 || css.Substring(end + 2).Trim().Length > 0)
        {
            return css;
        }

        if (read)
        {
            try
            {
                string url = css.Substring(link + Marker.Length, end - link - Marker.Length).Trim();
                string? json = url.StartsWith("data:", StringComparison.OrdinalIgnoreCase)
                    ? DecodeDataUrl(css, link)
                    : ReadFile(Path.Combine(directory, Uri.UnescapeDataString(url).Replace('/', Path.DirectorySeparatorChar)));
                map = json == null ? null : SourceMap.Parse(json, directory);
            }
            catch (Exception ex) when (ex is FormatException || ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is NotSupportedException)
            {
                map = null;
            }
        }

        return css.Substring(0, link);
    }

    // The JSON of a source map embedded as a data URL, starting at its comment.
    public static string DecodeDataUrl(string css, int link)
    {
        int comma = css.IndexOf(',', link);
        int end = comma < 0 ? -1 : css.IndexOf("*/", comma, StringComparison.Ordinal);
        if (end < 0)
        {
            throw new FormatException("The embedded source map is not complete.");
        }

        string payload = css.Substring(comma + 1, end - comma - 1).Trim();
        if (css.IndexOf(";base64", link, comma - link, StringComparison.OrdinalIgnoreCase) >= 0)
        {
            return Encoding.UTF8.GetString(Convert.FromBase64String(payload));
        }

        var bytes = new MemoryStream(payload.Length);
        for (int i = 0; i < payload.Length; i++)
        {
            char c = payload[i];
            if (c == '%' && i + 2 < payload.Length && Uri.IsHexDigit(payload[i + 1]) && Uri.IsHexDigit(payload[i + 2]))
            {
                bytes.WriteByte((byte)((Uri.FromHex(payload[i + 1]) << 4) | Uri.FromHex(payload[i + 2])));
                i += 2;
            }
            else
            {
                byte[] plain = Encoding.UTF8.GetBytes(c.ToString());
                bytes.Write(plain, 0, plain.Length);
            }
        }

        return Encoding.UTF8.GetString(bytes.ToArray());
    }

    private static string? ReadFile(string file)
    {
        if (!File.Exists(file))
        {
            return null;
        }

        using var reader = new StreamReader(file, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }
}

using System.IO;
using System.Text;

namespace WebCondenser.Internal;

internal static class TextFile
{
    // UTF-8 unless the file starts with another byte order mark.
    public static string Read(string file)
    {
        using var reader = new StreamReader(file, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }
}

using System;
using System.IO;
using System.Text;

namespace WebCondenser.Internal;

internal static class OutputWriter
{
    private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);
    private static readonly byte[] ByteOrderMark = { 0xEF, 0xBB, 0xBF };

    public static byte[] Encode(string text, bool byteOrderMark)
    {
        byte[] body = Utf8.GetBytes(text);
        if (!byteOrderMark)
        {
            return body;
        }

        var bytes = new byte[body.Length + ByteOrderMark.Length];
        ByteOrderMark.CopyTo(bytes, 0);
        body.CopyTo(bytes, ByteOrderMark.Length);
        return bytes;
    }

    public static Diagnostic NotAllowed(string output, string file, string configFile) =>
        new Diagnostic(
            DiagnosticSeverity.Error,
            DiagnosticCodes.OutputNotAllowed,
            $"{output}: '{file}' is in a folder this project may not write to, so it was left alone.",
            configFile);

    // Writes only when the content differs. Returns true when the file changed.
    public static bool Write(string file, byte[] content, bool touchWhenUnchanged)
    {
        bool changed = true;
        if (File.Exists(file) && new FileInfo(file).Length == content.Length)
        {
            changed = !Same(File.ReadAllBytes(file), content);
        }

        if (changed)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllBytes(file, content);
        }
        else if (touchWhenUnchanged)
        {
            // Lets the next up-to-date check pass without doing the work again.
            File.SetLastWriteTimeUtc(file, DateTime.UtcNow);
        }

        return changed;
    }

    private static bool Same(byte[] a, byte[] b)
    {
        if (a.Length != b.Length)
        {
            return false;
        }

        for (int i = 0; i < a.Length; i++)
        {
            if (a[i] != b[i])
            {
                return false;
            }
        }

        return true;
    }
}

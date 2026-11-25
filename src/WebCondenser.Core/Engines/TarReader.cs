using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace WebCondenser.Engines;

// Reads files out of a .tgz.
internal static class TarReader
{
    private const int BlockSize = 512;

    public static byte[]? ExtractFile(byte[] gzippedTar, string entryName, long maxSize)
    {
        byte[]? found = null;
        Read(gzippedTar, name => found == null && name == entryName, (name, data) => found = data, maxSize);
        return found;
    }

    // Every file below a folder of the archive, keyed by its path relative to that folder.
    public static Dictionary<string, byte[]> ExtractFiles(byte[] gzippedTar, string root, long maxTotalSize)
    {
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        long remaining = maxTotalSize;
        Read(
            gzippedTar,
            name => name.StartsWith(root, StringComparison.Ordinal) && IsSafeRelativePath(name.Substring(root.Length)),
            (name, data) =>
            {
                remaining -= data.Length;
                if (remaining < 0)
                {
                    throw new InvalidDataException("The archive is larger than expected.");
                }

                files[name.Substring(root.Length)] = data;
            },
            maxTotalSize);
        return files;
    }

    // Rejects names that could leave the target folder once written to disk.
    private static bool IsSafeRelativePath(string path)
    {
        if (path.Length == 0 || path[0] == '/' || path.IndexOfAny(new[] { '\\', ':' }) >= 0)
        {
            return false;
        }

        foreach (string segment in path.Split('/'))
        {
            if (segment.Length == 0 || segment == "." || segment == "..")
            {
                return false;
            }
        }

        return true;
    }

    private static void Read(byte[] gzippedTar, Func<string, bool> wanted, Action<string, byte[]> take, long maxSize)
    {
        using var gzip = new GZipStream(new MemoryStream(gzippedTar), CompressionMode.Decompress);
        var header = new byte[BlockSize];
        string? longName = null;

        while (ReadBlock(gzip, header))
        {
            if (IsEmpty(header))
            {
                break;
            }

            long size = ParseOctal(header, 124, 12);
            char type = (char)header[156];
            string name = ReadString(header, 0, 100);
            if (ReadString(header, 257, 5) == "ustar")
            {
                string prefix = ReadString(header, 345, 155);
                if (prefix.Length > 0)
                {
                    name = prefix + "/" + name;
                }
            }

            if (longName != null)
            {
                name = longName;
                longName = null;
            }

            if (type == 'L')
            {
                // GNU long name: the data is the name of the next entry.
                longName = Encoding.UTF8.GetString(ReadData(gzip, size, 1 << 16)).TrimEnd('\0');
                continue;
            }

            if (type == 'x')
            {
                longName = ReadPaxPath(ReadData(gzip, size, 1 << 20));
                continue;
            }

            bool regularFile = type == '0' || type == '\0';
            if (regularFile && wanted(name))
            {
                take(name, ReadData(gzip, size, maxSize));
            }
            else
            {
                Skip(gzip, Padded(size));
            }
        }
    }

    private static string? ReadPaxPath(byte[] data)
    {
        // Records look like "<length> key=value\n".
        string text = Encoding.UTF8.GetString(data);
        int position = 0;
        while (position < text.Length)
        {
            int space = text.IndexOf(' ', position);
            if (space < 0 || !int.TryParse(text.Substring(position, space - position), out int length) || length <= 0)
            {
                break;
            }

            // Lengths are in bytes; paths are ASCII in practice.
            int end = Math.Min(text.Length, position + length);
            string record = text.Substring(space + 1, Math.Max(0, end - space - 1)).TrimEnd('\n');
            if (record.StartsWith("path=", StringComparison.Ordinal))
            {
                return record.Substring(5);
            }

            position = end;
        }

        return null;
    }

    private static byte[] ReadData(Stream stream, long size, long maxSize)
    {
        if (size < 0 || size > maxSize)
        {
            throw new InvalidDataException("An archive entry is larger than expected.");
        }

        var data = new byte[size];
        int read = 0;
        while (read < data.Length)
        {
            int n = stream.Read(data, read, data.Length - read);
            if (n <= 0)
            {
                throw new InvalidDataException("The archive is truncated.");
            }

            read += n;
        }

        Skip(stream, Padded(size) - size);
        return data;
    }

    private static long Padded(long size) => (size + BlockSize - 1) / BlockSize * BlockSize;

    private static void Skip(Stream stream, long count)
    {
        var buffer = new byte[8192];
        while (count > 0)
        {
            int n = stream.Read(buffer, 0, (int)Math.Min(buffer.Length, count));
            if (n <= 0)
            {
                throw new InvalidDataException("The archive is truncated.");
            }

            count -= n;
        }
    }

    private static bool ReadBlock(Stream stream, byte[] block)
    {
        int read = 0;
        while (read < block.Length)
        {
            int n = stream.Read(block, read, block.Length - read);
            if (n <= 0)
            {
                if (read == 0)
                {
                    return false;
                }

                throw new InvalidDataException("The archive is truncated.");
            }

            read += n;
        }

        return true;
    }

    private static bool IsEmpty(byte[] block)
    {
        foreach (byte b in block)
        {
            if (b != 0)
            {
                return false;
            }
        }

        return true;
    }

    private static string ReadString(byte[] block, int offset, int length)
    {
        int end = offset;
        while (end < offset + length && block[end] != 0)
        {
            end++;
        }

        return Encoding.UTF8.GetString(block, offset, end - offset);
    }

    private static long ParseOctal(byte[] block, int offset, int length)
    {
        long value = 0;
        int i = offset, end = offset + length;
        while (i < end && (block[i] == (byte)' ' || block[i] == 0))
        {
            i++;
        }

        for (; i < end; i++)
        {
            byte b = block[i];
            if (b < (byte)'0' || b > (byte)'7')
            {
                break;
            }

            value = (value * 8) + (b - (byte)'0');
        }

        return value;
    }
}

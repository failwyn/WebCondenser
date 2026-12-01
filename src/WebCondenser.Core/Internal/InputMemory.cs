using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace WebCondenser.Internal;

// Remembers which inputs each minified file was last made from, so that a file added or removed is noticed.
internal sealed class InputMemory
{
    private static int _tidied;
    private readonly string _folder;

    public InputMemory(string? tempDirectory)
    {
        _folder = Path.Combine(tempDirectory ?? Path.GetTempPath(), "WebCondenser", "inputs");
    }

    public bool Matches(string minFile, IReadOnlyList<string> inputs)
    {
        try
        {
            string file = FileFor(minFile);
            return File.Exists(file) && string.Equals(File.ReadAllText(file), Describe(minFile, inputs), PathUtil.PathComparison);
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
        {
            return false;
        }
    }

    public void Remember(string minFile, IReadOnlyList<string> inputs)
    {
        try
        {
            Directory.CreateDirectory(_folder);
            if (Interlocked.Exchange(ref _tidied, 1) == 0)
            {
                Tidy();
            }

            File.WriteAllText(FileFor(minFile), Describe(minFile, inputs));
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
        {
        }
    }

    private static string Describe(string minFile, IReadOnlyList<string> inputs) => minFile + "\n" + string.Join("\n", inputs);

    // Once per process: drops what is kept for minified files that are no longer there.
    private void Tidy()
    {
        foreach (string file in Directory.GetFiles(_folder, "*.txt"))
        {
            try
            {
                string minFile = File.ReadLines(file).FirstOrDefault() ?? string.Empty;
                if (minFile.Length == 0 || !File.Exists(minFile))
                {
                    File.Delete(file);
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is NotSupportedException)
            {
            }
        }
    }

    private string FileFor(string minFile)
    {
        using SHA256 sha = SHA256.Create();
        byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(minFile.ToUpperInvariant()));
        return Path.Combine(_folder, BitConverter.ToString(hash, 0, 16).Replace("-", string.Empty) + ".txt");
    }
}

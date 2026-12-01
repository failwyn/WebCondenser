using System;
using System.IO;

namespace WebCondenser;

// The failures to expect when working with files, as opposed to mistakes in the program.
public static class FileProblem
{
    // A file that is missing, locked, read-only or out of reach.
    public static bool Is(Exception ex) => ex is IOException || ex is UnauthorizedAccessException;

    // A name that is not a usable path at all.
    public static bool IsBadPath(Exception ex) => ex is ArgumentException || ex is NotSupportedException;

    public static bool IsOrBadPath(Exception ex) => Is(ex) || IsBadPath(ex);
}

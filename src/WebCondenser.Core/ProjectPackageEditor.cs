using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace WebCondenser;

// Adds a NuGet package to an SDK-style project by editing its project file as text; the rest of the file stays as written.
public static class ProjectPackageEditor
{
    public const string CentralFileName = "Directory.Packages.props";
    private const string ConfigFileName = "packages.config";

    private static readonly Regex SdkStyle = new Regex(@"<Project\b[^>]*\bSdk\s*=|<Sdk\b[^>]*\bName\s*=|<Import\b[^>]*\bSdk\s*=", RegexOptions.CultureInvariant);
    private static readonly Regex Comment = new Regex("<!--.*?-->", RegexOptions.Singleline | RegexOptions.CultureInvariant);
    private static readonly Regex PlainItemGroup = new Regex(@"<ItemGroup\s*>", RegexOptions.CultureInvariant);
    private static readonly Regex CentralOff = new Regex(@"<ManagePackageVersionsCentrally>\s*false\s*<", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex Indented = new Regex(@"\n([ \t]+)<", RegexOptions.CultureInvariant);

    // True when the project file names an SDK. Other projects keep their packages in packages.config.
    public static bool IsSdkStyle(string projectFile) => SdkStyle.IsMatch(Mask(Read(projectFile).Text));

    // The version the project gives the package: empty when it lists it without one, null when it does not list it.
    public static string? FindReference(string projectFile, string packageId)
    {
        string file = Path.GetFullPath(projectFile);
        string? listed = VersionOf(Read(file).Text, "PackageReference", "Include|Update", packageId, "Version");
        if (listed != null)
        {
            return listed;
        }

        string config = Path.Combine(Path.GetDirectoryName(file)!, ConfigFileName);
        return File.Exists(config) ? VersionOf(Read(config).Text, "package", "id", packageId, "version") : null;
    }

    // Where the package's version goes when the project's versions are kept in one place; null when they are not.
    public static string? FindCentralFile(string projectFile)
    {
        string file = Path.GetFullPath(projectFile);
        if (CentralOff.IsMatch(Mask(Read(file).Text)))
        {
            return null;
        }

        for (string? folder = Path.GetDirectoryName(file); !string.IsNullOrEmpty(folder); folder = Path.GetDirectoryName(folder))
        {
            string central = Path.Combine(folder, CentralFileName);
            if (File.Exists(central))
            {
                return CentralOff.IsMatch(Mask(Read(central).Text)) ? null : central;
            }
        }

        return null;
    }

    public static ProjectFileEdit AddReference(string projectFile, string packageId, string version)
    {
        string file = Path.GetFullPath(projectFile);
        var diagnostics = new List<Diagnostic>();
        try
        {
            Source project = Read(file);
            if (!project.IsUtf8 || !IsXml(project.Text) || !SdkStyle.IsMatch(Mask(project.Text)))
            {
                diagnostics.Add(Error(file, $"{Path.GetFileName(file)} is not an SDK-style project file, so the package cannot be written into it."));
                return new ProjectFileEdit(file, false, diagnostics);
            }

            if (FindReference(file, packageId) != null)
            {
                diagnostics.Add(new Diagnostic(DiagnosticSeverity.Info, DiagnosticCodes.AlreadyPresent, $"{Path.GetFileName(file)} already references {packageId}; nothing was changed.", file));
                return new ProjectFileEdit(file, false, diagnostics);
            }

            string? central = FindCentralFile(file);
            string reference = central == null
                ? $"<PackageReference Include=\"{packageId}\" Version=\"{version}\" PrivateAssets=\"all\" />"
                : $"<PackageReference Include=\"{packageId}\" PrivateAssets=\"all\" />";
            string changed = Insert(project.Text, "PackageReference", reference);
            if (!IsXml(changed))
            {
                diagnostics.Add(Error(file, $"{Path.GetFileName(file)} could not be changed safely; add the {packageId} package through NuGet."));
                return new ProjectFileEdit(file, false, diagnostics);
            }

            if (central != null && !AddCentralVersion(central, packageId, version, diagnostics))
            {
                return new ProjectFileEdit(file, false, diagnostics);
            }

            Write(file, changed, project.HasBom);
            return new ProjectFileEdit(file, true, diagnostics);
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
        {
            diagnostics.Add(new Diagnostic(DiagnosticSeverity.Error, DiagnosticCodes.WriteFailed, ex.Message, file));
            return new ProjectFileEdit(file, false, diagnostics);
        }
    }

    private static bool AddCentralVersion(string central, string packageId, string version, List<Diagnostic> diagnostics)
    {
        Source versions = Read(central);
        if (VersionOf(versions.Text, "PackageVersion", "Include|Update", packageId, "Version") != null)
        {
            return true;
        }

        string changed = versions.IsUtf8 && IsXml(versions.Text)
            ? Insert(versions.Text, "PackageVersion", $"<PackageVersion Include=\"{packageId}\" Version=\"{version}\" />")
            : string.Empty;
        if (!IsXml(changed))
        {
            diagnostics.Add(Error(central, $"{CentralFileName} could not be changed safely; add a PackageVersion for {packageId} {version} to it."));
            return false;
        }

        Write(central, changed, versions.HasBom);
        return true;
    }

    // Puts the line after the last element of its kind in an unconditional item group, or in a new group at the end.
    private static string Insert(string text, string element, string line)
    {
        string masked = Mask(text);
        string newline = text.IndexOf("\r\n", StringComparison.Ordinal) >= 0 ? "\r\n" : "\n";
        var start = new Regex("<" + element + @"\b", RegexOptions.CultureInvariant);

        foreach (Match group in PlainItemGroup.Matches(masked))
        {
            int groupEnd = masked.IndexOf("</ItemGroup>", group.Index, StringComparison.Ordinal);
            if (groupEnd < 0)
            {
                break;
            }

            Match? last = null;
            foreach (Match candidate in start.Matches(masked, group.Index))
            {
                if (candidate.Index > groupEnd)
                {
                    break;
                }

                last = candidate;
            }

            if (last == null)
            {
                continue;
            }

            int end = EndOfElement(masked, last.Index, element);
            int lineStart = masked.LastIndexOf('\n', last.Index) + 1;
            string indent = masked.Substring(lineStart, last.Index - lineStart);
            int lineEnd = masked.IndexOf('\n', end);
            return indent.Trim().Length > 0 || lineEnd < 0 || lineEnd > groupEnd
                ? text.Insert(end, line)
                : text.Insert(lineEnd + 1, indent + line + newline);
        }

        int close = masked.LastIndexOf("</Project>", StringComparison.Ordinal);
        if (close < 0)
        {
            return string.Empty;
        }

        int before = close;
        while (before > 0 && char.IsWhiteSpace(text[before - 1]))
        {
            before--;
        }

        Match indented = Indented.Match(masked);
        string step = indented.Success ? indented.Groups[1].Value : "  ";
        string trailing = text.Substring(before, close - before);
        bool spaced = trailing.IndexOf('\n') != trailing.LastIndexOf('\n');
        string block = step + "<ItemGroup>" + newline + step + step + line + newline + step + "</ItemGroup>";
        return text.Substring(0, before) + newline + (spaced ? newline : string.Empty) + block + (trailing.Length == 0 ? newline : trailing) + text.Substring(close);
    }

    private static int EndOfElement(string masked, int start, string element)
    {
        int tagEnd = masked.IndexOf('>', start);
        if (tagEnd < 0)
        {
            return masked.Length;
        }

        if (masked[tagEnd - 1] == '/')
        {
            return tagEnd + 1;
        }

        string closing = "</" + element + ">";
        int close = masked.IndexOf(closing, tagEnd, StringComparison.Ordinal);
        return close < 0 ? tagEnd + 1 : close + closing.Length;
    }

    private static string? VersionOf(string text, string element, string nameAttributes, string id, string versionAttribute)
    {
        string masked = Mask(text);
        var named = new Regex(@"\b(?:" + nameAttributes + @")\s*=\s*""" + Regex.Escape(id) + @"""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        var version = new Regex(@"\b" + versionAttribute + @"\s*=\s*""([^""]*)""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        foreach (Match tag in Regex.Matches(masked, "<" + element + @"\b[^>]*>", RegexOptions.CultureInvariant))
        {
            if (!named.IsMatch(tag.Value))
            {
                continue;
            }

            Match attribute = version.Match(tag.Value);
            if (attribute.Success)
            {
                return attribute.Groups[1].Value;
            }

            // The version can be a child element instead.
            int end = EndOfElement(masked, tag.Index, element);
            Match child = Regex.Match(masked.Substring(tag.Index, end - tag.Index), @"<Version>\s*([^<]*?)\s*</Version>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            return child.Success ? child.Groups[1].Value : string.Empty;
        }

        return null;
    }

    // Comments blanked out, so that nothing inside one is taken for an element; positions stay the same.
    private static string Mask(string text) => Comment.Replace(text, m => new string(' ', m.Length));

    private static bool IsXml(string text)
    {
        if (text.Length == 0)
        {
            return false;
        }

        try
        {
            XDocument.Parse(text);
            return true;
        }
        catch (XmlException)
        {
            return false;
        }
    }

    private static Diagnostic Error(string file, string message) =>
        new Diagnostic(DiagnosticSeverity.Error, DiagnosticCodes.ProjectFileNotEditable, message, file);

    private static Source Read(string file)
    {
        byte[] bytes = File.ReadAllBytes(file);
        bool bom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
        bool wide = bytes.Length >= 2 && ((bytes[0] == 0xFF && bytes[1] == 0xFE) || (bytes[0] == 0xFE && bytes[1] == 0xFF));
        string text = bom ? Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3) : Encoding.UTF8.GetString(bytes);
        return new Source(text, bom, !wide);
    }

    private static void Write(string file, string text, bool bom) => File.WriteAllText(file, text, new UTF8Encoding(bom));

    private readonly struct Source
    {
        public Source(string text, bool hasBom, bool isUtf8)
        {
            Text = text;
            HasBom = hasBom;
            IsUtf8 = isUtf8;
        }

        public string Text { get; }

        public bool HasBom { get; }

        public bool IsUtf8 { get; }
    }
}

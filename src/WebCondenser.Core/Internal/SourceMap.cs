using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace WebCondenser.Internal;

internal struct Segment
{
    public int GenCol;
    public int Source;   // -1 when the segment maps to nothing
    public int SrcLine;
    public int SrcCol;
    public int Name;     // -1 when the segment carries no name
}

// Source map v3 reader, merger and writer.
internal sealed class SourceMap
{
    private const string Base64 = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/";
    private static readonly sbyte[] Base64Values = BuildDecodeTable();

    private readonly Dictionary<string, int> _sourceIndex = new Dictionary<string, int>(PathUtil.PathComparer);
    private readonly Dictionary<string, int> _nameIndex = new Dictionary<string, int>(StringComparer.Ordinal);

    // Absolute file paths, or URLs kept as written.
    public List<string> Sources { get; } = new List<string>();

    public List<string> Names { get; } = new List<string>();

    public List<List<Segment>> Lines { get; } = new List<List<Segment>>();

    // The text of each source, in step with Sources; null when the map carried none.
    public List<string?>? Contents { get; set; }

    // "sources" are resolved against mapDirectory.
    public static SourceMap Parse(string json, string mapDirectory)
    {
        Dictionary<string, object?> root = Json.Parse(json).AsObject()
            ?? throw new FormatException("The source map is not a JSON object.");
        if (root.ContainsKey("sections"))
        {
            throw new FormatException("Indexed source maps are not supported.");
        }

        var map = new SourceMap();
        string sourceRoot = root.GetString("sourceRoot") ?? string.Empty;
        foreach (object? source in root.Get("sources").AsArray() ?? new List<object?>())
        {
            map.AddSource(ResolveSource(mapDirectory, sourceRoot, source as string ?? string.Empty));
        }

        foreach (object? name in root.Get("names").AsArray() ?? new List<object?>())
        {
            map.Names.Add(name as string ?? string.Empty);
        }

        if (root.Get("sourcesContent").AsArray() is List<object?> contents)
        {
            map.Contents = map.Sources.Select((_, i) => i < contents.Count ? contents[i] as string : null).ToList();
        }

        map.Decode(root.GetString("mappings") ?? string.Empty);
        return map;
    }

    // Makes one file the source of every mapped position.
    public void PointAt(string source)
    {
        Sources.Clear();
        _sourceIndex.Clear();
        Contents = null;
        AddSource(source);
        foreach (List<Segment> line in Lines)
        {
            for (int i = 0; i < line.Count; i++)
            {
                Segment s = line[i];
                if (s.Source > 0)
                {
                    s.Source = 0;
                    line[i] = s;
                }
            }
        }
    }

    // Makes room for lines put into the generated file at a line index.
    public void InsertEmptyLines(int at, int count)
    {
        while (Lines.Count < at)
        {
            Lines.Add(new List<Segment>());
        }

        for (int i = 0; i < count; i++)
        {
            Lines.Insert(at, new List<Segment>());
        }
    }

    // Carries each position on through the map of the file this one was made from.
    public SourceMap Through(SourceMap upstream)
    {
        var result = new SourceMap();
        foreach (string source in upstream.Sources)
        {
            result.AddSource(source);
        }

        result.Contents = upstream.Contents == null ? null : new List<string?>(upstream.Contents);
        foreach (List<Segment> line in Lines)
        {
            var segments = new List<Segment>(line.Count);
            foreach (Segment s in line)
            {
                var mapped = new Segment { GenCol = s.GenCol, Source = -1, Name = -1 };
                if (s.Source >= 0 && upstream.TryLookup(s.SrcLine, s.SrcCol, out Segment origin))
                {
                    mapped.Source = origin.Source;
                    mapped.SrcLine = origin.SrcLine;
                    mapped.SrcCol = origin.SrcCol;
                }

                segments.Add(mapped);
            }

            result.Lines.Add(segments);
        }

        return result;
    }

    private static string ResolveSource(string mapDirectory, string sourceRoot, string raw)
    {
        if (raw.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
        {
            return Path.GetFullPath(new Uri(raw).LocalPath);
        }

        if (PathUtil.HasUrlScheme(raw) || PathUtil.HasUrlScheme(sourceRoot))
        {
            return sourceRoot.Length > 0 && !PathUtil.HasUrlScheme(raw) ? sourceRoot.TrimEnd('/') + "/" + raw : raw;
        }

        string path = raw.IndexOf('%') >= 0 ? Uri.UnescapeDataString(raw) : raw;
        if (sourceRoot.Length > 0)
        {
            path = sourceRoot.TrimEnd('/', '\\') + "/" + path;
        }

        try
        {
            return Path.GetFullPath(Path.Combine(mapDirectory, path));
        }
        catch (ArgumentException)
        {
            return raw;
        }
        catch (NotSupportedException)
        {
            return raw;
        }
    }

    private int AddSource(string source)
    {
        // Duplicates are kept on load so segment indexes stay valid; Append dedupes.
        Sources.Add(source);
        if (!_sourceIndex.ContainsKey(source))
        {
            _sourceIndex[source] = Sources.Count - 1;
        }

        return Sources.Count - 1;
    }

    private void Decode(string mappings)
    {
        int src = 0, srcLine = 0, srcCol = 0, name = 0, genCol = 0;
        var line = new List<Segment>();
        int i = 0, n = mappings.Length;
        while (i < n)
        {
            char c = mappings[i];
            if (c == ';')
            {
                Lines.Add(line);
                line = new List<Segment>();
                genCol = 0;
                i++;
                continue;
            }

            if (c == ',')
            {
                i++;
                continue;
            }

            var seg = new Segment { Source = -1, Name = -1 };
            genCol += ReadVlq(mappings, ref i);
            seg.GenCol = genCol;
            if (HasMore(mappings, i))
            {
                src += ReadVlq(mappings, ref i);
                srcLine += ReadVlq(mappings, ref i);
                srcCol += ReadVlq(mappings, ref i);
                seg.Source = src;
                seg.SrcLine = srcLine;
                seg.SrcCol = srcCol;
                if (HasMore(mappings, i))
                {
                    name += ReadVlq(mappings, ref i);
                    seg.Name = name;
                }
            }

            line.Add(seg);
        }

        Lines.Add(line);
    }

    private static bool HasMore(string s, int i) => i < s.Length && s[i] != ',' && s[i] != ';';

    private static int ReadVlq(string s, ref int pos)
    {
        int result = 0, shift = 0;
        while (true)
        {
            if (pos >= s.Length)
            {
                throw new FormatException("The source map mappings are truncated.");
            }

            char c = s[pos++];
            int digit = c < 128 ? Base64Values[c] : -1;
            if (digit < 0)
            {
                throw new FormatException("The source map mappings contain an invalid character.");
            }

            result |= (digit & 31) << shift;
            shift += 5;
            if ((digit & 32) == 0)
            {
                break;
            }
        }

        return (result & 1) != 0 ? -(result >> 1) : result >> 1;
    }

    private static void WriteVlq(StringBuilder sb, int value)
    {
        int v = value < 0 ? ((-value) << 1) | 1 : value << 1;
        do
        {
            int digit = v & 31;
            v >>= 5;
            if (v > 0)
            {
                digit |= 32;
            }

            sb.Append(Base64[digit]);
        }
        while (v > 0);
    }

    private static sbyte[] BuildDecodeTable()
    {
        var table = new sbyte[128];
        for (int i = 0; i < table.Length; i++)
        {
            table[i] = -1;
        }

        for (int i = 0; i < Base64.Length; i++)
        {
            table[Base64[i]] = (sbyte)i;
        }

        return table;
    }

    // Appends another map; lineCount is how many generated lines it contributes.
    public void Append(SourceMap other, int lineCount)
    {
        var sourceRemap = new int[other.Sources.Count];
        for (int i = 0; i < sourceRemap.Length; i++)
        {
            string source = other.Sources[i];
            if (!_sourceIndex.TryGetValue(source, out int index))
            {
                index = Sources.Count;
                Sources.Add(source);
                _sourceIndex[source] = index;
            }

            sourceRemap[i] = index;
        }

        var nameRemap = new int[other.Names.Count];
        for (int i = 0; i < nameRemap.Length; i++)
        {
            string name = other.Names[i];
            if (!_nameIndex.TryGetValue(name, out int index))
            {
                index = Names.Count;
                Names.Add(name);
                _nameIndex[name] = index;
            }

            nameRemap[i] = index;
        }

        for (int l = 0; l < lineCount; l++)
        {
            var segments = new List<Segment>();
            if (l < other.Lines.Count)
            {
                foreach (Segment s in other.Lines[l])
                {
                    Segment copy = s;
                    if (copy.Source >= 0)
                    {
                        copy.Source = copy.Source < sourceRemap.Length ? sourceRemap[copy.Source] : -1;
                    }

                    if (copy.Name >= 0)
                    {
                        copy.Name = copy.Name < nameRemap.Length ? nameRemap[copy.Name] : -1;
                    }

                    segments.Add(copy);
                }
            }

            Lines.Add(segments);
        }
    }

    public void AppendEmptyLines(int count)
    {
        for (int i = 0; i < count; i++)
        {
            Lines.Add(new List<Segment>());
        }
    }

    public void RemoveFirstLine()
    {
        if (Lines.Count > 0)
        {
            Lines.RemoveAt(0);
        }
    }

    // Keeps the map in step with a text replacement inside one generated line.
    public void ApplyEdit(int line, int column, int oldLength, int newLength)
    {
        if (line >= Lines.Count)
        {
            return;
        }

        List<Segment> segments = Lines[line];
        int end = column + oldLength;
        int delta = newLength - oldLength;
        for (int i = segments.Count - 1; i >= 0; i--)
        {
            Segment s = segments[i];
            if (s.GenCol >= end)
            {
                s.GenCol += delta;
                segments[i] = s;
            }
            else if (s.GenCol > column || (s.GenCol == column && newLength == 0 && oldLength > 0))
            {
                if (newLength == 0)
                {
                    segments.RemoveAt(i);
                }
                else
                {
                    s.GenCol = column;
                    segments[i] = s;
                }
            }
        }
    }

    public string ToJson(string mapDirectory, string generatedFileName, string? sourceRoot)
    {
        var sb = new StringBuilder();
        sb.Append("{\"version\":3,\"file\":");
        Json.AppendString(sb, generatedFileName);
        if (!string.IsNullOrEmpty(sourceRoot))
        {
            sb.Append(",\"sourceRoot\":");
            Json.AppendString(sb, sourceRoot!);
        }

        sb.Append(",\"sources\":[");
        for (int i = 0; i < Sources.Count; i++)
        {
            if (i > 0)
            {
                sb.Append(',');
            }

            Json.AppendString(sb, ToSourceUrl(mapDirectory, Sources[i]));
        }

        if (Contents != null)
        {
            sb.Append("],\"sourcesContent\":[");
            for (int i = 0; i < Sources.Count; i++)
            {
                if (i > 0)
                {
                    sb.Append(',');
                }

                if (i < Contents.Count && Contents[i] != null)
                {
                    Json.AppendString(sb, Contents[i]!);
                }
                else
                {
                    sb.Append("null");
                }
            }
        }

        sb.Append("],\"names\":[");
        for (int i = 0; i < Names.Count; i++)
        {
            if (i > 0)
            {
                sb.Append(',');
            }

            Json.AppendString(sb, Names[i]);
        }

        sb.Append("],\"mappings\":\"");
        AppendMappings(sb);
        sb.Append("\"}");
        return sb.ToString();
    }

    private static string ToSourceUrl(string mapDirectory, string source)
    {
        if (PathUtil.HasUrlScheme(source) || !Path.IsPathRooted(source))
        {
            return source;
        }

        string? relative = PathUtil.GetRelativePath(mapDirectory, source);
        return relative != null ? PathUtil.EscapeUrlPath(relative) : new Uri(source).AbsoluteUri;
    }

    private void AppendMappings(StringBuilder sb)
    {
        int src = 0, srcLine = 0, srcCol = 0, name = 0;
        for (int l = 0; l < Lines.Count; l++)
        {
            if (l > 0)
            {
                sb.Append(';');
            }

            int genCol = 0;
            bool first = true;
            foreach (Segment s in Lines[l])
            {
                if (!first)
                {
                    sb.Append(',');
                }

                first = false;
                WriteVlq(sb, s.GenCol - genCol);
                genCol = s.GenCol;
                if (s.Source < 0)
                {
                    continue;
                }

                WriteVlq(sb, s.Source - src);
                WriteVlq(sb, s.SrcLine - srcLine);
                WriteVlq(sb, s.SrcCol - srcCol);
                src = s.Source;
                srcLine = s.SrcLine;
                srcCol = s.SrcCol;
                if (s.Name >= 0)
                {
                    WriteVlq(sb, s.Name - name);
                    name = s.Name;
                }
            }
        }
    }

    // Finds the segment covering a generated position.
    public bool TryLookup(int line, int column, out Segment segment)
    {
        segment = default;
        if (line < 0 || line >= Lines.Count)
        {
            return false;
        }

        bool found = false;
        foreach (Segment s in Lines[line])
        {
            if (s.GenCol > column)
            {
                break;
            }

            segment = s;
            found = true;
        }

        return found && segment.Source >= 0;
    }
}

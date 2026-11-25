using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace WebCondenser.Internal;

internal sealed class JsonParseException : FormatException
{
    public JsonParseException(string message, int line, int column)
        : base(message)
    {
        Line = line;
        Column = column;
    }

    public int Line { get; }

    public int Column { get; }
}

// Small JSON reader that accepts comments and trailing commas.
internal static class Json
{
    private const char ByteOrderMark = (char)0xFEFF;
    private const char LineSeparator = (char)0x2028;
    private const char ParagraphSeparator = (char)0x2029;

    public static object? Parse(string text) => new Parser(text).ParseDocument();

    public static string Quote(string value)
    {
        var sb = new StringBuilder(value.Length + 2);
        AppendString(sb, value);
        return sb.ToString();
    }

    public static void AppendString(StringBuilder sb, string value)
    {
        sb.Append('"');
        foreach (char c in value)
        {
            switch (c)
            {
                case '"': sb.Append("\\\""); break;
                case '\\': sb.Append("\\\\"); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                case '\b': sb.Append("\\b"); break;
                case '\f': sb.Append("\\f"); break;
                default:
                    if (c < 0x20 || c == LineSeparator || c == ParagraphSeparator)
                    {
                        sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        sb.Append(c);
                    }

                    break;
            }
        }

        sb.Append('"');
    }

    private sealed class Parser
    {
        private const int MaxDepth = 256;
        private readonly string _s;
        private int _i;
        private int _depth;

        public Parser(string s)
        {
            _s = s ?? string.Empty;
            if (_s.Length > 0 && _s[0] == ByteOrderMark)
            {
                _i = 1;
            }
        }

        public object? ParseDocument()
        {
            object? value = ParseValue();
            SkipTrivia();
            if (_i < _s.Length)
            {
                throw Error("Unexpected content after the end of the document.");
            }

            return value;
        }

        private object? ParseValue()
        {
            SkipTrivia();
            if (_i >= _s.Length)
            {
                throw Error("Unexpected end of file.");
            }

            char c = _s[_i];
            switch (c)
            {
                case '{': return ParseObject();
                case '[': return ParseArray();
                case '"':
                case '\'': return ParseString();
                case 't': Expect("true"); return true;
                case 'f': Expect("false"); return false;
                case 'n': Expect("null"); return null;
                default:
                    if (c == '-' || (c >= '0' && c <= '9'))
                    {
                        return ParseNumber();
                    }

                    throw Error($"Unexpected character '{c}'.");
            }
        }

        private Dictionary<string, object?> ParseObject()
        {
            Enter();
            _i++;
            var result = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            while (true)
            {
                SkipTrivia();
                if (_i >= _s.Length)
                {
                    throw Error("Unterminated object.");
                }

                if (_s[_i] == '}')
                {
                    _i++;
                    break;
                }

                if (_s[_i] != '"' && _s[_i] != '\'')
                {
                    throw Error("Expected a property name.");
                }

                string name = ParseString();
                SkipTrivia();
                if (_i >= _s.Length || _s[_i] != ':')
                {
                    throw Error("Expected ':' after the property name.");
                }

                _i++;
                result[name] = ParseValue();
                SkipTrivia();
                if (_i < _s.Length && _s[_i] == ',')
                {
                    _i++;
                }
                else if (_i >= _s.Length || _s[_i] != '}')
                {
                    throw Error("Expected ',' or '}'.");
                }
            }

            _depth--;
            return result;
        }

        private List<object?> ParseArray()
        {
            Enter();
            _i++;
            var result = new List<object?>();
            while (true)
            {
                SkipTrivia();
                if (_i >= _s.Length)
                {
                    throw Error("Unterminated array.");
                }

                if (_s[_i] == ']')
                {
                    _i++;
                    break;
                }

                result.Add(ParseValue());
                SkipTrivia();
                if (_i < _s.Length && _s[_i] == ',')
                {
                    _i++;
                }
                else if (_i >= _s.Length || _s[_i] != ']')
                {
                    throw Error("Expected ',' or ']'.");
                }
            }

            _depth--;
            return result;
        }

        private string ParseString()
        {
            char quote = _s[_i++];
            StringBuilder? sb = null;
            int start = _i;
            while (true)
            {
                if (_i >= _s.Length)
                {
                    throw Error("Unterminated string.");
                }

                char c = _s[_i];
                if (c == quote)
                {
                    string tail = _s.Substring(start, _i - start);
                    _i++;
                    return sb == null ? tail : sb.Append(tail).ToString();
                }

                if (c != '\\')
                {
                    _i++;
                    continue;
                }

                sb ??= new StringBuilder();
                sb.Append(_s, start, _i - start);
                _i++;
                if (_i >= _s.Length)
                {
                    throw Error("Unterminated string.");
                }

                char e = _s[_i++];
                switch (e)
                {
                    case 'n': sb.Append('\n'); break;
                    case 'r': sb.Append('\r'); break;
                    case 't': sb.Append('\t'); break;
                    case 'b': sb.Append('\b'); break;
                    case 'f': sb.Append('\f'); break;
                    case 'u':
                        if (_i + 4 > _s.Length ||
                            !int.TryParse(_s.Substring(_i, 4), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out int code))
                        {
                            throw Error("Invalid \\u escape.");
                        }

                        sb.Append((char)code);
                        _i += 4;
                        break;
                    default: sb.Append(e); break;
                }

                start = _i;
            }
        }

        private object ParseNumber()
        {
            int start = _i;
            bool integral = true;
            if (_s[_i] == '-')
            {
                _i++;
            }

            while (_i < _s.Length)
            {
                char c = _s[_i];
                if (c >= '0' && c <= '9')
                {
                    _i++;
                }
                else if (c == '.' || c == 'e' || c == 'E' || c == '+' || c == '-')
                {
                    integral = false;
                    _i++;
                }
                else
                {
                    break;
                }
            }

            string text = _s.Substring(start, _i - start);
            if (integral && long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long l))
            {
                return l;
            }

            if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double d))
            {
                return d;
            }

            _i = start;
            throw Error($"Invalid number '{text}'.");
        }

        private void Expect(string word)
        {
            if (string.CompareOrdinal(_s, _i, word, 0, word.Length) != 0)
            {
                throw Error("Unexpected token.");
            }

            _i += word.Length;
        }

        private void Enter()
        {
            if (++_depth > MaxDepth)
            {
                throw Error("The document is nested too deeply.");
            }
        }

        private void SkipTrivia()
        {
            while (_i < _s.Length)
            {
                char c = _s[_i];
                if (c == ' ' || c == '\t' || c == '\r' || c == '\n')
                {
                    _i++;
                }
                else if (c == '/' && _i + 1 < _s.Length && _s[_i + 1] == '/')
                {
                    int end = _s.IndexOf('\n', _i);
                    _i = end < 0 ? _s.Length : end + 1;
                }
                else if (c == '/' && _i + 1 < _s.Length && _s[_i + 1] == '*')
                {
                    int end = _s.IndexOf("*/", _i + 2, StringComparison.Ordinal);
                    if (end < 0)
                    {
                        throw Error("Unterminated comment.");
                    }

                    _i = end + 2;
                }
                else
                {
                    break;
                }
            }
        }

        private JsonParseException Error(string message)
        {
            int line = 1, column = 1;
            int limit = Math.Min(_i, _s.Length);
            for (int k = 0; k < limit; k++)
            {
                if (_s[k] == '\n')
                {
                    line++;
                    column = 1;
                }
                else
                {
                    column++;
                }
            }

            return new JsonParseException(message, line, column);
        }
    }
}

internal static class JsonExtensions
{
    public static Dictionary<string, object?>? AsObject(this object? value) => value as Dictionary<string, object?>;

    public static List<object?>? AsArray(this object? value) => value as List<object?>;

    public static object? Get(this Dictionary<string, object?> obj, string key) =>
        obj.TryGetValue(key, out object? value) ? value : null;

    public static string? GetString(this Dictionary<string, object?> obj, string key) => obj.Get(key) as string;
}

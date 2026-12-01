using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using WebCondenser.Internal;

namespace WebCondenser;

// One user's settings for every host: settings.json in %LOCALAPPDATA%\WebCondenser.
public sealed class UserSettings
{
    public const string FileName = "settings.json";

    private readonly List<Diagnostic> _diagnostics = new List<Diagnostic>();

    public static string DefaultFile =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WebCondenser", FileName);

    // npm-compatible registry tried before npmjs.org.
    public string? MirrorUrl { get; set; }

    // Where downloaded engines are kept; may contain environment variables.
    public string? CacheDirectory { get; set; }

    // Never download an engine.
    public bool Offline { get; set; }

    // Folders outside a solution that the extension may write a project's outputs to.
    public List<string> OutputFolders { get; } = new List<string>();

    public IReadOnlyList<Diagnostic> Diagnostics => _diagnostics;

    public bool HasErrors => _diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error);

    public static bool IsValidMirrorUrl(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp);

    // A missing file gives the defaults.
    public static UserSettings Load(string? file = null)
    {
        file ??= DefaultFile;
        var settings = new UserSettings();
        if (!File.Exists(file))
        {
            return settings;
        }

        try
        {
            string text;
            using (var reader = new StreamReader(file, Encoding.UTF8, detectEncodingFromByteOrderMarks: true))
            {
                text = reader.ReadToEnd();
            }

            Dictionary<string, object?>? root = Json.Parse(text).AsObject();
            if (root == null)
            {
                settings.Error(file, "The file must contain an object.");
                return settings;
            }

            settings.MirrorUrl = settings.ReadText(root, "engineMirror", file);
            settings.CacheDirectory = settings.ReadText(root, "engineCache", file);
            if (settings.MirrorUrl != null && !IsValidMirrorUrl(settings.MirrorUrl))
            {
                settings.Error(file, $"'engineMirror' must be an http or https address, not '{settings.MirrorUrl}'.");
                settings.MirrorUrl = null;
            }

            object? offline = root.Get("offline");
            if (offline is bool value)
            {
                settings.Offline = value;
            }
            else if (offline != null)
            {
                settings.Error(file, "'offline' must be true or false.");
            }

            object? folders = root.Get("outputFolders");
            if (folders is List<object?> list && list.All(f => f is string))
            {
                settings.OutputFolders.AddRange(list.Cast<string>().Select(f => f.Trim()).Where(f => f.Length > 0));
            }
            else if (folders != null)
            {
                settings.Error(file, "'outputFolders' must be a list of folders.");
            }
        }
        catch (JsonParseException ex)
        {
            settings._diagnostics.Add(new Diagnostic(DiagnosticSeverity.Error, DiagnosticCodes.SettingsInvalid, ex.Message, file, ex.Line, ex.Column));
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
        {
            settings.Error(file, ex.Message);
        }

        return settings;
    }

    // Writes the values that differ from the defaults; the file is this tool's own.
    public void Save(string? file = null)
    {
        file ??= DefaultFile;
        var members = new List<string>();
        if (!string.IsNullOrWhiteSpace(MirrorUrl))
        {
            members.Add("  \"engineMirror\": " + Json.Quote(MirrorUrl!.Trim()));
        }

        if (!string.IsNullOrWhiteSpace(CacheDirectory))
        {
            members.Add("  \"engineCache\": " + Json.Quote(CacheDirectory!.Trim()));
        }

        if (Offline)
        {
            members.Add("  \"offline\": true");
        }

        string newline = Environment.NewLine;
        if (OutputFolders.Count > 0)
        {
            members.Add("  \"outputFolders\": [" + newline + string.Join("," + newline, OutputFolders.Select(f => "    " + Json.Quote(f))) + newline + "  ]");
        }

        string body = members.Count == 0 ? string.Empty : string.Join("," + newline, members) + newline;
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
        File.WriteAllText(file, "{" + newline + body + "}" + newline, new UTF8Encoding(false));
    }

    private string? ReadText(Dictionary<string, object?> root, string key, string file)
    {
        object? value = root.Get(key);
        if (value is string text)
        {
            return string.IsNullOrWhiteSpace(text) ? null : text.Trim();
        }

        if (value != null)
        {
            Error(file, $"'{key}' must be text.");
        }

        return null;
    }

    private void Error(string file, string message) =>
        _diagnostics.Add(new Diagnostic(DiagnosticSeverity.Error, DiagnosticCodes.SettingsInvalid, message, file));
}

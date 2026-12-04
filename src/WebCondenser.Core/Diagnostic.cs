using System.Globalization;
using System.Text;

namespace WebCondenser;

public enum DiagnosticSeverity
{
    Info,
    Warning,
    Error,
}

public sealed class Diagnostic
{
    public Diagnostic(DiagnosticSeverity severity, string code, string message, string? file = null, int line = 0, int column = 0)
    {
        Severity = severity;
        Code = code;
        Message = message;
        File = file;
        Line = line;
        Column = column;
    }

    public DiagnosticSeverity Severity { get; }

    public string Code { get; }

    public string Message { get; }

    public string? File { get; }

    // 1-based; 0 when unknown.
    public int Line { get; }

    // 1-based; 0 when unknown.
    public int Column { get; }

    // MSBuild's canonical format.
    public override string ToString()
    {
        var sb = new StringBuilder();
        if (!string.IsNullOrEmpty(File))
        {
            sb.Append(File);
            if (Line > 0)
            {
                sb.Append('(').Append(Line.ToString(CultureInfo.InvariantCulture));
                if (Column > 0)
                {
                    sb.Append(',').Append(Column.ToString(CultureInfo.InvariantCulture));
                }

                sb.Append(')');
            }

            sb.Append(": ");
        }

        sb.Append(Severity == DiagnosticSeverity.Error ? "error" : Severity == DiagnosticSeverity.Warning ? "warning" : "message");
        return sb.Append(' ').Append(Code).Append(": ").Append(Message).ToString();
    }
}

public static class DiagnosticCodes
{
    public const string ConfigInvalid = "WC1001";
    public const string BundleInvalid = "WC1002";
    public const string InputNotFound = "WC1003";
    public const string NoInputs = "WC1004";
    public const string HtmlNotSupported = "WC1005";
    public const string OptionNotSupported = "WC1006";
    public const string OutputTypeNotSupported = "WC1007";
    public const string PatternMatchedNothing = "WC1008";
    public const string SettingsInvalid = "WC1009";
    public const string ConfigIgnored = "WC1010";
    public const string ImportSkipped = "WC1011";
    public const string CompilerNotSupported = "WC1012";
    public const string CompileEntryInvalid = "WC1013";
    public const string ConfigNotFound = "WC1014";
    public const string ImportLeftOut = "WC1015";
    public const string ProjectFileOutdated = "WC1016";
    public const string AlreadyPresent = "WC1017";
    public const string ImportInstead = "WC1018";
    public const string ProjectFileNotEditable = "WC1019";
    public const string PatternInvalid = "WC1020";
    public const string NotPresent = "WC1021";
    public const string ScriptsNoLongerEs5 = "WC1022";

    public const string EngineError = "WC2001";
    public const string EngineWarning = "WC2002";
    public const string EngineFailed = "WC2003";
    public const string EngineMissing = "WC2004";
    public const string ErrorsNotIgnored = "WC2005";
    public const string TargetTooLow = "WC2006";
    public const string EngineChanged = "WC2007";

    public const string WriteFailed = "WC3001";
    public const string OutputNotAllowed = "WC3002";
}

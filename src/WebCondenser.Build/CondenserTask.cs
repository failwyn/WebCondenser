using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Microsoft.Build.Framework;

namespace WebCondenser.Build;

public abstract class CondenserTask : ITask, ICancelableTask
{
    private const string Sender = "WebCondenser";
    private static readonly string[] ConfigFiles = { BundleConfig.DefaultFileName, CompileConfig.DefaultFileName, ProjectSettings.FileName };
    private readonly CancellationTokenSource _cancel = new CancellationTokenSource();
    private bool _failed;

    public IBuildEngine BuildEngine { get; set; } = null!;

    public ITaskHost HostObject { get; set; } = null!;

    [Required]
    public string ProjectDirectory { get; set; } = string.Empty;

    // Named in messages that have no file of their own.
    public string? ProjectFile { get; set; }

    protected CancellationToken Cancellation => _cancel.Token;

    public void Cancel() => _cancel.Cancel();

    public bool Execute()
    {
        string directory = Path.GetFullPath(ProjectDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (!ConfigFiles.Any(f => File.Exists(Path.Combine(directory, f))))
        {
            return true;
        }

        // A project built for several target frameworks runs this once per framework, side by side.
        using var gate = new Mutex(false, "WebCondenser-" + Hash(directory));
        bool held = false;
        try
        {
            try
            {
                held = WaitHandle.WaitAny(new[] { gate, _cancel.Token.WaitHandle }) == 0;
            }
            catch (AbandonedMutexException)
            {
                held = true;
            }

            return held && Run(directory) && !_failed;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        finally
        {
            if (held)
            {
                gate.ReleaseMutex();
            }
        }
    }

    protected abstract bool Run(string directory);

    protected static string Relative(string directory, string file) =>
        file.StartsWith(directory + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ? file.Substring(directory.Length + 1) : file;

    protected void Message(MessageImportance importance, string text) =>
        BuildEngine.LogMessageEvent(new BuildMessageEventArgs(text, null, Sender, importance));

    protected void Report(IEnumerable<Diagnostic> diagnostics)
    {
        foreach (Diagnostic diagnostic in diagnostics)
        {
            Report(diagnostic);
        }
    }

    protected void Report(Diagnostic diagnostic)
    {
        string? file = string.IsNullOrEmpty(diagnostic.File) ? ProjectFile : diagnostic.File;
        switch (diagnostic.Severity)
        {
            case DiagnosticSeverity.Error:
                _failed = true;
                BuildEngine.LogErrorEvent(new BuildErrorEventArgs(null, diagnostic.Code, file, diagnostic.Line, diagnostic.Column, 0, 0, diagnostic.Message, null, Sender));
                break;
            case DiagnosticSeverity.Warning:
                BuildEngine.LogWarningEvent(new BuildWarningEventArgs(null, diagnostic.Code, file, diagnostic.Line, diagnostic.Column, 0, 0, diagnostic.Message, null, Sender));
                break;
            default:
                Message(MessageImportance.Normal, diagnostic.Message);
                break;
        }
    }

    private static string Hash(string directory)
    {
        using SHA256 sha = SHA256.Create();
        byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(directory.ToUpperInvariant()));
        return BitConverter.ToString(hash, 0, 16).Replace("-", string.Empty);
    }
}

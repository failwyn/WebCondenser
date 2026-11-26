using System;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Microsoft.VisualStudio.Extensibility;
using Microsoft.VisualStudio.Extensibility.Documents;

namespace WebCondenser.Vsix;

// Writes to the WebCondenser pane of the Output window, in the order lines were given.
internal sealed class OutputLog
{
    // Set WEBCONDENSER_LOG to a file path to also keep the lines on disk.
    private readonly string? _file = Environment.GetEnvironmentVariable("WEBCONDENSER_LOG");
    private readonly Channel<string> _lines = Channel.CreateUnbounded<string>(new UnboundedChannelOptions { SingleReader = true });
    private readonly VisualStudioExtensibility _extensibility;
    private OutputChannel? _pane;

    public OutputLog(VisualStudioExtensibility extensibility)
    {
        _extensibility = extensibility;
        _ = Task.Run(PumpAsync);
    }

    public void Write(string line) => _lines.Writer.TryWrite(line);

    public void Write(Diagnostic diagnostic) => Write(diagnostic.ToString());

    private async Task PumpAsync()
    {
        bool paneFailed = false;
        await foreach (string line in _lines.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            ToFile(line);
            if (paneFailed)
            {
                continue;
            }

            try
            {
                if (_pane == null)
                {
                    _pane = await _extensibility.Views().Output.CreateOutputChannelAsync("WebCondenser", CancellationToken.None).ConfigureAwait(false);
                    ToFile("output pane created");
                }

                await _pane.Writer.WriteLineAsync(line).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                paneFailed = true;
                ToFile("output pane unavailable: " + ex.Message);
            }
        }
    }

    private void ToFile(string line)
    {
        if (string.IsNullOrEmpty(_file))
        {
            return;
        }

        try
        {
            File.AppendAllText(_file, DateTime.Now.ToString("HH:mm:ss.fff ", CultureInfo.InvariantCulture) + line + Environment.NewLine);
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
        {
        }
    }
}
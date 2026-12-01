using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace WebCondenser.Vsix.Tests;

// Stands in for the person at the keyboard: records each question and gives the same answer to all.
internal sealed class FakePrompt : IUserPrompt
{
    public List<string> Asked { get; } = new List<string>();

    public bool Answer { get; set; }

    public Task<bool> ConfirmAsync(string message, CancellationToken cancellationToken)
    {
        Asked.Add(message);
        return Task.FromResult(Answer);
    }
}

internal sealed class FakeSolution : ISolutionInfo
{
    public List<string> ProjectFiles { get; } = new List<string>();

    public string? Directory { get; set; }

    // True while the project system is not answering.
    public bool NotReady { get; set; }

    public Task<IReadOnlyList<string>> GetProjectFilesAsync(CancellationToken cancellationToken) =>
        NotReady ? throw new InvalidOperationException("The project system is not ready.") : Task.FromResult<IReadOnlyList<string>>(ProjectFiles.ToList());

    public Task<string?> GetDirectoryAsync(CancellationToken cancellationToken) => Task.FromResult(NotReady ? null : Directory);
}

internal sealed class FakeLog : ILog
{
    private readonly List<string> _lines = new List<string>();

    public string[] Lines
    {
        get
        {
            lock (_lines)
            {
                return _lines.ToArray();
            }
        }
    }

    public void Write(string line)
    {
        lock (_lines)
        {
            _lines.Add(line);
        }
    }

    public int Count(string text) => Lines.Count(l => l.Contains(text, StringComparison.Ordinal));
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.Extensibility;
using Microsoft.VisualStudio.Extensibility.Shell;
using Microsoft.VisualStudio.ProjectSystem.Query;

namespace WebCondenser.Vsix;

// The parts of Visual Studio that the extension's own decisions depend on, so that those can be run without one.
internal interface IUserPrompt
{
    // A question with OK and Cancel; true for OK.
    Task<bool> ConfirmAsync(string message, CancellationToken cancellationToken);
}

internal interface ISolutionInfo
{
    // The project file of every project in the solution. Throws while the project system is not ready.
    Task<IReadOnlyList<string>> GetProjectFilesAsync(CancellationToken cancellationToken);

    // The solution's folder; null when there is none.
    Task<string?> GetDirectoryAsync(CancellationToken cancellationToken);
}

internal interface ILog
{
    void Write(string line);
}

internal static class LogExtensions
{
    public static void Write(this ILog log, Diagnostic diagnostic) => log.Write(diagnostic.ToString());
}

internal sealed class ShellPrompt : IUserPrompt
{
    private readonly VisualStudioExtensibility _extensibility;

    public ShellPrompt(VisualStudioExtensibility extensibility)
    {
        _extensibility = extensibility;
    }

    public Task<bool> ConfirmAsync(string message, CancellationToken cancellationToken) =>
        _extensibility.Shell().ShowPromptAsync(message, PromptOptions.OKCancel, cancellationToken);
}

internal sealed class SolutionQuery : ISolutionInfo
{
    private readonly VisualStudioExtensibility _extensibility;

    public SolutionQuery(VisualStudioExtensibility extensibility)
    {
        _extensibility = extensibility;
    }

    public async Task<IReadOnlyList<string>> GetProjectFilesAsync(CancellationToken cancellationToken)
    {
        IQueryResults<IProjectSnapshot> projects = await _extensibility.Workspaces()
            .QueryProjectsAsync(p => p.With(x => x.Path), cancellationToken)
            .ConfigureAwait(false);
        return projects.Select(p => p.Path).Where(p => !string.IsNullOrEmpty(p)).Select(p => p!).ToList();
    }

    public async Task<string?> GetDirectoryAsync(CancellationToken cancellationToken)
    {
        try
        {
            IQueryResults<ISolutionSnapshot> solutions = await _extensibility.Workspaces()
                .QuerySolutionAsync(s => s.With(x => x.Directory), cancellationToken)
                .ConfigureAwait(false);
            return solutions.Select(s => s.Directory).FirstOrDefault(d => !string.IsNullOrEmpty(d));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException && ex is not OperationCanceledException)
        {
            // The project system is not ready or is closing.
            return null;
        }
    }
}

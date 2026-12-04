using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.Extensibility;
using Microsoft.VisualStudio.Extensibility.Documents;
using Microsoft.VisualStudio.Extensibility.Languages;
using Microsoft.VisualStudio.Extensibility.Shell;
using Microsoft.VisualStudio.ProjectSystem.Query;
using VsRange = Microsoft.VisualStudio.RpcContracts.Utilities.Range;
using VsSeverity = Microsoft.VisualStudio.RpcContracts.DiagnosticManagement.DiagnosticSeverity;

namespace WebCondenser.Vsix;

// The parts of Visual Studio that the extension's own decisions depend on, so that those can be run without one.
internal interface IUserPrompt
{
    // A question with OK and Cancel; true for OK.
    Task<bool> ConfirmAsync(string message, CancellationToken cancellationToken);

    // A message with OK.
    Task TellAsync(string message, CancellationToken cancellationToken);
}

internal interface IProjectPackages
{
    // The version of the package the loaded project references; empty when set elsewhere, null when it has none.
    Task<string?> FindAsync(string project, string packageId, CancellationToken cancellationToken);

    // Has Visual Studio install the package. Throws when it will not.
    Task InstallAsync(string project, string packageId, string version, CancellationToken cancellationToken);

    // What NuGet's last restore of the project says about the package.
    PackageRestore GetRestore(string project, string packageId);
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

internal interface IErrorList
{
    // Replaces what the Error List shows for one file; an empty list takes the file's entries away.
    Task ShowAsync(string file, IReadOnlyList<Diagnostic> problems, CancellationToken cancellationToken);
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

    public Task TellAsync(string message, CancellationToken cancellationToken) =>
        _extensibility.Shell().ShowPromptAsync(message, PromptOptions.OK, cancellationToken);
}

internal sealed class ErrorList : IErrorList
{
    private const string Name = "WebCondenser";

    private readonly VisualStudioExtensibility _extensibility;
    private DiagnosticsReporter? _reporter;

    public ErrorList(VisualStudioExtensibility extensibility)
    {
        _extensibility = extensibility;
    }

    public async Task ShowAsync(string file, IReadOnlyList<Diagnostic> problems, CancellationToken cancellationToken)
    {
        _reporter ??= _extensibility.Languages().GetDiagnosticsReporter(Name);
        var document = new Uri(file);
        await _reporter.ClearDiagnosticsAsync(document, cancellationToken).ConfigureAwait(false);
        if (problems.Count > 0)
        {
            await _reporter.ReportDiagnosticsAsync(problems.Select(p => Entry(document, p)), cancellationToken).ConfigureAwait(false);
        }
    }

    private static DocumentDiagnostic Entry(Uri document, Diagnostic problem)
    {
        // Lines and columns count from 1 here and from 0 there.
        var line = Math.Max(problem.Line - 1, 0);
        var column = Math.Max(problem.Column - 1, 0);
        return new DocumentDiagnostic(document, new VsRange(line, column, line, column), problem.Message)
        {
            ErrorCode = problem.Code,
            ProviderName = Name,
            Severity = problem.Severity == DiagnosticSeverity.Error ? VsSeverity.Error
                : problem.Severity == DiagnosticSeverity.Warning ? VsSeverity.Warning
                : VsSeverity.Information,
        };
    }
}

internal sealed class ProjectPackages : IProjectPackages
{
    private readonly VisualStudioExtensibility _extensibility;

    public ProjectPackages(VisualStudioExtensibility extensibility)
    {
        _extensibility = extensibility;
    }

    public async Task<string?> FindAsync(string project, string packageId, CancellationToken cancellationToken)
    {
        try
        {
            var found = await _extensibility.Workspaces().QueryProjectsAsync(
                p => p.Where(x => x.Path == project)
                      .With(x => x.ActiveConfigurations.With(c => c.PackageReferences.With(r => r.Name).With(r => r.Version))),
                cancellationToken);

            var reference = found
                .SelectMany(p => p.ActiveConfigurations)
                .SelectMany(c => c.PackageReferences)
                .FirstOrDefault(r => string.Equals(r.Name, packageId, StringComparison.OrdinalIgnoreCase));
            return reference == null ? null : reference.Version ?? string.Empty;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException && ex is not OperationCanceledException)
        {
            // The project is being loaded again, or is of a kind that has no such list.
            return null;
        }
    }

    public Task InstallAsync(string project, string packageId, string version, CancellationToken cancellationToken) =>
        _extensibility.Workspaces().UpdateProjectsAsync(
            p => p.Where(x => x.Path == project),
            p => p.AddPackageReference(packageId, version),
            cancellationToken);

    public PackageRestore GetRestore(string project, string packageId) => PackageRestore.Read(project, packageId);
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
        var projects = await _extensibility.Workspaces()
            .QueryProjectsAsync(p => p.With(x => x.Path), cancellationToken)
            .ConfigureAwait(false);
        return projects.Select(p => p.Path).Where(p => !string.IsNullOrEmpty(p)).Select(p => p!).ToList();
    }

    public async Task<string?> GetDirectoryAsync(CancellationToken cancellationToken)
    {
        try
        {
            var solutions = await _extensibility.Workspaces()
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

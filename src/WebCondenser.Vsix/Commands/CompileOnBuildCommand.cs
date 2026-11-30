using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.Extensibility;
using Microsoft.VisualStudio.Extensibility.Commands;
using Microsoft.VisualStudio.Extensibility.Shell;
using Microsoft.VisualStudio.ProjectSystem.Query;

namespace WebCondenser.Vsix.Commands;

// Adds the build package to the selected item's project, so that every build compiles and bundles.
[VisualStudioContribution]
internal sealed class CompileOnBuildCommand : Command
{
    private const string Effect = "Its stylesheets and bundles are now made on every build, on a build server too.";

    private readonly SolutionWatcher _watcher;
    private readonly OutputLog _log;

    public CompileOnBuildCommand(SolutionWatcher watcher, OutputLog log)
    {
        _watcher = watcher;
        _log = log;
    }

    public override CommandConfiguration CommandConfiguration => new("Compile on Build")
    {
        TooltipText = "Add the WebCondenser.Build package to this project, so its stylesheets and bundles are made on every build, on a build server too",
    };

    public override async Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
    {
        string? selected = await Selection.GetPathAsync(context, cancellationToken);
        string? project = selected == null ? null : ProjectFileOf(selected, await _watcher.GetProjectFilesAsync(cancellationToken));
        if (project == null)
        {
            await SayAsync("Select a project, or a file in one, to turn Compile on Build on for it.", cancellationToken);
            return;
        }

        string name = Path.GetFileNameWithoutExtension(project);
        try
        {
            // Visual Studio also knows of a reference made in a shared props file; the files know of one it has not loaded.
            string? present = await FindReferenceAsync(project, cancellationToken) ?? ProjectPackageEditor.FindReference(project, BuildPackage.Id);
            if (present != null)
            {
                await SayAsync($"Compile on Build is already on for {name}: it references {(BuildPackage.Id + " " + present).TrimEnd()}.", cancellationToken);
                return;
            }

            if (ProjectPackageEditor.IsSdkStyle(project))
            {
                await AddToProjectFileAsync(project, name, cancellationToken);
            }
            else
            {
                await AddThroughVisualStudioAsync(project, name, cancellationToken);
            }
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
        {
            _log.Write($"[{name}] Compile on Build: {ex.Message}");
            await SayAsync($"{BuildPackage.Id} could not be added to {name}: {ex.Message}", cancellationToken);
        }
    }

    // An SDK-style project: the reference is written into the project file, which Visual Studio then loads again.
    private async Task AddToProjectFileAsync(string project, string name, CancellationToken cancellationToken)
    {
        string? central = ProjectPackageEditor.FindCentralFile(project);
        ProjectFileEdit edit = await Task.Run(() => ProjectPackageEditor.AddReference(project, BuildPackage.Id, BuildPackage.Version), cancellationToken);
        foreach (Diagnostic diagnostic in edit.Diagnostics)
        {
            _log.Write(diagnostic);
        }

        if (!edit.Changed)
        {
            await SayAsync(edit.Diagnostics.Select(d => d.Message).FirstOrDefault() ?? $"{Path.GetFileName(project)} was not changed.", cancellationToken);
            return;
        }

        string where = Path.GetFileName(project) + (central == null ? string.Empty : $", with its version in {ProjectPackageEditor.CentralFileName}");
        _log.Write($"[{name}] Compile on Build is on: {BuildPackage.Id} {BuildPackage.Version} added to {where}");

        bool loaded = false;
        for (int i = 0; i < 15 && !loaded; i++)
        {
            await Task.Delay(1000, cancellationToken);
            loaded = await FindReferenceAsync(project, cancellationToken) != null;
        }

        await SayAsync(
            $"Compile on Build is on for {name}: {BuildPackage.Id} {BuildPackage.Version} was added to {where}. {Effect}"
                + (loaded ? string.Empty : " Visual Studio has not loaded the change yet; reload the project if it asks."),
            cancellationToken);
    }

    // Any other project keeps its packages in packages.config, which only Visual Studio's own install gets right.
    private async Task AddThroughVisualStudioAsync(string project, string name, CancellationToken cancellationToken)
    {
        _log.Write($"[{name}] Compile on Build: asking Visual Studio to install {BuildPackage.Id} {BuildPackage.Version}");
        try
        {
            await this.Extensibility.Workspaces().UpdateProjectsAsync(
                p => p.Where(x => x.Path == project),
                p => p.AddPackageReference(BuildPackage.Id, BuildPackage.Version),
                cancellationToken);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException && ex is not OperationCanceledException)
        {
            _log.Write($"[{name}] Compile on Build: Visual Studio could not install the package. {ex.Message}");
            await SayAsync(
                $"Visual Studio could not install {BuildPackage.Id} into {name} from here ({ex.Message.TrimEnd('.')}). "
                    + $"Install {BuildPackage.Id} {BuildPackage.Version} through Manage NuGet Packages to turn Compile on Build on.",
                cancellationToken);
            return;
        }

        bool written = ProjectPackageEditor.FindReference(project, BuildPackage.Id) != null;
        if (!written && await FindReferenceAsync(project, cancellationToken) == null)
        {
            _log.Write($"[{name}] Compile on Build: Visual Studio did not install the package");
            await SayAsync($"Visual Studio did not add {BuildPackage.Id} to {name}. Add the package through Manage NuGet Packages to turn Compile on Build on.", cancellationToken);
            return;
        }

        _log.Write($"[{name}] Compile on Build is on: {BuildPackage.Id} {BuildPackage.Version} installed{(written ? string.Empty : "; the project is not saved yet")}");
        await SayAsync(
            $"Compile on Build is on for {name}: {BuildPackage.Id} {BuildPackage.Version} was installed. {Effect}"
                + (written ? string.Empty : " Save the project to keep the change."),
            cancellationToken);
    }

    // The project whose folder holds the path, the deepest one when several do.
    private static string? ProjectFileOf(string path, IReadOnlyList<string> projectFiles)
    {
        string? folder = Selection.ProjectOf(path, projectFiles.Select(f => Path.GetDirectoryName(f)!).ToList());
        return folder == null ? null : projectFiles.FirstOrDefault(f => string.Equals(Path.GetDirectoryName(f), folder, StringComparison.OrdinalIgnoreCase));
    }

    // The version of the build package the loaded project references; empty when set elsewhere, null when it has none.
    private async Task<string?> FindReferenceAsync(string project, CancellationToken cancellationToken)
    {
        try
        {
            IQueryResults<IProjectSnapshot> found = await this.Extensibility.Workspaces().QueryProjectsAsync(
                p => p.Where(x => x.Path == project)
                      .With(x => x.ActiveConfigurations.With(c => c.PackageReferences.With(r => r.Name).With(r => r.Version))),
                cancellationToken);

            IPackageReferenceSnapshot? reference = found
                .SelectMany(p => p.ActiveConfigurations)
                .SelectMany(c => c.PackageReferences)
                .FirstOrDefault(r => string.Equals(r.Name, BuildPackage.Id, StringComparison.OrdinalIgnoreCase));
            return reference == null ? null : reference.Version ?? string.Empty;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException && ex is not OperationCanceledException)
        {
            // The project is being loaded again, or is of a kind that has no such list.
            return null;
        }
    }

    private Task SayAsync(string message, CancellationToken cancellationToken) =>
        this.Extensibility.Shell().ShowPromptAsync(message, PromptOptions.OK, cancellationToken);
}

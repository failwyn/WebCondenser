using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.Extensibility;
using Microsoft.VisualStudio.Extensibility.Commands;
using Microsoft.VisualStudio.Extensibility.Shell;

namespace WebCondenser.Vsix.Commands;

// Compile on Build has an entry to turn it on and one to turn it off; Visual Studio shows the one that fits the selected item's project.
internal abstract class CompileOnBuildCommand : Command
{
    private readonly SolutionWatcher _watcher;
    private readonly CompileOnBuildSwitch _compileOnBuild;
    private readonly bool _turnOn;

    protected CompileOnBuildCommand(SolutionWatcher watcher, CompileOnBuildSwitch compileOnBuild, bool turnOn)
    {
        _watcher = watcher;
        _compileOnBuild = compileOnBuild;
        _turnOn = turnOn;
    }

    // True for a project that has loaded the build package. Its targets declare a capability, which an old-style project does not report.
    protected static ActivationConstraint PackageLoaded =>
        ActivationConstraint.ActiveProjectCapability(ProjectCapability.Custom("WebCondenserBuild"))
        | (!ActivationConstraint.ActiveProjectCapability(ProjectCapability.CPS) & ActivationConstraint.ActiveProjectBuildProperty("WebCondenserPackageDirectory", ".+"));

    public override async Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
    {
        var selected = await Selection.GetPathAsync(context, cancellationToken);
        var project = selected == null ? null : ProjectFileOf(selected, await _watcher.GetProjectFilesAsync(cancellationToken));
        if (project == null)
        {
            await this.Extensibility.Shell().ShowPromptAsync("Select a project, or a file in one, to turn Compile on Build on or off for it.", PromptOptions.OK, cancellationToken);
            return;
        }

        await _compileOnBuild.SetAsync(project, _turnOn, cancellationToken);
    }

    // The project whose folder holds the path, the deepest one when several do.
    private static string? ProjectFileOf(string path, IReadOnlyList<string> projectFiles)
    {
        var folder = Selection.ProjectOf(path, projectFiles.Select(f => Path.GetDirectoryName(f)!).ToList());
        return folder == null ? null : projectFiles.FirstOrDefault(f => string.Equals(Path.GetDirectoryName(f), folder, StringComparison.OrdinalIgnoreCase));
    }
}

[VisualStudioContribution]
internal sealed class EnableCompileOnBuildCommand : CompileOnBuildCommand
{
    public EnableCompileOnBuildCommand(SolutionWatcher watcher, CompileOnBuildSwitch compileOnBuild)
        : base(watcher, compileOnBuild, turnOn: true)
    {
    }

    public override CommandConfiguration CommandConfiguration => new("Enable Compile on Build")
    {
        TooltipText = "Add the WebCondenser.Build package to this project, so its stylesheets, scripts and bundles are made on every build, on a build server too",
        VisibleWhen = !PackageLoaded,
    };
}

[VisualStudioContribution]
internal sealed class DisableCompileOnBuildCommand : CompileOnBuildCommand
{
    public DisableCompileOnBuildCommand(SolutionWatcher watcher, CompileOnBuildSwitch compileOnBuild)
        : base(watcher, compileOnBuild, turnOn: false)
    {
    }

    public override CommandConfiguration CommandConfiguration => new("Disable Compile on Build")
    {
        TooltipText = "Take the WebCondenser.Build package out of this project, so a build no longer makes its stylesheets, scripts and bundles",
        VisibleWhen = PackageLoaded,
    };
}

using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.Extensibility;
using Microsoft.VisualStudio.Extensibility.Commands;
using Microsoft.VisualStudio.Extensibility.Shell;

namespace WebCondenser.Vsix.Commands;

// Builds every project of the solution that has a webcondenser.json.
[VisualStudioContribution]
internal sealed class UpdateAllCommand : Command
{
    private readonly ProjectBuilder _builder;
    private readonly SolutionWatcher _watcher;

    public UpdateAllCommand(ProjectBuilder builder, SolutionWatcher watcher)
    {
        _builder = builder;
        _watcher = watcher;
    }

    public override CommandConfiguration CommandConfiguration => new("Compile and Bundle All Projects")
    {
        TooltipText = "Compile the stylesheets and make the bundles of every project in the solution",
        Placements = new[]
        {
            CommandPlacement.VsctParent(Menus.Shell, Menus.SolutionContextGroup, priority: 0x0800),
            CommandPlacement.VsctParent(Menus.Shell, Menus.BuildMenuGroup, priority: 0x0800),
        },
        Shortcuts = new[] { new CommandShortcutConfiguration(ModifierKey.ShiftLeftAlt, Key.I) },
    };

    public override async Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
    {
        IReadOnlyList<string> projects = await _watcher.RefreshAsync(cancellationToken);
        if (projects.Count == 0)
        {
            await this.Extensibility.Shell().ShowPromptAsync(
                "No project in this solution has a webcondenser.json. A project with only bundleconfig.json or compilerconfig.json is left to other tools; \"Import into webcondenser.json\" on either file moves it here.",
                PromptOptions.OK,
                cancellationToken);
            return;
        }

        foreach (string project in projects)
        {
            await _builder.BuildAsync(project, force: false, quiet: false, cancellationToken);
        }
    }
}
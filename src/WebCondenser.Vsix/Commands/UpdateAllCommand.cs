using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.Extensibility;
using Microsoft.VisualStudio.Extensibility.Commands;

namespace WebCondenser.Vsix.Commands;

[VisualStudioContribution]
internal sealed class UpdateAllCommand : SolutionCommand
{
    public UpdateAllCommand(ProjectBuilder builder, SolutionWatcher watcher)
        : base(builder, watcher)
    {
    }

    public override CommandConfiguration CommandConfiguration => new("Compile and Bundle")
    {
        TooltipText = "Compile the stylesheets and scripts and make the bundles of every project in the solution",
        Shortcuts = [new CommandShortcutConfiguration(ModifierKey.ShiftLeftAlt, Key.I)],
    };

    protected override Task RunAsync(string project, CancellationToken cancellationToken) =>
        Builder.BuildAsync(project, force: false, quiet: false, cancellationToken);
}

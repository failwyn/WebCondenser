using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.Extensibility;
using Microsoft.VisualStudio.Extensibility.Commands;

namespace WebCondenser.Vsix.Commands;

[VisualStudioContribution]
internal sealed class RebuildAllCommand : SolutionCommand
{
    public RebuildAllCommand(ProjectBuilder builder, SolutionWatcher watcher)
        : base(builder, watcher)
    {
    }

    public override CommandConfiguration CommandConfiguration => new("Rebuild All Outputs")
    {
        TooltipText = "Compile and bundle everything in every project again, whether or not it changed",
    };

    protected override Task RunAsync(string project, CancellationToken cancellationToken) =>
        Builder.BuildAsync(project, force: true, quiet: false, cancellationToken);
}

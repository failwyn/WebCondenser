using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.Extensibility;
using Microsoft.VisualStudio.Extensibility.Commands;

namespace WebCondenser.Vsix.Commands;

[VisualStudioContribution]
internal sealed class RebuildCommand : ProjectCommand
{
    public RebuildCommand(ProjectBuilder builder, SolutionWatcher watcher)
        : base(builder, watcher)
    {
    }

    public override CommandConfiguration CommandConfiguration => new("Rebuild All Outputs")
    {
        TooltipText = "Compile and bundle everything again, whether or not it changed",
    };

    protected override Task RunAsync(string target, CancellationToken cancellationToken) =>
        Builder.BuildAsync(target, force: true, quiet: false, cancellationToken);
}
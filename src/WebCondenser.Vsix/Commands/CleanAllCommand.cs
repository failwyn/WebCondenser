using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.Extensibility;
using Microsoft.VisualStudio.Extensibility.Commands;

namespace WebCondenser.Vsix.Commands;

[VisualStudioContribution]
internal sealed class CleanAllCommand : SolutionCommand
{
    public CleanAllCommand(ProjectBuilder builder, SolutionWatcher watcher)
        : base(builder, watcher)
    {
    }

    public override CommandConfiguration CommandConfiguration => new("Delete Generated Files")
    {
        TooltipText = "Delete the compiled, bundled and minified files of every project in the solution",
    };

    protected override Task RunAsync(string project, CancellationToken cancellationToken) =>
        Builder.CleanAsync(project, cancellationToken);
}

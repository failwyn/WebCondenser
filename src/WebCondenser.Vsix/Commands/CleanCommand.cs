using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.Extensibility;
using Microsoft.VisualStudio.Extensibility.Commands;

namespace WebCondenser.Vsix.Commands;

[VisualStudioContribution]
internal sealed class CleanCommand : ProjectCommand
{
    public CleanCommand(ProjectBuilder builder, SolutionWatcher watcher)
        : base(builder, watcher)
    {
    }

    public override CommandConfiguration CommandConfiguration => new("Delete Generated Files")
    {
        TooltipText = "Delete the compiled, bundled and minified files",
    };

    protected override Task RunAsync(string target, CancellationToken cancellationToken) =>
        Builder.CleanAsync(target, cancellationToken);
}
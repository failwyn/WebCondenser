using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.Extensibility;
using Microsoft.VisualStudio.Extensibility.Commands;

namespace WebCondenser.Vsix.Commands;

[VisualStudioContribution]
internal sealed class UpdateCommand : ProjectCommand
{
    public UpdateCommand(ProjectBuilder builder, SolutionWatcher watcher)
        : base(builder, watcher)
    {
    }

    public override CommandConfiguration CommandConfiguration => new("Compile and Bundle")
    {
        TooltipText = "Compile the stylesheets and scripts and make the bundles that are out of date",
    };

    protected override Task RunAsync(string target, CancellationToken cancellationToken) =>
        Builder.BuildAsync(target, force: false, quiet: false, cancellationToken);
}
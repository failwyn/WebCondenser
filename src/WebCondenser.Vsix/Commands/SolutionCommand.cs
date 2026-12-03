using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.Extensibility;
using Microsoft.VisualStudio.Extensibility.Commands;
using Microsoft.VisualStudio.Extensibility.Shell;

namespace WebCondenser.Vsix.Commands;

// A command that acts on every project of the solution that has a webcondenser.json.
internal abstract class SolutionCommand : Command
{
    protected SolutionCommand(ProjectBuilder builder, SolutionWatcher watcher)
    {
        Builder = builder;
        Watcher = watcher;
    }

    protected ProjectBuilder Builder { get; }

    protected SolutionWatcher Watcher { get; }

    public override async Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
    {
        var projects = await Watcher.RefreshAsync(cancellationToken);
        if (projects.Count == 0)
        {
            await this.Extensibility.Shell().ShowPromptAsync(Menus.NoProjectMessage, PromptOptions.OK, cancellationToken);
            return;
        }

        foreach (var project in projects)
        {
            await RunAsync(project, cancellationToken);
        }
    }

    protected abstract Task RunAsync(string project, CancellationToken cancellationToken);
}

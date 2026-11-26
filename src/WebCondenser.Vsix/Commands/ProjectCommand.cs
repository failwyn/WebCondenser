using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.Extensibility;
using Microsoft.VisualStudio.Extensibility.Commands;
using Microsoft.VisualStudio.Extensibility.Shell;

namespace WebCondenser.Vsix.Commands;

// A command that acts on the config file or project of the selected item.
internal abstract class ProjectCommand : Command
{
    protected ProjectCommand(ProjectBuilder builder, SolutionWatcher watcher)
    {
        Builder = builder;
        Watcher = watcher;
    }

    protected ProjectBuilder Builder { get; }

    protected SolutionWatcher Watcher { get; }

    public override async Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
    {
        string? target = await Selection.GetTargetAsync(context, cancellationToken);
        if (target == null)
        {
            await this.Extensibility.Shell().ShowPromptAsync(Menus.NoConfigMessage, PromptOptions.OK, cancellationToken);
            return;
        }

        await RunAsync(target, cancellationToken);
        await Watcher.RefreshAsync(cancellationToken);
    }

    protected abstract Task RunAsync(string target, CancellationToken cancellationToken);
}
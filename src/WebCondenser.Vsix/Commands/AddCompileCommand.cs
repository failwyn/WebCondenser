using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.Extensibility;
using Microsoft.VisualStudio.Extensibility.Commands;
using Microsoft.VisualStudio.Extensibility.Shell;

namespace WebCondenser.Vsix.Commands;

// Puts the selected Sass file or script in its project's compile list and compiles it.
[VisualStudioContribution]
internal sealed class AddCompileCommand : Command
{
    // A Sass partial, whose name starts with an underscore, is compiled through the files that use it.
    private const string CompilableFile = @"^([^_].*\.(scss|sass)|.+\.(jsx|es6))$";

    private readonly ProjectBuilder _builder;
    private readonly SolutionWatcher _watcher;
    private readonly OutputLog _log;

    public AddCompileCommand(ProjectBuilder builder, SolutionWatcher watcher, OutputLog log)
    {
        _builder = builder;
        _watcher = watcher;
        _log = log;
    }

    public override CommandConfiguration CommandConfiguration => new("Add to Compile List")
    {
        TooltipText = "Compile this Sass file to a stylesheet, or this .jsx or .es6 file to a script, now and whenever it or a file it uses changes",
        VisibleWhen = ActivationConstraint.ClientContext(ClientContextKey.Shell.ActiveSelectionFileName, CompilableFile),
    };

    public override async Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
    {
        var file = await Selection.GetPathAsync(context, cancellationToken);
        if (file == null || !File.Exists(file))
        {
            return;
        }

        var projects = await _watcher.GetProjectDirectoriesAsync(cancellationToken);
        var directory = Selection.ProjectOf(file, projects);
        if (directory == null)
        {
            await this.Extensibility.Shell().ShowPromptAsync($"{Path.GetFileName(file)} is not in a project of this solution.", PromptOptions.OK, cancellationToken);
            return;
        }

        var edit = await Task.Run(() => ProjectConfigEditor.AddCompileEntry(directory, file), cancellationToken);
        foreach (var diagnostic in edit.Diagnostics)
        {
            _log.Write(diagnostic);
        }

        if (!edit.Changed)
        {
            var reason = edit.Diagnostics.Select(d => d.Message).FirstOrDefault();
            if (reason != null)
            {
                await this.Extensibility.Shell().ShowPromptAsync(reason, PromptOptions.OK, cancellationToken);
            }

            return;
        }

        var relative = Path.GetRelativePath(directory, file).Replace('\\', '/');
        _log.Write($"[{Path.GetFileName(directory)}] added {relative} to {Path.GetFileName(edit.File)}");
        await _watcher.RefreshAsync(cancellationToken);
        await _builder.BuildAsync(directory, force: false, quiet: false, cancellationToken);
    }
}

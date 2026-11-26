using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.Extensibility;
using Microsoft.VisualStudio.Extensibility.Commands;

namespace WebCondenser.Vsix.Commands;

// Moves bundleconfig.json and compilerconfig.json into webcondenser.json. Only ever run by hand.
[VisualStudioContribution]
internal sealed class ImportCommand : ProjectCommand
{
    private readonly OutputLog _log;

    public ImportCommand(ProjectBuilder builder, SolutionWatcher watcher, OutputLog log)
        : base(builder, watcher)
    {
        _log = log;
    }

    public override CommandConfiguration CommandConfiguration => new("Import into webcondenser.json")
    {
        TooltipText = "Move bundleconfig.json and compilerconfig.json into webcondenser.json; the old files are renamed to .bak",
        EnabledWhen = ActivationConstraint.ClientContext(ClientContextKey.Shell.ActiveSelectionFileName, @"^(bundleconfig|compilerconfig)\.json(\.defaults)?$"),
    };

    protected override async Task RunAsync(string target, CancellationToken cancellationToken)
    {
        string directory = ProjectBuilder.DirectoryOf(target);
        string name = Path.GetFileName(directory);
        ImportResult result = await Task.Run(() => ProjectImport.Import(directory), cancellationToken);

        foreach (Diagnostic diagnostic in result.Diagnostics)
        {
            _log.Write(diagnostic);
        }

        _log.Write(result.Changed
            ? $"[{name}] imported {string.Join(", ", result.ImportedFiles.Select(Path.GetFileName))} into {Path.GetFileName(result.TargetFile)}; the old files were renamed to .bak"
            : $"[{name}] nothing was imported");
    }
}
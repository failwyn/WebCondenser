using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.Extensibility;
using Microsoft.VisualStudio.Extensibility.Commands;

namespace WebCondenser.Vsix.Commands;

// Moves the selected bundleconfig.json or compilerconfig.json into webcondenser.json. Only ever run by hand.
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
        TooltipText = "Move this file into webcondenser.json and rename it to .bak; compilerconfig.json takes its .defaults file along",
        EnabledWhen = ActivationConstraint.ClientContext(ClientContextKey.Shell.ActiveSelectionFileName, @"^(bundleconfig|compilerconfig)\.json(\.defaults)?$"),
    };

    protected override async Task RunAsync(string target, CancellationToken cancellationToken)
    {
        string directory = ProjectBuilder.DirectoryOf(target);
        string name = Path.GetFileName(directory);

        // Each old file is imported on its own; the other one stays in use until it is imported too.
        bool bundles = Path.GetFileName(target).Equals(BundleConfig.DefaultFileName, StringComparison.OrdinalIgnoreCase);
        var options = Directory.Exists(target) ? new ImportOptions() : new ImportOptions { Bundles = bundles, Compile = !bundles };
        ImportResult result = await Task.Run(() => ProjectImport.Import(directory, options), cancellationToken);

        foreach (Diagnostic diagnostic in result.Diagnostics)
        {
            _log.Write(diagnostic);
        }

        _log.Write(result.Changed
            ? $"[{name}] imported {string.Join(", ", result.ImportedFiles.Select(Path.GetFileName))} into {Path.GetFileName(result.TargetFile)}; the old files were renamed to .bak"
            : $"[{name}] nothing was imported");
    }
}
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.Extensibility;
using Microsoft.VisualStudio.Extensibility.Commands;
using Microsoft.VisualStudio.Extensibility.Shell;
using Microsoft.VisualStudio.RpcContracts.Notifications;
using WebCondenser.Vsix.Settings;

namespace WebCondenser.Vsix.Commands;

// Opens the settings window: the user's package source and one project's engine versions and target.
[VisualStudioContribution]
internal sealed class SettingsCommand : Command
{
    // How long the window waits for the package source before opening with local versions only.
    private static readonly TimeSpan VersionLookup = TimeSpan.FromSeconds(4);

    private readonly SolutionWatcher _watcher;
    private readonly EngineVersions _versions;
    private readonly OutputLog _log;

    public SettingsCommand(SolutionWatcher watcher, EngineVersions versions, OutputLog log)
    {
        _watcher = watcher;
        _versions = versions;
        _log = log;
    }

    public override CommandConfiguration CommandConfiguration => new("WebCondenser Settings...")
    {
        TooltipText = "Choose where engines are downloaded from and which versions a project uses",
        Placements = new[] { CommandPlacement.KnownPlacements.ExtensionsMenu },
    };

    public override async Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
    {
        IReadOnlyList<string> projects = await _watcher.GetProjectDirectoriesAsync(cancellationToken);
        string? selected = await Selection.GetPathAsync(context, cancellationToken);
        var data = new SettingsData(projects, selected, _versions, _log);
        await data.LoadVersionsAsync(refresh: false, VersionLookup, cancellationToken);

        // Visual Studio owns the control from here on.
        var dialog = new SettingsDialog(data);
        await this.Extensibility.Shell().ShowDialogAsync(dialog, "WebCondenser Settings", DialogOption.Close, cancellationToken);
        await _watcher.RefreshAsync(cancellationToken);
    }
}

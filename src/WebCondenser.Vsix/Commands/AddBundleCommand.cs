using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.Extensibility;
using Microsoft.VisualStudio.Extensibility.Commands;
using Microsoft.VisualStudio.Extensibility.Shell;

namespace WebCondenser.Vsix.Commands;

// Puts the selected script or stylesheet into a bundle the user names, and builds it.
[VisualStudioContribution]
internal sealed class AddBundleCommand : Command
{
    private const string BundleFile = @"\.(js|mjs|cjs|css)$";

    // The bundle last chosen per project and kind, offered again for the next file.
    private readonly ConcurrentDictionary<string, string> _lastBundle = new ConcurrentDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    private readonly ProjectBuilder _builder;
    private readonly SolutionWatcher _watcher;
    private readonly OutputLog _log;

    public AddBundleCommand(ProjectBuilder builder, SolutionWatcher watcher, OutputLog log)
    {
        _builder = builder;
        _watcher = watcher;
        _log = log;
    }

    public override CommandConfiguration CommandConfiguration => new("Add to Bundle...")
    {
        TooltipText = "Add this file to a bundle, or start a new bundle with it",
        VisibleWhen = ActivationConstraint.ClientContext(ClientContextKey.Shell.ActiveSelectionFileName, BundleFile),
    };

    public override async Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
    {
        string? file = await Selection.GetPathAsync(context, cancellationToken);
        if (file == null || !File.Exists(file))
        {
            return;
        }

        IReadOnlyList<string> projects = await _watcher.GetProjectDirectoriesAsync(cancellationToken);
        string? directory = Selection.ProjectOf(file, projects);
        if (directory == null)
        {
            await this.Extensibility.Shell().ShowPromptAsync($"{Path.GetFileName(file)} is not in a project of this solution.", PromptOptions.OK, cancellationToken);
            return;
        }

        string relative = Path.GetRelativePath(directory, file).Replace('\\', '/');
        bool css = Path.GetExtension(file).Equals(".css", StringComparison.OrdinalIgnoreCase);
        string key = directory + (css ? "|css" : "|js");
        string? answer = await this.Extensibility.Shell().ShowPromptAsync(
            $"Add {relative} to which bundle?\n\nGive the bundle's output file, relative to the project. A name no bundle writes yet starts a new bundle.",
            new InputPromptOptions { DefaultText = _lastBundle.TryGetValue(key, out string? last) ? last : SuggestBundle(relative, css) },
            cancellationToken);
        if (string.IsNullOrWhiteSpace(answer))
        {
            return;
        }

        string output = answer.Trim().Replace('\\', '/');
        ProjectFileEdit edit = await Task.Run(() => ProjectConfigEditor.AddBundleInput(directory, file, output), cancellationToken);
        foreach (Diagnostic diagnostic in edit.Diagnostics)
        {
            _log.Write(diagnostic);
        }

        if (!edit.Changed)
        {
            string? reason = edit.Diagnostics.Select(d => d.Message).FirstOrDefault();
            if (reason != null)
            {
                await this.Extensibility.Shell().ShowPromptAsync(reason, PromptOptions.OK, cancellationToken);
            }

            return;
        }

        _lastBundle[key] = output;
        _log.Write($"[{Path.GetFileName(directory)}] added {relative} to {output} in {Path.GetFileName(edit.File)}");
        await _watcher.RefreshAsync(cancellationToken);
        await _builder.BuildAsync(directory, force: false, quiet: false, cancellationToken);
    }

    // site.js -> site.min.js beside it; a file that is already minified gets a neutral name.
    private static string SuggestBundle(string relative, bool css)
    {
        string extension = css ? ".css" : ".js";
        if (Bundle.IsMinFileName(relative))
        {
            int slash = relative.LastIndexOf('/');
            return relative.Substring(0, slash + 1) + "bundle.min" + extension;
        }

        return Bundle.GetMinFileName(Path.ChangeExtension(relative, extension));
    }
}

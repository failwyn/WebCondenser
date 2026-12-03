using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace WebCondenser.Vsix;

// Turns Compile on Build on or off for a project by adding the build package to it or taking it out.
internal sealed class CompileOnBuildSwitch
{
    private const string OnEffect = "Its stylesheets and bundles are now made on every build, on a build server too.";
    private const string OffEffect = "A build no longer makes its stylesheets and bundles; saving a file in Visual Studio still does.";
    private const string NuGetWindow = "Manage NuGet Packages";
    private const int LoadChecks = 15;

    private readonly IProjectPackages _packages;
    private readonly IUserPrompt _prompt;
    private readonly ILog _log;

    public CompileOnBuildSwitch(IProjectPackages packages, IUserPrompt prompt, ILog log)
    {
        _packages = packages;
        _prompt = prompt;
        _log = log;
    }

    // The pause between looks at whether Visual Studio has loaded a changed project file.
    public TimeSpan LoadDelay { get; set; } = TimeSpan.FromSeconds(1);

    public async Task SetAsync(string project, bool on, CancellationToken cancellationToken)
    {
        var name = Path.GetFileNameWithoutExtension(project);
        try
        {
            // Visual Studio also knows of a reference made in a shared props file; the files know of one it has not loaded.
            var present = await _packages.FindAsync(project, BuildPackage.Id, cancellationToken) ?? ProjectPackageEditor.FindReference(project, BuildPackage.Id);
            var sdkStyle = ProjectPackageEditor.IsSdkStyle(project);
            if (present != null && !sdkStyle)
            {
                // Only Visual Studio's own uninstall gets packages.config, the import and the packages folder right.
                await _prompt.TellAsync(
                    $"Compile on Build is {(on ? "already " : string.Empty)}on for {name}: it references {(BuildPackage.Id + " " + present).TrimEnd()}. "
                        + $"Visual Studio installed the package into this project, so uninstall {BuildPackage.Id} through {NuGetWindow} to turn it off.",
                    cancellationToken);
                return;
            }

            if ((present != null) == on)
            {
                // The menu was out of date, so nothing changes without a yes.
                var question = on
                    ? $"Compile on Build is already on for {name}: it references {(BuildPackage.Id + " " + present).TrimEnd()}. Turn it off?"
                    : $"Compile on Build is already off for {name}: it does not reference {BuildPackage.Id}. Turn it on?";
                if (!await _prompt.ConfirmAsync(question, cancellationToken))
                {
                    return;
                }

                on = !on;
            }

            if (!on)
            {
                await RemoveFromProjectFileAsync(project, name, cancellationToken);
            }
            else if (sdkStyle)
            {
                await AddToProjectFileAsync(project, name, cancellationToken);
            }
            else
            {
                await InstallAsync(project, name, cancellationToken);
            }
        }
        catch (Exception ex) when (FileProblem.Is(ex))
        {
            _log.Write($"[{name}] Compile on Build: {ex.Message}");
            await _prompt.TellAsync($"Compile on Build could not be changed for {name}: {ex.Message}", cancellationToken);
        }
    }

    // An SDK-style project: the reference is written into the project file, which Visual Studio then loads again.
    private async Task AddToProjectFileAsync(string project, string name, CancellationToken cancellationToken)
    {
        var central = ProjectPackageEditor.FindCentralFile(project);
        var edit = await Task.Run(() => ProjectPackageEditor.AddReference(project, BuildPackage.Id, BuildPackage.Version), cancellationToken);
        if (!await ReportAsync(edit, cancellationToken))
        {
            return;
        }

        var where = Path.GetFileName(project) + (central == null ? string.Empty : $", with its version in {ProjectPackageEditor.CentralFileName}");
        _log.Write($"[{name}] Compile on Build is on: {BuildPackage.Id} {BuildPackage.Version} added to {where}");

        var loaded = await WaitForLoadAsync(project, present: true, cancellationToken);
        await _prompt.TellAsync(
            $"Compile on Build is on for {name}: {BuildPackage.Id} {BuildPackage.Version} was added to {where}. {OnEffect}{NotLoaded(loaded)}",
            cancellationToken);
    }

    private async Task RemoveFromProjectFileAsync(string project, string name, CancellationToken cancellationToken)
    {
        var edit = await Task.Run(() => ProjectPackageEditor.RemoveReference(project, BuildPackage.Id), cancellationToken);
        if (edit.Success && !edit.Changed)
        {
            _log.Write($"[{name}] Compile on Build: {BuildPackage.Id} is not referenced in {Path.GetFileName(project)} itself");
            await _prompt.TellAsync(
                $"{name} gets {BuildPackage.Id} from a file it shares with other projects, such as Directory.Build.props, "
                    + "so Compile on Build cannot be turned off for this project alone. Take the PackageReference out of that file to turn it off.",
                cancellationToken);
            return;
        }

        if (!await ReportAsync(edit, cancellationToken))
        {
            return;
        }

        _log.Write($"[{name}] Compile on Build is off: {BuildPackage.Id} taken out of {Path.GetFileName(project)}");

        var loaded = await WaitForLoadAsync(project, present: false, cancellationToken);
        var central = ProjectPackageEditor.FindCentralFile(project) == null ? string.Empty : $" {ProjectPackageEditor.CentralFileName} was not changed.";
        await _prompt.TellAsync(
            $"Compile on Build is off for {name}: {BuildPackage.Id} was taken out of {Path.GetFileName(project)}. {OffEffect}{central}{NotLoaded(loaded)}",
            cancellationToken);
    }

    // Any other project keeps its packages in packages.config, which only Visual Studio's own install gets right.
    private async Task InstallAsync(string project, string name, CancellationToken cancellationToken)
    {
        _log.Write($"[{name}] Compile on Build: asking Visual Studio to install {BuildPackage.Id} {BuildPackage.Version}");
        try
        {
            await _packages.InstallAsync(project, BuildPackage.Id, BuildPackage.Version, cancellationToken);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException && ex is not OperationCanceledException)
        {
            _log.Write($"[{name}] Compile on Build: Visual Studio could not install the package. {ex.Message}");
            await _prompt.TellAsync(
                $"Visual Studio could not install {BuildPackage.Id} into {name} from here ({ex.Message.TrimEnd('.')}). "
                    + $"Install {BuildPackage.Id} {BuildPackage.Version} through {NuGetWindow} to turn Compile on Build on.",
                cancellationToken);
            return;
        }

        var written = ProjectPackageEditor.FindReference(project, BuildPackage.Id) != null;
        if (!written && await _packages.FindAsync(project, BuildPackage.Id, cancellationToken) == null)
        {
            _log.Write($"[{name}] Compile on Build: Visual Studio did not install the package");
            await _prompt.TellAsync($"Visual Studio did not add {BuildPackage.Id} to {name}. Add the package through {NuGetWindow} to turn Compile on Build on.", cancellationToken);
            return;
        }

        _log.Write($"[{name}] Compile on Build is on: {BuildPackage.Id} {BuildPackage.Version} installed{(written ? string.Empty : "; the project is not saved yet")}");
        await _prompt.TellAsync(
            $"Compile on Build is on for {name}: {BuildPackage.Id} {BuildPackage.Version} was installed. {OnEffect}"
                + (written ? string.Empty : " Save the project to keep the change."),
            cancellationToken);
    }

    // Logs what an edit said; false, with a message to the user, when it changed nothing.
    private async Task<bool> ReportAsync(ProjectFileEdit edit, CancellationToken cancellationToken)
    {
        foreach (var diagnostic in edit.Diagnostics)
        {
            _log.Write(diagnostic);
        }

        if (edit.Changed)
        {
            return true;
        }

        await _prompt.TellAsync(edit.Diagnostics.Select(d => d.Message).FirstOrDefault() ?? $"{Path.GetFileName(edit.File)} was not changed.", cancellationToken);
        return false;
    }

    // True once Visual Studio lists the package, or no longer does.
    private async Task<bool> WaitForLoadAsync(string project, bool present, CancellationToken cancellationToken)
    {
        for (var i = 0; i < LoadChecks; i++)
        {
            await Task.Delay(LoadDelay, cancellationToken);
            if (await _packages.FindAsync(project, BuildPackage.Id, cancellationToken) != null == present)
            {
                return true;
            }
        }

        return false;
    }

    private static string NotLoaded(bool loaded) =>
        loaded ? string.Empty : " Visual Studio has not loaded the change yet; reload the project if it asks.";
}

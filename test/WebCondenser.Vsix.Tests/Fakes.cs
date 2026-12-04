using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace WebCondenser.Vsix.Tests;

// Stands in for the person at the keyboard: records each question and gives the same answer to all.
internal sealed class FakePrompt : IUserPrompt
{
    public List<string> Asked { get; } = [];

    public bool Answer { get; set; }

    public Task<bool> ConfirmAsync(string message, CancellationToken cancellationToken)
    {
        Asked.Add(message);
        return Task.FromResult(Answer);
    }

    public List<string> Told { get; } = [];

    public Task TellAsync(string message, CancellationToken cancellationToken)
    {
        Told.Add(message);
        return Task.CompletedTask;
    }
}

// Stands in for Visual Studio's view of a project's packages and for its own install.
internal sealed class FakePackages : IProjectPackages
{
    // A reference Visual Studio lists that the project's own files do not make.
    public string? FromElsewhere { get; set; }

    // False for a Visual Studio that never lists what the files say, as with packages.config.
    public bool ReadsFiles { get; set; } = true;

    // What an install does; null for nothing at all.
    public Action<string>? OnInstall { get; set; }

    // What NuGet's restore says once the project file lists the package; null for a restore that does not finish.
    public PackageRestore? Restore { get; set; } = Result(PackageRestoreState.Restored);

    // True for a result that was there before the project listed the package.
    public bool RestoreIsOld { get; set; }

    // Runs once, when the result is first asked for with the package listed.
    public Action<string>? BeforeRestore { get; set; }

    public List<string> Calls { get; } = [];

    public static PackageRestore Result(PackageRestoreState state, string? problem = null) =>
        new PackageRestore(state, DateTime.UtcNow, state == PackageRestoreState.Restored ? BuildPackage.Version : null, problem);

    public PackageRestore GetRestore(string project, string packageId)
    {
        var listed = ProjectPackageEditor.FindReference(project, packageId) != null;
        if (listed)
        {
            BeforeRestore?.Invoke(project);
            BeforeRestore = null;
        }

        return Restore != null && (listed || RestoreIsOld) ? Restore : PackageRestore.None;
    }

    public Task<string?> FindAsync(string project, string packageId, CancellationToken cancellationToken) =>
        Task.FromResult(FromElsewhere ?? (ReadsFiles ? ProjectPackageEditor.FindReference(project, packageId) : null));

    public Task InstallAsync(string project, string packageId, string version, CancellationToken cancellationToken)
    {
        Calls.Add($"install {packageId} {version}");
        OnInstall?.Invoke(project);
        return Task.CompletedTask;
    }
}

internal sealed class FakeSolution : ISolutionInfo
{
    public List<string> ProjectFiles { get; } = [];

    public string? Directory { get; set; }

    // True while the project system is not answering.
    public bool NotReady { get; set; }

    public Task<IReadOnlyList<string>> GetProjectFilesAsync(CancellationToken cancellationToken) =>
        NotReady ? throw new InvalidOperationException("The project system is not ready.") : Task.FromResult<IReadOnlyList<string>>(ProjectFiles.ToList());

    public Task<string?> GetDirectoryAsync(CancellationToken cancellationToken) => Task.FromResult(NotReady ? null : Directory);
}

// Stands in for the Error List: what it shows for each file, and how often it was told.
internal sealed class FakeErrorList : IErrorList
{
    private readonly Dictionary<string, string[]> _files = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);

    public int Calls { get; private set; }

    // True while the list cannot be reached.
    public bool Broken { get; set; }

    public string[] Entries
    {
        get
        {
            lock (_files)
            {
                return _files.Values.SelectMany(entries => entries).ToArray();
            }
        }
    }

    public Task ShowAsync(string file, IReadOnlyList<Diagnostic> problems, CancellationToken cancellationToken)
    {
        lock (_files)
        {
            Calls++;
            if (Broken)
            {
                throw new InvalidOperationException("The Error List is not there.");
            }

            if (problems.Count == 0)
            {
                _files.Remove(file);
            }
            else
            {
                _files[file] = problems.Select(p => p.ToString()).ToArray();
            }
        }

        return Task.CompletedTask;
    }
}

internal sealed class FakeLog : ILog
{
    private readonly List<string> _lines = [];

    public string[] Lines
    {
        get
        {
            lock (_lines)
            {
                return _lines.ToArray();
            }
        }
    }

    public void Write(string line)
    {
        lock (_lines)
        {
            _lines.Add(line);
        }
    }

    public int Count(string text) => Lines.Count(l => l.Contains(text, StringComparison.Ordinal));
}

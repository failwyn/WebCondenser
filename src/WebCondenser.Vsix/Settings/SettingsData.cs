using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.Extensibility.UI;
using WebCondenser.Engines;

namespace WebCondenser.Vsix.Settings;

// What the settings window shows and edits.
[DataContract]
internal sealed class SettingsData : NotifyPropertyChangedObject
{
    private readonly IReadOnlyList<string> _directories;
    private readonly EngineVersions _versions;
    private readonly OutputLog _log;
    private string _mirror;
    private string _cacheFolder;
    private bool _offline;
    private int _selectedProject;
    private string _esbuildVersion = string.Empty;
    private string _sassVersion = string.Empty;
    private string _target = string.Empty;
    private string _projectNote = string.Empty;
    private string _status = string.Empty;
    private bool _canCreate;

    public SettingsData(IReadOnlyList<string> directories, string? selectedPath, EngineVersions versions, OutputLog log)
    {
        _directories = directories;
        _versions = versions;
        _log = log;

        UserSettings user = UserSettings.Load();
        _mirror = user.MirrorUrl ?? string.Empty;
        _cacheFolder = user.CacheDirectory ?? string.Empty;
        _offline = user.Offline;
        UserNote = DescribeUserSettings(user);

        foreach (string directory in directories)
        {
            Projects.Add(Path.GetFileName(directory));
        }

        _selectedProject = IndexOfProject(selectedPath);
        EsbuildHint = $"Empty uses {EngineResolver.DefaultVersion(EngineKind.Esbuild)}, or the version in the project's WebCondenser.Build package.";
        SassHint = $"Empty uses {EngineResolver.DefaultVersion(EngineKind.Sass)}, or the version in the project's WebCondenser.Build package.";
        SaveCommand = new AsyncCommand((_, _, cancellationToken) => SaveAsync(cancellationToken));
        RefreshCommand = new AsyncCommand((_, _, cancellationToken) => LoadVersionsAsync(refresh: true, TimeSpan.FromSeconds(30), cancellationToken));
        CreateCommand = new AsyncCommand((_, _, _) => CreateAsync());
        LoadProject();
    }

    [DataMember]
    public string Mirror
    {
        get => _mirror;
        set => SetProperty(ref _mirror, value ?? string.Empty);
    }

    [DataMember]
    public string CacheFolder
    {
        get => _cacheFolder;
        set => SetProperty(ref _cacheFolder, value ?? string.Empty);
    }

    [DataMember]
    public bool Offline
    {
        get => _offline;
        set => SetProperty(ref _offline, value);
    }

    [DataMember]
    public string UserNote { get; }

    [DataMember]
    public ObservableList<string> Projects { get; } = new ObservableList<string>();

    [DataMember]
    public int SelectedProject
    {
        get => _selectedProject;
        set
        {
            if (SetProperty(ref _selectedProject, value))
            {
                LoadProject();
            }
        }
    }

    [DataMember]
    public bool HasProject => _directories.Count > 0;

    [DataMember]
    public ObservableList<string> EsbuildVersions { get; } = new ObservableList<string>();

    [DataMember]
    public ObservableList<string> SassVersions { get; } = new ObservableList<string>();

    [DataMember]
    public string EsbuildVersion
    {
        get => _esbuildVersion;
        set => SetProperty(ref _esbuildVersion, value ?? string.Empty);
    }

    [DataMember]
    public string SassVersion
    {
        get => _sassVersion;
        set => SetProperty(ref _sassVersion, value ?? string.Empty);
    }

    [DataMember]
    public string Target
    {
        get => _target;
        set => SetProperty(ref _target, value ?? string.Empty);
    }

    [DataMember]
    public string EsbuildHint { get; }

    [DataMember]
    public string SassHint { get; }

    [DataMember]
    public string ProjectNote
    {
        get => _projectNote;
        private set => SetProperty(ref _projectNote, value);
    }

    [DataMember]
    public string Status
    {
        get => _status;
        private set => SetProperty(ref _status, value);
    }

    [DataMember]
    public IAsyncCommand SaveCommand { get; }

    [DataMember]
    public IAsyncCommand RefreshCommand { get; }

    [DataMember]
    public IAsyncCommand CreateCommand { get; }

    // True when the selected project has no webcondenser.json yet.
    [DataMember]
    public bool CanCreate
    {
        get => _canCreate;
        private set => SetProperty(ref _canCreate, value);
    }

    private string? ProjectDirectory => _selectedProject >= 0 && _selectedProject < _directories.Count ? _directories[_selectedProject] : null;

    // Fills the version lists; a slow or missing package source leaves the versions on this machine.
    public async Task LoadVersionsAsync(bool refresh, TimeSpan timeout, CancellationToken cancellationToken)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(timeout);
        (IReadOnlyList<string> Versions, string? Problem)[] found = await Task.WhenAll(
            _versions.GetAsync(EngineKind.Esbuild, refresh, limit.Token),
            _versions.GetAsync(EngineKind.Sass, refresh, limit.Token));

        Merge(EsbuildVersions, found[0].Versions);
        Merge(SassVersions, found[1].Versions);
        Status = found[0].Problem ?? found[1].Problem ?? (refresh ? "The version lists were refreshed." : string.Empty);
    }

    private static string DescribeUserSettings(UserSettings user)
    {
        string note = $"Yours alone, for every project: kept in {UserSettings.DefaultFile}.";
        if (user.HasErrors)
        {
            note += " That file could not be read and is replaced when you save.";
        }

        string[] set = new[] { EngineResolverOptions.MirrorVariable, EngineResolverOptions.CacheVariable, EngineResolverOptions.OfflineVariable }
            .Where(name => !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(name)))
            .ToArray();
        return set.Length == 0 ? note : note + $" Set as environment variables, which win over these: {string.Join(", ", set)}.";
    }

    // Adds what is missing and keeps the list newest first; nothing is taken out.
    private static void Merge(ObservableList<string> list, IEnumerable<string> versions)
    {
        IReadOnlyList<string> merged = EngineResolver.NewestFirst(list.Concat(versions.Where(v => !string.IsNullOrWhiteSpace(v))));
        for (int i = 0; i < merged.Count; i++)
        {
            if (i >= list.Count || list[i] != merged[i])
            {
                list.Insert(i, merged[i]);
            }
        }
    }

    // The project holding the path, or else the first one; -1 when there are none.
    private int IndexOfProject(string? path)
    {
        string? holder = string.IsNullOrEmpty(path) ? null : Commands.Selection.ProjectOf(path!, _directories);
        for (int i = 0; holder != null && i < _directories.Count; i++)
        {
            if (ReferenceEquals(_directories[i], holder))
            {
                return i;
            }
        }

        return _directories.Count > 0 ? 0 : -1;
    }

    private void LoadProject()
    {
        string? directory = ProjectDirectory;
        if (directory == null)
        {
            ProjectNote = "Open a solution to choose the versions and target of a project.";
            return;
        }

        ProjectSettings settings = ProjectSettings.Load(directory);
        CanCreate = settings.File == null;
        ProjectSettingsValues values = ProjectSettingsEditor.Read(settings);
        Merge(EsbuildVersions, new[] { values.EsbuildVersion ?? string.Empty });
        Merge(SassVersions, new[] { values.SassVersion ?? string.Empty });
        EsbuildVersion = values.EsbuildVersion ?? string.Empty;
        SassVersion = values.SassVersion ?? string.Empty;
        Target = values.Target ?? string.Empty;

        string file = Path.Combine(directory, ProjectSettings.FileName);
        ProjectNote = settings.HasErrors
            ? $"{file} has an error and cannot be changed here: {settings.Diagnostics.First(d => d.Severity == DiagnosticSeverity.Error).Message}"
            : settings.File == null
                ? $"For the whole team and the build. This project has no {ProjectSettings.FileName} yet; it would be {file}."
                : $"For the whole team and the build: kept in {file}.";
    }

    private Task CreateAsync()
    {
        string? directory = ProjectDirectory;
        if (directory == null)
        {
            return Task.CompletedTask;
        }

        ProjectFileEdit edit = ProjectConfigEditor.Create(directory);
        string name = Path.GetFileName(directory);
        if (edit.Changed)
        {
            _log.Write($"[{name}] created {ProjectSettings.FileName}");
        }

        LoadProject();
        Status = edit.Changed
            ? $"Created {ProjectSettings.FileName} in {name}. Add the files to compile and bundle to it."
            : edit.Diagnostics.Select(d => d.Message).FirstOrDefault() ?? string.Empty;
        return Task.CompletedTask;
    }

    private Task SaveAsync(CancellationToken cancellationToken)
    {
        string mirror = Mirror.Trim();
        string cache = CacheFolder.Trim();
        if (mirror.Length > 0 && !UserSettings.IsValidMirrorUrl(mirror))
        {
            Status = "Not saved: the package source must be an http or https address.";
            return Task.CompletedTask;
        }

        if (cache.Length > 0 && !Path.IsPathFullyQualified(Environment.ExpandEnvironmentVariables(cache)))
        {
            Status = "Not saved: the engine cache folder must be a full path.";
            return Task.CompletedTask;
        }

        try
        {
            new UserSettings { MirrorUrl = mirror, CacheDirectory = cache, Offline = Offline }.Save();
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
        {
            Status = "Not saved: " + ex.Message;
            return Task.CompletedTask;
        }

        string? directory = ProjectDirectory;
        if (directory == null)
        {
            Status = "Saved.";
            return Task.CompletedTask;
        }

        ProjectFileEdit edit = ProjectSettingsEditor.Save(
            directory,
            new ProjectSettingsValues { EsbuildVersion = EsbuildVersion, SassVersion = SassVersion, Target = Target });
        Diagnostic? error = edit.Diagnostics.FirstOrDefault(d => d.Severity == DiagnosticSeverity.Error);
        if (error != null)
        {
            Status = "Your own settings were saved; the project's were not: " + error.Message;
            return Task.CompletedTask;
        }

        if (edit.Changed)
        {
            _log.Write($"[{Path.GetFileName(directory)}] settings saved to {ProjectSettings.FileName}");
            CanCreate = false;
        }

        Status = edit.Changed ? $"Saved. {ProjectSettings.FileName} in {Path.GetFileName(directory)} was updated." : "Saved.";
        return Task.CompletedTask;
    }
}

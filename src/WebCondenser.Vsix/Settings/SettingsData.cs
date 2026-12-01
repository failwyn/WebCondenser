using System;
using System.Collections.Generic;
using System.Globalization;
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
    private string _target = string.Empty;
    private int _cssMinifier;
    private string? _minifierAsWritten;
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

        const string OrPackage = ", or the version in the project's WebCondenser.Build package.";
        Esbuild = new EngineChoice(EngineKind.Esbuild, "esbuild", $"Default uses {EngineResolver.DefaultVersion(EngineKind.Esbuild)}{OrPackage}", RemoveAsync);
        Sass = new EngineChoice(EngineKind.Sass, "Dart Sass", $"Default uses {EngineResolver.DefaultVersion(EngineKind.Sass)}{OrPackage}", RemoveAsync);
        LightningCss = new EngineChoice(EngineKind.LightningCss, "Lightning CSS", "Only fetched by a project that sets autoPrefix or minifies stylesheets with it.", RemoveAsync);
        Minifiers.Add("esbuild (the default)");
        Minifiers.Add("Lightning CSS");

        _selectedProject = IndexOfProject(selectedPath);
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
    public EngineChoice Esbuild { get; }

    [DataMember]
    public EngineChoice Sass { get; }

    [DataMember]
    public EngineChoice LightningCss { get; }

    [DataMember]
    public ObservableList<string> Minifiers { get; } = new ObservableList<string>();

    // Position in Minifiers: esbuild first, Lightning CSS second.
    [DataMember]
    public int CssMinifier
    {
        get => _cssMinifier;
        set => SetProperty(ref _cssMinifier, Math.Max(0, value));
    }

    [DataMember]
    public string Target
    {
        get => _target;
        set => SetProperty(ref _target, value ?? string.Empty);
    }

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

    private IEnumerable<EngineChoice> Engines => new[] { Esbuild, Sass, LightningCss };

    // Fills the version lists; a slow or missing package source leaves the versions on this machine.
    public async Task LoadVersionsAsync(bool refresh, TimeSpan timeout, CancellationToken cancellationToken)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(timeout);
        EngineChoice[] engines = Engines.ToArray();
        EngineVersionList[] found = await Task.WhenAll(engines.Select(e => _versions.GetAsync(e.Kind, refresh, limit.Token)));
        for (int i = 0; i < engines.Length; i++)
        {
            engines[i].Show(found[i].Versions, found[i].Cached, engines[i].Chosen);
        }

        Status = found.Select(f => f.Problem).FirstOrDefault(p => p != null) ?? (refresh ? "The version lists were refreshed." : string.Empty);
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
            ProjectNote = "Open a solution to choose the versions and target of a project. Cached versions can still be removed.";
            return;
        }

        ProjectSettings settings = ProjectSettings.Load(directory);
        CanCreate = settings.File == null;
        ProjectSettingsValues values = ProjectSettingsEditor.Read(settings);
        Select(Esbuild, values.EsbuildVersion);
        Select(Sass, values.SassVersion);
        Select(LightningCss, values.LightningCssVersion);
        Target = values.Target ?? string.Empty;
        _minifierAsWritten = values.CssMinifier;
        CssMinifier = string.Equals(values.CssMinifier, "lightningcss", StringComparison.OrdinalIgnoreCase) ? 1 : 0;

        string file = Path.Combine(directory, ProjectSettings.FileName);
        ProjectNote = settings.HasErrors
            ? $"{file} has an error and cannot be changed here: {settings.Diagnostics.First(d => d.Severity == DiagnosticSeverity.Error).Message}"
            : settings.File == null
                ? $"For the whole team and the build. This project has no {ProjectSettings.FileName} yet; it would be {file}."
                : $"For the whole team and the build: kept in {file}.";
    }

    // Shows a project's pin, adding it to the list when it is a version the list does not have.
    private void Select(EngineChoice engine, string? version) =>
        engine.Show(Array.Empty<string>(), _versions.Cached(engine.Kind), version);

    // What to write for the minifier: nothing for the default, unless the file already names it.
    private string? ChosenMinifier()
    {
        bool written = _minifierAsWritten != null;
        bool wasLightning = string.Equals(_minifierAsWritten, "lightningcss", StringComparison.OrdinalIgnoreCase);
        if (CssMinifier == 1)
        {
            return wasLightning ? _minifierAsWritten : "lightningcss";
        }

        return written && !wasLightning ? _minifierAsWritten : null;
    }

    // Takes the selected version of one engine out of the user's cache.
    private Task RemoveAsync(EngineChoice engine)
    {
        string version = engine.Chosen ?? engine.Default;
        try
        {
            long freed = _versions.Remove(engine.Kind, version);
            _log.Write($"{engine.Name} {version} removed from the engine cache");
            Status = $"Removed {engine.Name} {version} from your engine cache ({(freed / 1048576.0).ToString("0.0", CultureInfo.InvariantCulture)} MB freed). It is downloaded again when a project needs it."
                + (_versions.WorksOffline ? " Work offline is on, so that will fail until it is turned off." : string.Empty);
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is EngineResolutionException)
        {
            Status = $"{engine.Name} {version} could not be removed: {ex.Message} Close anything that is using it and try again.";
        }

        engine.Mark(_versions.Cached(engine.Kind));
        return Task.CompletedTask;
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
            var user = new UserSettings { MirrorUrl = mirror, CacheDirectory = cache, Offline = Offline };
            user.OutputFolders.AddRange(UserSettings.Load().OutputFolders);
            user.Save();
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
        {
            Status = "Not saved: " + ex.Message;
            return Task.CompletedTask;
        }

        // The cache folder may have just changed.
        foreach (EngineChoice engine in Engines)
        {
            engine.Mark(_versions.Cached(engine.Kind));
        }

        string? directory = ProjectDirectory;
        if (directory == null)
        {
            Status = "Saved.";
            return Task.CompletedTask;
        }

        string? minifier = ChosenMinifier();
        ProjectFileEdit edit = ProjectSettingsEditor.Save(
            directory,
            new ProjectSettingsValues
            {
                EsbuildVersion = Esbuild.Chosen,
                SassVersion = Sass.Chosen,
                LightningCssVersion = LightningCss.Chosen,
                Target = Target,
                CssMinifier = minifier,
            });
        Diagnostic? error = edit.Diagnostics.FirstOrDefault(d => d.Severity == DiagnosticSeverity.Error);
        if (error != null)
        {
            Status = "Your own settings were saved; the project's were not: " + error.Message;
            return Task.CompletedTask;
        }

        _minifierAsWritten = minifier;
        if (edit.Changed)
        {
            _log.Write($"[{Path.GetFileName(directory)}] settings saved to {ProjectSettings.FileName}");
            CanCreate = false;
        }

        Status = edit.Changed ? $"Saved. {ProjectSettings.FileName} in {Path.GetFileName(directory)} was updated." : "Saved.";
        return Task.CompletedTask;
    }
}

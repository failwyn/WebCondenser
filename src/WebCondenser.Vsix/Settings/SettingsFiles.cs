using System;
using System.IO;

namespace WebCondenser.Vsix.Settings;

// Reads and writes the user's own settings file for the settings window.
internal sealed class SettingsFiles
{
    public SettingsFiles()
        : this(UserSettings.DefaultFile)
    {
    }

    internal SettingsFiles(string userFile)
    {
        UserFile = userFile;
    }

    public string UserFile { get; }

    public UserSettings LoadUser() => UserSettings.Load(UserFile);

    // Null when the settings were saved; otherwise why they were not.
    public string? SaveUser(string mirror, string cacheFolder, bool offline)
    {
        mirror = mirror.Trim();
        cacheFolder = cacheFolder.Trim();
        if (mirror.Length > 0 && !UserSettings.IsValidMirrorUrl(mirror))
        {
            return "the package source must be an http or https address.";
        }

        if (cacheFolder.Length > 0 && !Path.IsPathFullyQualified(Environment.ExpandEnvironmentVariables(cacheFolder)))
        {
            return "the engine cache folder must be a full path.";
        }

        try
        {
            // The window does not show the approved output folders, so they are carried over.
            var user = new UserSettings { MirrorUrl = mirror, CacheDirectory = cacheFolder, Offline = offline };
            user.OutputFolders.AddRange(LoadUser().OutputFolders);
            user.Save(UserFile);
            return null;
        }
        catch (Exception ex) when (FileProblem.Is(ex))
        {
            return ex.Message;
        }
    }
}

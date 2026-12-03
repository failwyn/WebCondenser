using System.Reflection;

namespace WebCondenser;

// The NuGet package that runs WebCondenser in a project's build.
public static class BuildPackage
{
    public const string Id = "WebCondenser.Build";

    // The package version released together with this assembly.
    public static string Version { get; } = ReadVersion();

    private static string ReadVersion()
    {
        var version = typeof(BuildPackage).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (string.IsNullOrEmpty(version))
        {
            return "0.0.0";
        }

        var build = version!.IndexOf('+');
        return build < 0 ? version : version.Substring(0, build);
    }
}

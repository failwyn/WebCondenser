using WebCondenser.Engines;

namespace WebCondenser.Cli;

internal static class HelpText
{
    public static string Create(string version) =>
$@"WebCondenser {version} - compiles Sass, then bundles and minifies JavaScript and CSS.

Usage:
  webcondenser [build] [path] [options]        Compile, then bundle (the default command)
  webcondenser clean [path]                    Delete the generated files
  webcondenser import [path] [options]         Move bundleconfig.json and compilerconfig.json
                                               into webcondenser.json
  webcondenser init [path]                     Start a webcondenser.json in a project that has no
                                               config file yet
  webcondenser engines [path] [options]        Show which engines are used and where they come from
  webcondenser seed-engines [path] [options]   Download the engines into the cache, for example to
                                               prepare a machine without internet access

path is a project folder (default: the current folder) or one config file. bundleconfig.json
builds only the bundles, compilerconfig.json only the compile entries, webcondenser.json everything.

Build options:
  -f, --force                    Rebuild even when the outputs are up to date
      --target <target>          esbuild target when neither the bundle nor webcondenser.json
                                 sets one (default: esnext)
      --engine-warnings          Also report esbuild warnings

Engine options:
      --esbuild-version <v>      Use this esbuild version instead of the project's
      --sass-version <v>         Use this Dart Sass version instead of the project's
      --lightningcss-version <v> Use this Lightning CSS version instead of the project's
      --esbuild-path <file>      Use this esbuild.exe
      --sass-path <file>         Use this dart.exe (sass.snapshot must sit beside it)
      --lightningcss-path <file> Use this lightningcss.exe
      --engine-cache <folder>    Engine cache (default: %LOCALAPPDATA%\WebCondenser\tools)
      --mirror <url>             npm-compatible registry tried before registry.npmjs.org
      --offline                  Never download an engine
      --allow-unlisted-engines   Download a version this release has no hash for without asking;
                                 its npm registry signature is still checked
      --arch <x64|arm64|all>     seed-engines: platform to download for (default: this machine's)
      --tools <folder>           seed-engines: also write the engines as <engine>\<platform>\ with
                                 an engines.json, the layout a build package carries

Import options:
      --keep                     Leave the old files in place (default: rename them to .bak)
      --delete                   Delete the old files
      --no-bundles               Do not import bundleconfig.json
      --no-compile               Do not import compilerconfig.json

Other options:
  -q, --quiet                    Print warnings and errors only
  -v, --verbose                  Print the engines used and every file written
  -h, --help                     Show this help
      --version                  Show the version

Environment variables:
  {EngineResolverOptions.CacheVariable}, {EngineResolverOptions.MirrorVariable}, {EngineResolverOptions.OfflineVariable}=1,
  {EngineResolverOptions.AllowUnlistedVariable}=1, {EngineResolverOptions.EsbuildPathVariable}, {EngineResolverOptions.SassPathVariable},
  {EngineResolverOptions.LightningCssPathVariable}

Engines: esbuild {EngineResolver.DefaultVersion(EngineKind.Esbuild)}, Dart Sass {EngineResolver.DefaultVersion(EngineKind.Sass)} unless the project pins others.
Lightning CSS {EngineResolver.DefaultVersion(EngineKind.LightningCss)} is fetched only for a project that uses it, for autoPrefix or as its
stylesheet minifier.
Exit codes: 0 success, 1 errors, 2 invalid arguments.
";
}

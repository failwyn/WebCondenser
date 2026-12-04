# WebCondenser.Cli

`webcondenser` compiles Sass and JSX, then bundles and minifies JavaScript and CSS, from the command line.

It is the command-line tool of [WebCondenser](https://github.com/failwyn/WebCondenser), the successor to Bundler & Minifier and Web Compiler, and it reads their `bundleconfig.json` and `compilerconfig.json` as they are. It runs [esbuild](https://esbuild.github.io/) and [Dart Sass](https://sass-lang.com/dart-sass/) directly, so there is no Node.js to install. It runs on Windows, x64 and arm64.

> **Alpha (early access).** WebCondenser is new and still changing. Expect rough edges, and settings or commands may change before version 1.0. Please report problems in the [issue tracker](https://github.com/failwyn/WebCondenser/issues).

## Install

It needs the .NET 10 runtime or later. During the alpha it is a prerelease, which is why the command says `--prerelease`:

```
dotnet tool install --global WebCondenser.Cli --prerelease
```

## Use

Run it in a project folder that has a `webcondenser.json`, or the old configuration files:

```
webcondenser
```

Stylesheets are compiled first, then the bundles are made. Outputs that are up to date are left alone.

| Command | Does |
|---|---|
| `webcondenser [build] [path]` | Compiles, then bundles. This is the default command. |
| `webcondenser clean [path]` | Deletes the generated files. |
| `webcondenser init [path]` | Starts a `webcondenser.json` in a project that has no configuration file yet. |
| `webcondenser import [path]` | Moves `bundleconfig.json` and `compilerconfig.json` into `webcondenser.json`. |
| `webcondenser engines [path]` | Shows which engines are used and where they come from. |
| `webcondenser seed-engines [path]` | Downloads the engines into the cache, for example to prepare a machine without internet access. |

`path` is a project folder (the current folder when left out) or one configuration file. `webcondenser --help` lists every option.

Warnings and errors are written in MSBuild's format, so a build step or an editor picks them up. The exit code is 0 for success, 1 for errors and 2 for invalid arguments.

## Say what to build

`webcondenser init` writes a starter `webcondenser.json`. A small one looks like this:

```jsonc
{
  // Sass files to compile, each to one stylesheet.
  "compile": [
    {
      "inputFile": "Styles/site.scss",
      "outputFile": "wwwroot/css/site.css"
    }
  ],

  // Files to join into one and minify, in the order listed.
  "bundles": [
    {
      "outputFileName": "wwwroot/js/site.min.js",
      "inputFiles": [
        "wwwroot/js/one.js",
        "wwwroot/js/two.js"
      ]
    }
  ]
}
```

This writes `site.css`, a minified `site.min.css` beside it, and `site.min.js`. Every setting is described in the [configuration reference](https://github.com/failwyn/WebCondenser/blob/main/CONFIGURATION.md).

## Engines

The engines are not inside the tool. They are downloaded from the npm registry on first use into `%LOCALAPPDATA%\WebCondenser\tools`, and each download is verified before it is run. [Lightning CSS](https://lightningcss.dev/) is fetched only for a project that uses it, for vendor prefixes or as its stylesheet minifier.

`--mirror <url>` names a registry to try first, such as a company mirror, and `--offline` stops all downloads. Choosing versions and the other settings are covered in the [README](https://github.com/failwyn/WebCondenser#engines).

## The other parts

The same configuration is built by the WebCondenser extension for Visual Studio, which rebuilds outputs as you save, and by the build package [WebCondenser.Build](https://www.nuget.org/packages/WebCondenser.Build), which does the work in `dotnet build`, MSBuild and CI.

## Support and licence

WebCondenser is free. If it is useful to you or your company, you can support its upkeep through [GitHub Sponsors](https://github.com/sponsors/failwyn).

It is released under the [MIT licence](https://github.com/failwyn/WebCondenser/blob/main/LICENSE.txt). The engines it runs are separate programs under their own licences: esbuild (MIT), Dart Sass (MIT) and, for projects that ask for it, Lightning CSS (MPL-2.0).

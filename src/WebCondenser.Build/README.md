# WebCondenser.Build

Compiles Sass and JSX, then bundles and minifies JavaScript and CSS, whenever the project builds: in `dotnet build`, MSBuild, Visual Studio and CI.

It is the build package of [WebCondenser](https://github.com/failwyn/WebCondenser), the successor to Bundler & Minifier and Web Compiler, and it takes the place of their `BuildBundlerMinifier` and `BuildWebCompiler` packages. [esbuild](https://esbuild.github.io/) and [Dart Sass](https://sass-lang.com/dart-sass/) come inside it, so there is no Node.js to install. It runs on Windows.

> **Alpha (early access).** WebCondenser is new and still changing. Expect rough edges, and settings or commands may change before version 1.0. Please report problems in the [issue tracker](https://github.com/failwyn/WebCondenser/issues).

## Install

Add it to the web project. During the alpha it is a prerelease, which is why the command says `--prerelease`; in Visual Studio's package manager, tick **Include prerelease** to see it.

```
dotnet add package WebCondenser.Build --prerelease
```

It is a development dependency: none of its own files are copied to the project's output.

## Say what to build

Put a `webcondenser.json` in the project folder:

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

Then build the project as usual. This writes `site.css`, a minified `site.min.css` beside it, and `site.min.js`. Outputs that are up to date are left alone, and Clean deletes the generated files.

Every setting is described in the [configuration reference](https://github.com/failwyn/WebCondenser/blob/main/CONFIGURATION.md).

## Coming from Bundler & Minifier or Web Compiler

An existing `bundleconfig.json` and `compilerconfig.json` are read as they are; no `webcondenser.json` is needed. Remove the old build packages (such as `BuildBundlerMinifier` and `BuildWebCompiler2022`) from the project, or the same files are processed twice.

What is different from the old tools is listed in the [README](https://github.com/failwyn/WebCondenser#coming-from-bundler--minifier-or-web-compiler).

## Project file properties

| Property | Value | Effect |
|---|---|---|
| `RunWebCondenser` | `false` | Turns the build and clean steps off. |
| `WebCondenserForce` | `true` | Rebuilds even when the outputs are up to date. |
| `WebCondenserOffline` | `true` | Never downloads an engine. |
| `WebCondenserBuildDependsOn` | target names | Targets to run first, such as the ones that compile TypeScript. |

The step runs early in a build, before the project is compiled. A bundle whose input is made later in the same build, as a script compiled from TypeScript is, needs the targets that make it named in `WebCondenserBuildDependsOn`. The [README](https://github.com/failwyn/WebCondenser#typescript-and-other-steps-that-make-scripts) has the target names, and the [configuration reference](https://github.com/failwyn/WebCondenser/blob/main/CONFIGURATION.md#build-package-properties) lists every property.

## Engines

The build uses the esbuild and Dart Sass that come in the package, so it needs no download. Two things are fetched from the npm registry instead, and verified before they run:

- an engine version pinned under `engines` in `webcondenser.json`, when it is not the one in the package
- [Lightning CSS](https://lightningcss.dev/), for a project that uses it for vendor prefixes or as its stylesheet minifier

Mirrors, offline machines and choosing versions are covered in the [README](https://github.com/failwyn/WebCondenser#engines).

## The other parts

The same configuration is built by the WebCondenser extension for Visual Studio, which rebuilds outputs as you save, and by the command-line tool [WebCondenser.Cli](https://www.nuget.org/packages/WebCondenser.Cli).

## Support and licence

WebCondenser is free. If it is useful to you or your company, you can support its upkeep through [GitHub Sponsors](https://github.com/sponsors/failwyn).

It is released under the [MIT licence](https://github.com/failwyn/WebCondenser/blob/main/LICENSE.txt). esbuild and Dart Sass are separate programs under their own licences; see `THIRD-PARTY-NOTICES.txt` in the package.

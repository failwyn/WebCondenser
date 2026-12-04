# Configuring WebCondenser

Everything WebCondenser does in a project is set in `webcondenser.json`, in the project folder. The file is JSON and may contain comments. Paths in it are relative to the file and are written with forward slashes.

A project coming from Bundler & Minifier or Web Compiler can keep `bundleconfig.json` and `compilerconfig.json` instead; the entries and options described here are the same in those files. The Visual Studio extension builds on save only where a `webcondenser.json` exists. See [the README](README.md#coming-from-bundler--minifier-or-web-compiler).

An output may be anywhere, such as in another project. The Visual Studio extension writes outside the project's folder and its solution's only after you approve the folder; see [the README](README.md#files-outside-the-solution).

- [The file at a glance](#the-file-at-a-glance)
- [Completion in the editor](#completion-in-the-editor)
- [Bundles](#bundles)
- [Minify options](#minify-options)
- [Compiling Sass](#compiling-sass)
- [Compiling scripts](#compiling-scripts)
- [Lightning CSS](#lightning-css)
- [Build package properties](#build-package-properties)

## The file at a glance

```jsonc
{
  // Engine versions for everyone who builds the project.
  "engines": {
    "esbuild": "0.28.2",
    "sass": "1.108.2",
    "lightningcss": "1.33.0"
  },

  // Target for bundles and compiled scripts that do not set their own.
  "target": "es2020",

  // What minifies stylesheets: "esbuild" or "lightningcss".
  "cssMinifier": "esbuild",

  // Options for every compile entry.
  "compileDefaults": {
    "compilers": {
      "sass": {
        "sourceMap": true
      }
    },
    "minifiers": {
      "css": {
        "enabled": true
      }
    }
  },

  // Files to compile: Sass to a stylesheet, .jsx, .es6 or .js to a script.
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

Every member is optional.

| Member | Default | Meaning |
|---|---|---|
| `engines` | the versions released with WebCondenser | Exact versions of `esbuild`, `sass` and `lightningcss` to use. See [Engines](README.md#engines) in the README. |
| `target` | `esnext` | The `minify.target` of every bundle that does not set one, and the `options.target` of every [compiled script](#compiling-scripts) that does not set one. |
| `cssMinifier` | `esbuild` | The program that minifies stylesheets: `esbuild` or `lightningcss`. |
| `compileDefaults` | none | Options applied to every compile entry. See [Defaults for every entry](#defaults-for-every-entry). |
| `compile` | none | The files to compile. See [Compiling Sass](#compiling-sass) and [Compiling scripts](#compiling-scripts). |
| `bundles` | none | The files to join and minify. See [Bundles](#bundles). |

The compile entries are built before the bundles are made, so a bundle can take a compiled stylesheet or script as input.

### Completion in the editor

The file has a [JSON schema](schema/webcondenser.schema.json). An editor that reads schemas, such as Visual Studio or Visual Studio Code, then offers the settings as you type, describes each one, and marks a name or value WebCondenser does not know. Name the schema at the top of the file:

```jsonc
{
  "$schema": "https://raw.githubusercontent.com/failwyn/WebCondenser/main/schema/webcondenser.schema.json",
  "target": "es2020"
}
```

WebCondenser itself does not read that line. The schema knows the names as they are written in this document; WebCondenser also reads a name written in another case, such as `OutputFileName`, and the editor marks that one.

## Bundles

A bundle joins its input files in the order listed and minifies the result.

```jsonc
{
  "outputFileName": "wwwroot/css/site.min.css",
  "inputFiles": [
    "wwwroot/css/reset.css",
    "wwwroot/css/site.css"
  ],
  "minify": {
    "enabled": true
  },
  "sourceMap": false
}
```

| Member | Default | Meaning |
|---|---|---|
| `outputFileName` | required | The file to write. It must end in `.js` or `.css` to be minified. |
| `inputFiles` | required | The files to join. See [Input files](#input-files). |
| `minify` | minify with the defaults | See [Minify options](#minify-options). |
| `sourceMap` | `false` | Write a source map beside the minified file, as `<minified file>.map`. |
| `sourceMapRootPath` | none | The `sourceRoot` written into the source map. |
| `includeInProject` | `true` | Used by the Visual Studio extension only: add the output to a project that lists its files one by one. |

### What is written

| `outputFileName` | `minify.enabled` | Files written |
|---|---|---|
| `site.js` | `true` | `site.js` (joined) and `site.min.js` (minified) |
| `site.min.js` | `true` | `site.min.js` (minified) only |
| `site.js` | `false` | `site.js` (joined) only |

A name counts as minified when it contains `.min.`. With `"gzip": true` in `minify`, a `.gz` copy is written beside the minified file, or beside the joined file when minification is off.

A bundle is skipped when its outputs are newer than its inputs and the configuration file, and it still takes the same files as when it was last made. When minification fails, the previous output is left in place.

### Input files

Each item of `inputFiles` is one of these:

| Item | Example | Takes |
|---|---|---|
| A file | `wwwroot/js/one.js` | That file. |
| A folder | `wwwroot/js/parts` | The files directly inside it that have the output's extension, in alphabetical order. |
| A pattern | `wwwroot/js/**/*.js` | Every match, in alphabetical order. Patterns understand `*`, `**`, `?`, `[abc]` and `{a,b}`. Only files with the same extension as the first item of the list are taken. |
| An exclusion | `!wwwroot/js/**/*.min.js` | Removes every match from the list, wherever the exclusion is written. |

A file is taken once, at the first place it appears. The bundle's own output and its minified copy are never inputs, also when a folder or pattern would take them. A file that does not exist is skipped with a warning. A pattern that cannot be read, such as a range written backwards (`[z-a]`), is an error, and the bundle is not written.

A file whose own name holds `[` or `{` is taken as that file when it exists, and as a pattern otherwise.

### Entries that are skipped

- An entry with a name no file can have, such as one holding `<`, `>`, `|` or `"`, is an error and is skipped. The same goes for a compile entry.
- An output ending in `.html` or `.htm` is skipped with a warning. HTML is not bundled or minified.
- An output of any other type is joined but not minified, with a warning.
- `ignoreAllErrors` is not supported. Errors in a script or stylesheet must be fixed before the bundle can be minified.

## Minify options

These go in the `minify` object of a bundle. A compile entry takes the same object for its minified copy; the stylesheet options apply to a compiled stylesheet and the script options to a compiled script.

```jsonc
"minify": {
  "enabled": true,
  "target": "es2017",
  "renameLocals": true,
  "gzip": false
}
```

### All files

| Option | Default | Meaning |
|---|---|---|
| `enabled` | `true` | Minify. With `false` the files are only joined. |
| `target` | the project's `target`, or `esnext` | The oldest language version or browsers the output must run on, as esbuild writes it: `es2017`, or a list such as `chrome100,safari15,firefox102`. `esnext` leaves the syntax as written. |
| `outputMode` | `singleLine` | `multipleLines` keeps line breaks and indents with two spaces. Names are still shortened and syntax still simplified. |
| `gzip` | `false` | Also write a `.gz` copy. |

With a script target lower than `esnext`, esbuild rewrites newer syntax. If that rewrite would need helper functions added to the global scope, the bundle is not written and an error names the file. Raise the target, or leave it at `esnext`.

### Scripts only

| Option | Default | Meaning |
|---|---|---|
| `renameLocals` | `true` | Shorten the names of local variables and functions. |
| `preserveImportantComments` | `true` | Keep licence comments (`/*! ... */` and comments with `@license` or `@preserve`). |
| `alwaysEscapeNonAscii` | `false` | Write characters outside ASCII as escapes. |

### Stylesheets only

| Option | Default | Meaning |
|---|---|---|
| `engine` | the project's `cssMinifier`, or `esbuild` | `esbuild` or `lightningcss`. See [Lightning CSS](#lightning-css). |
| `commentMode` | `important` | `important` keeps `/*! ... */` comments. `none` removes every comment. |
| `adjustRelativePaths` | `true` | Rewrite relative `url(...)` paths so they still point at the same files from the output's folder. |

### Options from Bundler & Minifier that do nothing

These were settings of NUglify, the minifier Bundler & Minifier used. An old configuration that has them still builds.

| Option | What happens |
|---|---|
| `termSemicolons`, `evalTreatment`, `decodeEscapes` | Accepted and ignored. |
| `indent`, `indentSize` | Ignored. With `"outputMode": "multipleLines"` a warning says the output is always indented with two spaces. |
| `commentMode` set to `all` or `hacks` | Warning. Only `/*! ... */` comments are kept. |
| `colorNames` | Warning. The shortest form of each colour is used. |
| `engine` on a script bundle | Warning. Scripts are always minified by esbuild. |

## Compiling Sass

A compile entry turns one `.scss` or `.sass` file into one stylesheet, and by default writes a minified copy beside it.

```jsonc
{
  "inputFile": "Styles/site.scss",
  "outputFile": "wwwroot/css/site.css",
  "minify": {
    "enabled": true
  },
  "options": {
    "sourceMap": true,
    "loadPaths": "Styles/vendor;node_modules"
  }
}
```

| Member | Default | Meaning |
|---|---|---|
| `inputFile` | required | The Sass file. A `.jsx`, `.es6` or `.js` file is [compiled as a script](#compiling-scripts). Files of other languages (LESS, Stylus and so on) are skipped with a warning. |
| `outputFile` | required | The stylesheet to write. |
| `minify` | minify with the defaults | The [minify options](#minify-options) for the copy written as `<name>.min.css`. `"enabled": false` writes no copy. |
| `sourceMap` | `false` | The same as `options.sourceMap`. |
| `options` | none | The Sass options below. |
| `outputUTF8Identifier` | `true` | Start the stylesheet, and its minified copy, with a UTF-8 byte order mark. |
| `includeInProject` | `true` | Used by the Visual Studio extension only: add the output to a project that lists its files one by one. |

An entry is compiled again when its input, or any file that input uses through `@use`, `@forward` or `@import`, is newer than the output. When Sass reports an error, the previous stylesheet is left in place. Sass errors are reported with their file and line; Sass warnings are not shown.

### Sass options

| Option | Default | Meaning |
|---|---|---|
| `sourceMap` | `false` | Put a source map inside the stylesheet. No separate `.map` file is written. |
| `embedSources` | `true` | Include the text of the Sass files in the source map. `false` makes the stylesheet much smaller. |
| `sourceMapUrls` | `relative` | `relative` or `absolute`: how the source map names the Sass files. |
| `style` | `expanded` | `expanded` or `compressed`. |
| `loadPaths` | none | Folders Sass searches for `@use` and `@import`, separated by `;` or `,`. |
| `relativeUrls` | `true` | Rewrite relative `url(...)` paths so they still point at the same files from the output's folder. |
| `quietDeps` | `true` | Passed to Sass as `--quiet-deps`. Sass warnings are not shown at present, so it changes nothing you can see. |
| `autoPrefix` | none | Add vendor prefixes for these browsers. See [Vendor prefixes](#vendor-prefixes). |

### Defaults for every entry

`compileDefaults` holds options for all compile entries. An entry's own value wins.

```jsonc
"compileDefaults": {
  "compilers": {
    "sass": {
      "sourceMap": true,
      "autoPrefix": "last 2 versions, > 5%"
    }
  },
  "minifiers": {
    "css": {
      "enabled": true,
      "gzip": false
    }
  }
}
```

- `compilers.sass` takes the [Sass options](#sass-options).
- `compilers.babel` takes the [script options](#compiling-scripts). The name is the one Web Compiler's defaults file has; esbuild does the compiling.
- `minifiers.css` takes the [minify options](#minify-options) for the minified copies of stylesheets, and `minifiers.javascript` those for the minified copies of scripts.

`relativeUrls` and `quietDeps` can only be turned off on the entry itself, not here. This matches Web Compiler.

A project without `compileDefaults` in `webcondenser.json` reads `compilerconfig.json.defaults` instead, if it has one. Only its `compilers.sass`, `compilers.babel`, `minifiers.css` and `minifiers.javascript` sections are used.

## Compiling scripts

A compile entry whose input ends in `.jsx`, `.es6` or `.js` is turned into one plain JavaScript file by esbuild, and by default a minified copy is written beside it. This is the job Babel had in Web Compiler.

```jsonc
{
  "inputFile": "Scripts/app.jsx",
  "outputFile": "wwwroot/js/app.js",
  "options": {
    "sourceMap": true,
    "target": "es2017"
  }
}
```

- JSX becomes `React.createElement` calls, in any of the three kinds of file. The page loads React itself, as before.
- The rest of the syntax is left as written unless a `target` asks for older syntax.
- The file is not bundled: `import` and `export` statements stay as they are.

The members of the entry are the ones [a Sass entry](#compiling-sass) has. The minified copy is written as `<name>.min.js` and takes the script [minify options](#minify-options).

A `.js` file is compiled only when an entry names it, and its `outputFile` must be another file, such as `site.es5.js` for `site.js`; an entry that would write over its own input is an error. In Visual Studio, **Add to Compile List** is offered on `.jsx` and `.es6` files. An entry for a `.js` file is written by hand, or comes from Web Compiler's file.

| Option | Default | Meaning |
|---|---|---|
| `sourceMap` | `false` | Put a source map inside the script. No separate `.map` file is written. |
| `target` | the project's `target`, or `esnext` | The oldest language version or browsers the script must run on, written as for [`minify.target`](#all-files). The minified copy is held to the same target unless its own `minify.target` names another. |
| `compact` | none | Accepted and ignored. It was a setting of Babel. |

An entry is compiled again when its input is newer than the output. When esbuild reports an error, the previous script is left in place, and the error is reported with its file and line.

With a target lower than the script's own syntax, esbuild may put small helper functions at the top of the output, each named `__` and a word, such as `__pow`.

### The output is not ES5

Web Compiler's Babel turned every script into ES5. esbuild leaves the syntax as written unless a `target` asks for older, and the oldest it can rewrite to is ES2015. A script that uses syntax newer than ES5 therefore no longer runs in Internet Explorer or another engine that only knows ES5. With `"target": "es5"`, such a script is an error that names each place, and nothing is written.

An import of a compile list that holds scripts says this once. A build does not repeat it.

## Lightning CSS

[Lightning CSS](https://lightningcss.dev/) is an optional third engine. It is downloaded only by a project that uses it, for either of the two jobs below.

### As the stylesheet minifier

esbuild minifies stylesheets unless you choose Lightning CSS. The most specific choice wins:

| For | Setting |
|---|---|
| The whole project | `"cssMinifier": "lightningcss"` at the top of `webcondenser.json` |
| Every compiled stylesheet's minified copy | `"engine": "lightningcss"` in `compileDefaults.minifiers.css` |
| One bundle, or one compile entry's minified copy | `"minify": { "engine": "lightningcss" }` on that entry |

`"engine": "esbuild"` on an entry opts it out of the project's choice. Scripts are always minified by esbuild.

Lightning CSS output is usually a few percent smaller than esbuild's, and the difference shrinks after gzip. It gets there by merging and reordering rules more than esbuild does, so compare the pages once when you switch.

What is different with Lightning CSS as the minifier:

- **Target.** A `target` that names browsers (`chrome`, `edge`, `firefox`, `safari`, `ios`, `opera` or `ie` with a version) is passed on. A language version such as `es2017` or `esnext` names no browser and is not.
- **Licence comments.** Each input's `/*! ... */` comments are moved to the top of that input's part of the output. esbuild leaves them where they stood. `"commentMode": "none"` removes them with either engine.
- **Source maps.** The map points at the right source file and rule, but not at each declaration.
- **Things it cannot read.** Old hacks such as `*zoom` are reported as warnings with the file and line, and the whole rule they sit in can be left out of the output. esbuild passes them through unchanged.

`outputMode`, `gzip`, `adjustRelativePaths` and `sourceMap` work as with esbuild.

### Vendor prefixes

`autoPrefix` on a compile entry, or in `compileDefaults.compilers.sass`, adds vendor prefixes to the compiled stylesheet. Its value is a [Browserslist](https://browsersl.ist/) query, the same value Web Compiler took:

```jsonc
"options": {
  "autoPrefix": "last 2 versions, > 5%"
}
```

The minified copy is made from the prefixed stylesheet, so it has the prefixes too.

What to expect:

- The whole stylesheet is rewritten: values are normalised and declarations may change order. Entries without `autoPrefix` are still exactly what Sass wrote.
- Comments are kept. A comment that sat between two declarations moves to the top of its rule.
- Anything Lightning CSS cannot read is reported as a warning with its line, and the rule it sits in can be left out.
- A query it cannot read is an error and nothing is written.
- Only compile entries can be prefixed. A bundle of plain `.css` files cannot.

## Build package properties

A project that references `WebCondenser.Build` can set these in its project file to change what happens on build:

| Property | Value | Effect |
|---|---|---|
| `RunWebCondenser` | `false` | Turns the build and clean steps off. |
| `WebCondenserTarget` | a target such as `es2020` | The esbuild target when neither a bundle nor `webcondenser.json` sets one. |
| `WebCondenserForce` | `true` | Rebuilds even when the outputs are up to date. |
| `WebCondenserOffline` | `true` | Never downloads an engine. |
| `WebCondenserEngineWarnings` | `true` | Also reports esbuild warnings. |
| `WebCondenserAllowUnlistedEngines` | `true` | Downloads a pinned engine version this package has no hash for. |
| `WebCondenserPublishConfig` | `true` | Publishes `webcondenser.json` with the site. |
| `WebCondenserContentOutputs` | `false` | Leaves files generated under `wwwroot` out of this build's content. |
| `WebCondenserBuildDependsOn` | target names | Targets to run first, such as the ones that compile TypeScript. See [the README](README.md#typescript-and-other-steps-that-make-scripts). |

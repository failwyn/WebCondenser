using System.Collections.Generic;
using System.Threading;

namespace WebCondenser.Internal;

// The inputs of one bundle and how they are to be minified.
internal sealed class MinifyRequest
{
    public MinifyRequest(IReadOnlyList<string> inputs, string workingDirectory, string outputDirectory, EsbuildSettings settings)
    {
        Inputs = inputs;
        WorkingDirectory = workingDirectory;
        OutputDirectory = outputDirectory;
        Settings = settings;
    }

    public IReadOnlyList<string> Inputs { get; }

    // The bundle's own folder, which file names in messages are relative to.
    public string WorkingDirectory { get; }

    // Where the minified parts are written.
    public string OutputDirectory { get; }

    public EsbuildSettings Settings { get; }

    // Stylesheets when true, scripts otherwise.
    public bool Css { get; set; }

    public bool SourceMap { get; set; }

    public bool ReportWarnings { get; set; }
}

// A program that minifies each input on its own into <output directory>\p<index>, with its map beside it when asked.
internal interface IMinifier
{
    EngineRunResult Minify(MinifyRequest request, CancellationToken cancellationToken);
}

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.Extensibility;
using Microsoft.VisualStudio.Extensibility.Shell;
using WebCondenser.Engines;

namespace WebCondenser.Vsix;

// Finds the engines for a project, asking before a version without a built-in hash is downloaded.
internal sealed class EngineProvider
{
    private readonly VisualStudioExtensibility _extensibility;
    private readonly OutputLog _log;
    private readonly HashSet<string> _declined = new HashSet<string>(StringComparer.Ordinal);

    public EngineProvider(VisualStudioExtensibility extensibility, OutputLog log)
    {
        _extensibility = extensibility;
        _log = log;
    }

    public Task<EngineLocation> ResolveAsync(EngineKind kind, string projectDirectory, CancellationToken cancellationToken)
    {
        EngineResolverOptions options = EngineResolverOptions.FromEnvironment();
        options.Log = _log.Write;
        options.ConfirmDownload ??= AskAsync;
        return new EngineResolver(options).ResolveAsync(kind, projectDirectory, null, cancellationToken);
    }

    private async Task<bool> AskAsync(EngineDownloadRequest request, CancellationToken cancellationToken)
    {
        string name = request.Kind == EngineKind.Sass ? "Dart Sass" : request.Kind == EngineKind.LightningCss ? "Lightning CSS" : "esbuild";
        string key = name + " " + request.Version;
        lock (_declined)
        {
            // Asked once per session; a no is not asked again on every save.
            if (_declined.Contains(key))
            {
                return false;
            }
        }

        bool approved = await _extensibility.Shell().ShowPromptAsync(
            $"This project asks for {key}, a version WebCondenser has no built-in checksum for. Its npm registry signature is valid.\n\nDownload it from {request.Url.Host} and run it?",
            PromptOptions.OKCancel,
            cancellationToken).ConfigureAwait(false);

        if (!approved)
        {
            lock (_declined)
            {
                _declined.Add(key);
            }
        }

        return approved;
    }
}
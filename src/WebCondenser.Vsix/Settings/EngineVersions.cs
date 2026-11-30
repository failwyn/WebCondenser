using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WebCondenser.Engines;

namespace WebCondenser.Vsix.Settings;

// The engine versions offered in the settings window; published lists are kept for the session.
internal sealed class EngineVersions
{
    private const int PublishedShown = 40;
    private readonly ConcurrentDictionary<EngineKind, IReadOnlyList<string>> _published = new ConcurrentDictionary<EngineKind, IReadOnlyList<string>>();

    // Versions on this machine plus the newest published ones. Problem says why the published ones are missing.
    public async Task<(IReadOnlyList<string> Versions, string? Problem)> GetAsync(EngineKind kind, bool refresh, CancellationToken cancellationToken)
    {
        EngineResolverOptions options = EngineResolverOptions.FromEnvironment();
        var resolver = new EngineResolver(options);
        var versions = new List<string>();
        string? problem = null;

        try
        {
            versions.AddRange(resolver.GetLocalVersions(kind));
            if (!refresh && _published.TryGetValue(kind, out IReadOnlyList<string>? known))
            {
                versions.AddRange(known);
            }
            else if (!options.AllowDownload)
            {
                problem = "Working offline: only the versions on this machine are listed.";
            }
            else
            {
                IReadOnlyList<string> published = await resolver.GetPublishedVersionsAsync(kind, cancellationToken).ConfigureAwait(false);
                _published[kind] = published.Take(PublishedShown).ToList();
                versions.AddRange(_published[kind]);
            }
        }
        catch (EngineResolutionException ex)
        {
            problem = ex.Message;
        }
        catch (OperationCanceledException)
        {
            problem = "The package source did not answer in time; only the versions on this machine are listed.";
        }

        return (EngineResolver.NewestFirst(versions), problem);
    }
}

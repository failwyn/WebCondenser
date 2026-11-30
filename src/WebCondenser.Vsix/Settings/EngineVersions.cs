using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WebCondenser.Engines;

namespace WebCondenser.Vsix.Settings;

internal sealed class EngineVersionList
{
    public EngineVersionList(IReadOnlyList<string> versions, IReadOnlyCollection<string> cached, string? problem)
    {
        Versions = versions;
        Cached = cached;
        Problem = problem;
    }

    // Every version to offer, newest first.
    public IReadOnlyList<string> Versions { get; }

    // Those of them that are in the user's engine cache.
    public IReadOnlyCollection<string> Cached { get; }

    // Why the published versions are missing; null when they are there.
    public string? Problem { get; }
}

// The engine versions offered in the settings window; published lists are kept for the session.
internal sealed class EngineVersions
{
    private readonly ConcurrentDictionary<EngineKind, IReadOnlyList<string>> _published = new ConcurrentDictionary<EngineKind, IReadOnlyList<string>>();

    // Versions on this machine plus the published ones.
    public async Task<EngineVersionList> GetAsync(EngineKind kind, bool refresh, CancellationToken cancellationToken)
    {
        EngineResolverOptions options = EngineResolverOptions.FromEnvironment();
        var resolver = new EngineResolver(options);
        var versions = new List<string>();
        IReadOnlyCollection<string> cached = Array.Empty<string>();
        string? problem = null;

        try
        {
            versions.AddRange(resolver.GetLocalVersions(kind));
            cached = resolver.GetCachedVersions(kind);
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
                _published[kind] = await resolver.GetPublishedVersionsAsync(kind, cancellationToken).ConfigureAwait(false);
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

        return new EngineVersionList(EngineResolver.NewestFirst(versions), cached, problem);
    }

    // The versions in the user's engine cache right now.
    public IReadOnlyCollection<string> Cached(EngineKind kind)
    {
        try
        {
            return new EngineResolver(EngineResolverOptions.FromEnvironment()).GetCachedVersions(kind);
        }
        catch (EngineResolutionException)
        {
            return Array.Empty<string>();
        }
    }

    // Deletes a version from the user's engine cache and returns the bytes freed.
    public long Remove(EngineKind kind, string version) =>
        new EngineResolver(EngineResolverOptions.FromEnvironment()).RemoveFromCache(kind, version);

    public bool WorksOffline => !EngineResolverOptions.FromEnvironment().AllowDownload;
}

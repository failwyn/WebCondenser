using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using WebCondenser.Engines;

namespace WebCondenser.Vsix;

// Asks before an engine version without a built-in hash is downloaded.
internal sealed class DownloadConsent
{
    private readonly IUserPrompt _prompt;
    private readonly HashSet<string> _declined = new HashSet<string>(StringComparer.Ordinal);

    public DownloadConsent(IUserPrompt prompt)
    {
        _prompt = prompt;
    }

    public async Task<bool> AskAsync(EngineDownloadRequest request, CancellationToken cancellationToken)
    {
        string key = EngineInfo.Of(request.Kind).DisplayName + " " + request.Version;
        lock (_declined)
        {
            // Asked once per session; a no is not asked again on every save.
            if (_declined.Contains(key))
            {
                return false;
            }
        }

        bool approved = await _prompt.ConfirmAsync(
            $"This project asks for {key}, a version WebCondenser has no built-in checksum for. Its npm registry signature is valid.\n\nDownload it from {request.Url.Host} and run it?",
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

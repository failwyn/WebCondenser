using System.Linq;
using Microsoft.Build.Framework;

namespace WebCondenser.Build;

// Deletes the files a build generates.
public sealed class CleanTask : CondenserTask
{
    protected override bool Run(string directory)
    {
        var result = ProjectProcessor.Clean(directory);
        foreach (var file in result.DeletedFiles)
        {
            Message(MessageImportance.Normal, "WebCondenser: deleted " + Relative(directory, file));
        }

        Report(result.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error));
        return result.Success;
    }
}

using System.Collections.Generic;
using System.Linq;

namespace WebCondenser;

public sealed class BundleResult
{
    private readonly List<Diagnostic> _diagnostics = new List<Diagnostic>();
    private readonly List<string> _written = new List<string>();
    private readonly List<string> _unchanged = new List<string>();

    internal BundleResult(Bundle bundle)
    {
        Bundle = bundle;
    }

    public Bundle Bundle { get; }

    public IReadOnlyList<Diagnostic> Diagnostics => _diagnostics;

    // Files that were created or whose content changed.
    public IReadOnlyList<string> WrittenFiles => _written;

    // Files that were regenerated with identical content and left alone.
    public IReadOnlyList<string> UnchangedFiles => _unchanged;

    // True when minification was skipped because the outputs are newer than every input.
    public bool UpToDate { get; internal set; }

    public bool Success => !_diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error);

    internal List<Diagnostic> DiagnosticList => _diagnostics;

    internal void Add(Diagnostic diagnostic) => _diagnostics.Add(diagnostic);

    internal void AddFile(string file, bool changed) => (changed ? _written : _unchanged).Add(file);
}

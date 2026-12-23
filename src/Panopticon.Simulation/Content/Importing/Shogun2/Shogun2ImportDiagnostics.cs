#nullable enable

using System.Collections.Generic;

namespace Panopticon.Content.Importing.Shogun2;

/// <summary>
/// Per-import diagnostics for the RMV2 importer: non-fatal warnings for skipped meshes and notes
/// for imported ones. <see cref="Clear"/> runs at the start of each import.
/// </summary>
internal sealed class Shogun2ImportDiagnostics
{
    private readonly List<string> _warnings = [];
    private readonly List<string> _notes = [];

    public IReadOnlyList<string> Warnings => _warnings;

    public IReadOnlyList<string> Notes => _notes;

    public void Warn(string message)
    {
        _warnings.Add(message);
    }

    public void Info(string message)
    {
        _notes.Add(message);
    }

    public void Clear()
    {
        _warnings.Clear();
        _notes.Clear();
    }
}

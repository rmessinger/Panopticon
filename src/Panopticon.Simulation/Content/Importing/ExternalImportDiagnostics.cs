#nullable enable

using System;
using System.Collections.Generic;

namespace Panopticon.Content.Importing;

/// <summary>
/// Classified outcome of one external import step (per the C14 outcome taxonomy:
/// parsed cleanly, parsed with bounded data ignored, recognised but not implemented,
/// or malformed).
/// </summary>
internal enum ExternalImportStatus
{
    Imported,
    ImportedWithDiagnostics,
    Unsupported,
    Failed,
}

/// <summary>
/// One classified diagnostics entry: what happened, why, and where.
/// </summary>
/// <param name="Status">Outcome classification.</param>
/// <param name="Reason">Stable reason code naming the condition (for example
/// <c>coverage_mismatch</c>).</param>
/// <param name="Path">Asset path the entry refers to.</param>
/// <param name="UnitKey">Owning unit key, when known.</param>
/// <param name="Slot">Slot identifier, when known.</param>
internal sealed record ExternalImportDiagnostic(
    ExternalImportStatus Status,
    string Reason,
    string Path,
    string? UnitKey = null,
    string? Slot = null);

/// <summary>
/// Family-neutral diagnostics sink: a bounded, ordered list of classified entries with
/// path and reason, usable by any external importer family.
/// </summary>
internal sealed class ExternalImportDiagnostics
{
    private readonly List<ExternalImportDiagnostic> _entries = [];

    public IReadOnlyList<ExternalImportDiagnostic> Entries => _entries;

    public void Add(ExternalImportDiagnostic diagnostic)
    {
        ArgumentNullException.ThrowIfNull(diagnostic);
        _entries.Add(diagnostic);
    }

    public void Add(
        ExternalImportStatus status,
        string reason,
        string path,
        string? unitKey = null,
        string? slot = null)
    {
        Add(new ExternalImportDiagnostic(status, reason, path, unitKey, slot));
    }
}

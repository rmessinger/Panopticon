using System.Collections.Generic;
using System.Linq;
using Panopticon.Content.Importing.Maps;

namespace Panopticon.Geospatial.Preview;

/// <summary>
/// Outcome of one payload-to-package conversion. On failure <see cref="Model"/>,
/// <see cref="PackageRoot"/>, and <see cref="Limitations"/> are null or empty and
/// <see cref="Diagnostics"/> holds the failure texts.
/// </summary>
public sealed record GeneratedMapPackageResult(
    bool Success,
    IReadOnlyList<string> Diagnostics,
    MapInterchange? Model,
    string? PackageRoot,
    int ChunkCount,
    IReadOnlyList<string> Limitations,
    IReadOnlyList<GeneratedMapPackageNotice>? Notices = null)
{
    /// <summary>
    /// The structural counterpart of <see cref="Diagnostics"/>, index-aligned with it:
    /// always populated when <see cref="Diagnostics"/> is non-empty (same count, where
    /// <see cref="Diagnostics"/>[i] is <c>Notices[i].Code + ": " + Notices[i].Message</c>)
    /// and empty when <see cref="Diagnostics"/> is empty. Each notice carries the source
    /// stable IDs its diagnostic concerns without recovering them from the text.
    /// </summary>
    public IReadOnlyList<GeneratedMapPackageNotice> Notices { get; } = Notices?.ToArray() ?? [];
}

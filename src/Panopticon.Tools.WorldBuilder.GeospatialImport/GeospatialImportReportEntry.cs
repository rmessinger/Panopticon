using System;
using System.Collections.Generic;
using System.Linq;

namespace Panopticon.Tools.WorldBuilder.GeospatialImport;

/// <summary>
/// One typed finding in an import report: an importer or payload-reader diagnostic, a
/// converter notice or conflict, a blocking stage diagnostic of a failed run, or a
/// temporary-cleanup finding, with the source stable IDs the producer attached
/// structurally and the retained vector positions resolved for them.
/// </summary>
public sealed record GeospatialImportReportEntry(
    GeospatialImportReportSource Source,
    GeospatialImportStage Stage,
    GeospatialImportSeverity Severity,
    string Code,
    string Message,
    string? SourcePath = null,
    IReadOnlyList<string>? StableIds = null,
    IReadOnlyList<GeospatialImportMapPosition>? Positions = null)
{
    public string Code { get; } = RequireNonEmpty(Code);

    public string Message { get; } = RequireNonEmpty(Message);

    /// <summary>Source stable IDs the producer attached structurally; empty when the diagnostic concerns no feature.</summary>
    public IReadOnlyList<string> StableIds { get; } = StableIds?.ToArray() ?? [];

    /// <summary>Retained vector positions resolved for <see cref="StableIds"/>, in that order; empty when none resolved.</summary>
    public IReadOnlyList<GeospatialImportMapPosition> Positions { get; } = Positions?.ToArray() ?? [];

    /// <summary>First resolved position's map X; null when no position resolved.</summary>
    public double? MapX => Positions.Count > 0 ? Positions[0].X : null;

    /// <summary>First resolved position's map Y; null when no position resolved.</summary>
    public double? MapY => Positions.Count > 0 ? Positions[0].Y : null;

    private static string RequireNonEmpty(string value)
    {
        ArgumentException.ThrowIfNullOrEmpty(value);
        return value;
    }
}

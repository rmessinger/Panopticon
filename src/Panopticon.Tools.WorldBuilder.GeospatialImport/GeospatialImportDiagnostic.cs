using System.Collections.Generic;

namespace Panopticon.Tools.WorldBuilder.GeospatialImport;

/// <summary>One typed, non-mutating diagnostic from a WorldBuilder geospatial import.</summary>
public sealed record GeospatialImportDiagnostic(
    GeospatialImportStage Stage,
    string Code,
    string Message,
    string? SourcePath = null,
    IReadOnlyList<string>? SourceStableIds = null)
{
    public string Code { get; } = RequireNonEmpty(Code);

    public string Message { get; } = RequireNonEmpty(Message);

    /// <summary>Source stable IDs the diagnostic concerns structurally; empty when it concerns no feature.</summary>
    public IReadOnlyList<string> SourceStableIds { get; } = SourceStableIds?.ToArray() ?? [];

    public override string ToString() => $"{Code}: {Message}";

    private static string RequireNonEmpty(string value)
    {
        ArgumentException.ThrowIfNullOrEmpty(value);
        return value;
    }
}

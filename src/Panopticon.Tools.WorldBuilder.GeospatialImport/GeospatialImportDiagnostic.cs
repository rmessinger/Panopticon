namespace Panopticon.Tools.WorldBuilder.GeospatialImport;

/// <summary>One typed, non-mutating diagnostic from a WorldBuilder geospatial import.</summary>
public sealed record GeospatialImportDiagnostic(GeospatialImportStage Stage, string Code, string Message, string? SourcePath = null)
{
    public string Code { get; } = RequireNonEmpty(Code);

    public string Message { get; } = RequireNonEmpty(Message);

    public override string ToString() => $"{Code}: {Message}";

    private static string RequireNonEmpty(string value)
    {
        ArgumentException.ThrowIfNullOrEmpty(value);
        return value;
    }
}

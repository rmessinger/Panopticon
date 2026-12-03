using System.Text.RegularExpressions;
using Panopticon.Geospatial.Preview;

namespace Panopticon.Tools.WorldBuilder.GeospatialImport;

/// <summary>
/// One typed finding in an import report: an importer or payload-reader diagnostic, a
/// converter notice or conflict, a blocking stage diagnostic of a failed run, or a
/// temporary-cleanup finding, optionally resolved to the retained vector feature its
/// message names.
/// </summary>
public sealed record GeospatialImportReportEntry(
    GeospatialImportReportSource Source,
    GeospatialImportStage Stage,
    GeospatialImportSeverity Severity,
    string Code,
    string Message,
    string? SourcePath = null,
    double? MapX = null,
    double? MapY = null)
{
    private static readonly HashSet<string> StableIdCodes = new(StringComparer.Ordinal)
    {
        GeneratedMapPackageDiagnosticCodes.StableIdDeduplicated,
        GeneratedMapPackageDiagnosticCodes.StableIdSourceConflict,
        GeneratedMapPackageDiagnosticCodes.VectorFeatureConflict,
        GeneratedMapPackageDiagnosticCodes.BuildingConflict,
        GeneratedMapPackageDiagnosticCodes.BridgeFeaturesSkipped,
        GeneratedMapPackageDiagnosticCodes.BridgeLineDegenerate,
        GeneratedMapPackageDiagnosticCodes.BridgeDuplicatesIgnored,
    };

    private static readonly Regex StableIdPattern = new("'([^']+)'", RegexOptions.Compiled);

    public string Code { get; } = RequireNonEmpty(Code);

    public string Message { get; } = RequireNonEmpty(Message);

    /// <summary>
    /// The stable ID quoted in the message when the code is one of the stable-ID-bearing
    /// converter codes; null for every other code and when the message quotes no ID.
    /// </summary>
    public string? StableId { get; } = StableIdOf(Code, Message);

    /// <summary>Map position of the retained vector feature named by StableId; null when unresolved.</summary>
    public double? MapX { get; } = MapX;

    /// <summary>Map position of the retained vector feature named by StableId; null when unresolved.</summary>
    public double? MapY { get; } = MapY;

    internal static string? StableIdOf(string code, string message)
    {
        if (!StableIdCodes.Contains(code))
        {
            return null;
        }

        var match = StableIdPattern.Match(message);

        return match.Success ? match.Groups[1].Value : null;
    }

    private static string RequireNonEmpty(string value)
    {
        ArgumentException.ThrowIfNullOrEmpty(value);
        return value;
    }
}

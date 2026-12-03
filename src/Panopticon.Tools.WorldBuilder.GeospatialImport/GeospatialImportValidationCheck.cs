using Panopticon.Geospatial.Payload.Models;

namespace Panopticon.Tools.WorldBuilder.GeospatialImport;

/// <summary>Display-shaped outcome of one payload validation check.</summary>
public sealed record GeospatialImportValidationCheck
{
    public GeospatialImportValidationCheck(
        string category,
        string name,
        string status,
        double? expected,
        double? actual,
        double? tolerance,
        string? units,
        string? message)
    {
        Category = category;
        Name = name;
        Status = status;
        Expected = expected;
        Actual = actual;
        Tolerance = tolerance;
        Units = units;
        Message = message;
    }

    public string Category { get; }

    public string Name { get; }

    /// <summary>The <c>PayloadValidationStatus</c> enum name of the payload check.</summary>
    public string Status { get; }

    public double? Expected { get; }

    public double? Actual { get; }

    public double? Tolerance { get; }

    public string? Units { get; }

    public string? Message { get; }

    public static GeospatialImportValidationCheck FromPayload(PayloadValidationCheck check) => new(
        check.Category,
        check.Name,
        check.Status.ToString(),
        check.Expected,
        check.Actual,
        check.Tolerance,
        check.Units,
        check.Message);
}

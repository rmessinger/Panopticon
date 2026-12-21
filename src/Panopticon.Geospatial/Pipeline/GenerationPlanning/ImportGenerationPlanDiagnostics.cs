using System;
using Panopticon.Geospatial;

namespace Panopticon.Geospatial.Pipeline.GenerationPlanning;

/// <summary>
/// Typed diagnostic codes of plan building, distinct from the codes the grid, generators,
/// and loaders add themselves. Every code is a recoverable error: planning stops and
/// returns null.
/// </summary>
internal static class ImportGenerationPlanDiagnostics
{
    public const string PaletteInvalidCode = "GEO-PLN-001";

    public const string SamplingOptionsInvalidCode = "GEO-PLN-002";

    public const string SlopeThresholdsInvalidCode = "GEO-PLN-003";

    public const string ProvenanceInvalidCode = "GEO-PLN-004";

    public const string PayloadGridInvalidCode = "GEO-PLN-005";

    /// <summary>Info per edge of the opt-in edge extension, in W, E, S, N order.</summary>
    public const string EdgeExtensionEdgeCode = "GEO-EXT-001";

    /// <summary>Info per building of the opt-in edge extension, in planner order.</summary>
    public const string EdgeExtensionBuildingCode = "GEO-EXT-002";

    public static void AddError(GeoDiagnosticBag diagnostics, string code, string message, Exception? detail = null)
    {
        diagnostics.Add(new GeoDiagnostic(code, GeoStage.Generate, GeoSeverity.Error, message, detail: detail));
    }

    public static void AddInfo(GeoDiagnosticBag diagnostics, string code, string message)
    {
        diagnostics.Add(new GeoDiagnostic(code, GeoStage.Generate, GeoSeverity.Info, message));
    }
}

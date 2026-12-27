#nullable enable

using System.Collections.Generic;
using System.Linq;
using Panopticon.Content.Importing.Units;
using Panopticon.Content.Importing.Units.Materialization;

namespace Panopticon.Content.Providers;

/// <summary>
/// One EE2 publication. Fields mirror a capture profile's content import; the caller maps its own
/// type onto this one so Simulation never references tooling.
/// </summary>
/// <param name="RowKeys">Exact tech-tree rows. When set, the full db/Units inventory is read and <paramref name="UnitTypes"/> and <paramref name="DdfPaths"/> are ignored.</param>
/// <param name="GameUnitsPerSourceDistance">Legacy game units (0.3048 m each) per EE2 tile, converted to meters once; 0 keeps source distances.</param>
/// <param name="GameUnitsPerSourceModelUnit">Plain ratio applied once to importer output (meters); output meters; null applies no scale.</param>
public sealed record Ee2PublishRequest(
    IReadOnlyList<string> UnitTypes,
    IReadOnlyList<string> RowKeys,
    IReadOnlyList<string> DdfPaths,
    int Epoch,
    string Region,
    IReadOnlyList<string> ExcludedMechanics,
    IReadOnlyDictionary<string, string> RpsDamageTypes,
    IReadOnlyDictionary<string, string> DamageEffects,
    IReadOnlyDictionary<string, string> ImpactEffectDamageTypes,
    double GameUnitsPerSourceDistance,
    double? GameUnitsPerSourceModelUnit);

/// <summary>Outcome of one EE2 publication. Diagnostics cover every stage that ran.</summary>
public sealed record Ee2PublishResult(
    IReadOnlyList<ImportDiagnostic> Diagnostics,
    IReadOnlyList<AppliedConversion> Conversions,
    PublishedUnitContent? Published)
{
    public bool Succeeded => Published is not null && !Diagnostics.Any(diagnostic => diagnostic.IsError);
}

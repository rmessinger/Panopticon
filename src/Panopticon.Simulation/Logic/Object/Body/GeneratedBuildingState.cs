#nullable enable

namespace Panopticon.Logic.Object;

/// <summary>
/// Overall structural state of a generated building. Standing: no element has failed. Partial: at least one element
/// has failed and not every section has collapsed. Destroyed: every section has collapsed.
/// </summary>
public enum GeneratedBuildingState
{
    Standing,
    Partial,
    Destroyed,
}

/// <summary>State of one structural section of a generated building.</summary>
public enum GeneratedSectionState
{
    Standing,
    Collapsed,
}

/// <summary>
/// Damage level of a standing structural section, derived from its load-bearing strength. Intact: at or above the intact
/// ratio. Weakened: below it, or any load-bearing element failed. NearFailure: below the weakened ratio. A collapsed section
/// reports NearFailure.
/// </summary>
public enum GeneratedSectionDamageLevel
{
    Intact,
    Weakened,
    NearFailure,
}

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

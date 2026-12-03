namespace Panopticon.Tools.WorldBuilder.GeospatialImport;

/// <summary>A stage start, or the single terminal notification published after the temporary root was removed.</summary>
public enum GeospatialImportProgressKind
{
    StageStarted,

    Completed,

    Cancelled,
}

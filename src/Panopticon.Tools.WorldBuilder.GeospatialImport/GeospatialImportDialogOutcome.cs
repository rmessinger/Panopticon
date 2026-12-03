namespace Panopticon.Tools.WorldBuilder.GeospatialImport;

/// <summary>
/// How the import dialog ended. <see cref="Closed"/> covers closing the dialog before an
/// outcome (options Cancel, or the window closed directly).
/// </summary>
public enum GeospatialImportDialogOutcome
{
    Closed,

    Accepted,

    Discarded,

    Cancelled,

    Failed,
}

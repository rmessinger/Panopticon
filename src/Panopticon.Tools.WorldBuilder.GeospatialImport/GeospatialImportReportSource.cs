namespace Panopticon.Tools.WorldBuilder.GeospatialImport;

/// <summary>
/// Which pipeline leg produced a report finding: the importer and payload reader
/// (Source), the converter (Conversion), the blocking stage diagnostics of a failed run
/// (Blocking), or the temporary-cleanup findings (Cleanup).
/// </summary>
public enum GeospatialImportReportSource
{
    Source,

    Conversion,

    Blocking,

    Cleanup,
}

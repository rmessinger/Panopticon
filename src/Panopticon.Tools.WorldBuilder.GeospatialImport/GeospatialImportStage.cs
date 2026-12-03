namespace Panopticon.Tools.WorldBuilder.GeospatialImport;

/// <summary>Pipeline stage that produced a diagnostic.</summary>
public enum GeospatialImportStage
{
    Manifest,

    Import,

    Conversion,

    PackageOpen,

    Cleanup,
}

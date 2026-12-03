namespace Panopticon.Tools.WorldBuilder.GeospatialImport;

/// <summary>The stages reported by the import; the first three are the importer's stages.</summary>
public enum GeospatialImportProgressStage
{
    ReadSources,

    GenerateChunks,

    WritePayload,

    Convert,

    OpenPackage,
}

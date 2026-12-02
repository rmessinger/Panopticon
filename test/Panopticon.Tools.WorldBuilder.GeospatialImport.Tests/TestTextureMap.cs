using Panopticon.Geospatial;
using Panopticon.Geospatial.Preview;

namespace Panopticon.Tests.Tools.WorldBuilder.GeospatialImport;

/// <summary>Shared import texture map: both fixture palette entries resolve, so conversion succeeds.</summary>
internal static class TestTextureMap
{
    public static PreviewTextureMap Default { get; } = PreviewTextureMap.FromJson(
        """{"grass":"GrassType1","paved":"AsphaltType1"}""",
        new FixedTerrainTextureCatalog(["GrassType1", "AsphaltType1"]),
        new GeoDiagnosticBag())!;

    private sealed class FixedTerrainTextureCatalog(string[] names) : ITerrainTextureCatalog
    {
        public IReadOnlyCollection<string> TerrainTextureNames => names;
    }
}

using System;

namespace Panopticon.Terrain.Decals;

public sealed record TerrainDecalTemplate(string TextureName, int CellsPerRow, float CellSpacing)
{
    private const string GeneratedPrefix = "engine:";

    public static readonly TerrainDecalTemplate Scorch = new("EXScorch01.tga", 3, 1.5f);
    public static readonly TerrainDecalTemplate CraterDirt = new(GeneratedPrefix + "crater-dirt", 2, 1f);

    /// <summary>True for templates whose texture the engine generates instead of loading from the game archives.</summary>
    public bool IsGenerated => TextureName.StartsWith(GeneratedPrefix, StringComparison.Ordinal);
}

#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using Panopticon.Content.Importing.Maps;

namespace Panopticon.Content.Importing.MapSources.Package;

/// <summary>Strict-JSON section of a building structure. MaskCells holds [latticeX, latticeY] pairs.</summary>
public sealed record MapPackageBuildingSection(
    string Id,
    string Kind,
    int CellX,
    int CellY,
    int Storey,
    IReadOnlyList<MapPackageBuildingMeshRange> MeshRanges,
    IReadOnlyList<int[]> MaskCells)
{
    public static MapPackageBuildingSection FromModel(BuildingSection section) =>
        new(
            section.Id,
            section.Kind.ToString(),
            section.CellX,
            section.CellY,
            section.Storey,
            section.MeshRanges.Select(MapPackageBuildingMeshRange.FromModel).ToArray(),
            section.MaskCells.Select(cell => new[] { cell.X, cell.Y }).ToArray());

    public BuildingSection ToModel()
    {
        var maskCells = new List<BuildingLatticeCell>(MaskCells.Count);
        foreach (var pair in MaskCells)
        {
            if (pair is null || pair.Length != 2)
            {
                throw new FormatException($"Building section '{Id}' mask cell is not a [x, y] pair.");
            }

            maskCells.Add(new BuildingLatticeCell(pair[0], pair[1]));
        }

        return new BuildingSection(
            Id,
            MapPackageBuildingStructure.ParseEnum<BuildingSectionKind>(Kind, "kind"),
            CellX,
            CellY,
            Storey,
            MeshRanges.Select(range => range.ToModel()).ToArray(),
            maskCells);
    }
}

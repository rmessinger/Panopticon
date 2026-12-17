#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Panopticon.Content.Importing.Maps;

namespace Panopticon.Content.Importing.MapSources.Package;

public sealed record MapPackageGeneratedBuilding(
    string SourceId,
    string FeatureId,
    SortedDictionary<string, string> Attributes,
    double HeightMeters,
    string HeightSource,
    double HeightGameUnits,
    string RoofRule,
    string? RoofFallbackReason,
    int MaterialVariant,
    string SeatMethod,
    double SupportMinZ,
    double SupportMaxZ,
    double SinkGameUnits,
    double BaseZ,
    double EaveZ,
    IReadOnlyList<MapPackageBuildingPart> Parts,
    int[]? ClaimedCells = null)
{
    public static MapPackageGeneratedBuilding FromModel(GeneratedBuilding building)
    {
        var attributes = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in building.Attributes)
        {
            attributes.Add(pair.Key, pair.Value);
        }

        return new MapPackageGeneratedBuilding(
            building.SourceId,
            building.FeatureId,
            attributes,
            building.HeightMeters,
            building.HeightSource,
            building.HeightGameUnits,
            building.RoofRule,
            building.RoofFallbackReason,
            building.MaterialVariant,
            building.SeatMethod,
            building.SupportMinZ,
            building.SupportMaxZ,
            building.SinkGameUnits,
            building.BaseZ,
            building.EaveZ,
            building.Parts.Select(MapPackageBuildingPart.FromModel).ToArray(),
            ClaimedCellsToFlat(building.ClaimedCells));
    }

    // Claimed cells are stored as flat (x, y) pairs in the building's record.
    private static int[]? ClaimedCellsToFlat(IReadOnlyList<BuildingLatticeCell>? cells)
    {
        if (cells is null)
        {
            return null;
        }

        var flat = new int[cells.Count * 2];
        for (var i = 0; i < cells.Count; i++)
        {
            flat[2 * i] = cells[i].X;
            flat[(2 * i) + 1] = cells[i].Y;
        }

        return flat;
    }

    /// <summary>Builds the model record; the structure comes from the sidecar and is null for versions 1 and 2.</summary>
    public GeneratedBuilding ToModel(BuildingStructure? structure = null)
    {
        var attributes = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in Attributes)
        {
            attributes.Add(pair.Key, pair.Value);
        }

        return new GeneratedBuilding(
            SourceId,
            FeatureId,
            attributes,
            HeightMeters,
            HeightSource,
            HeightGameUnits,
            RoofRule,
            RoofFallbackReason,
            MaterialVariant,
            SeatMethod,
            SupportMinZ,
            SupportMaxZ,
            SinkGameUnits,
            BaseZ,
            EaveZ,
            Parts.Select(part => part.ToModel()).ToArray(),
            structure,
            ClaimedCells is null ? null : FlatToClaimedCells(ClaimedCells));
    }

    private static BuildingLatticeCell[] FlatToClaimedCells(int[] flat)
    {
        if (flat.Length % 2 != 0)
        {
            throw new InvalidDataException("A building's claimed cells must be (x, y) pairs.");
        }

        var cells = new BuildingLatticeCell[flat.Length / 2];
        for (var i = 0; i < cells.Length; i++)
        {
            cells[i] = new BuildingLatticeCell(flat[2 * i], flat[(2 * i) + 1]);
        }

        return cells;
    }
}

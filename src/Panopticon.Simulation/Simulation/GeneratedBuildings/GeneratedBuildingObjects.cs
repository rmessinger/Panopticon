#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Panopticon.Content.Importing.Maps;
using Panopticon.Content.Importing.Units.Materialization;
using Panopticon.Logic.Object;
using Panopticon.Simulation.GeneratedBuildings.Integrity;

namespace Panopticon.Simulation.GeneratedBuildings;

/// <summary>Creates one game object per generated building at map load.</summary>
internal static class GeneratedBuildingObjects
{
    /// <summary>Stable identity of a building: its source and feature identifiers.</summary>
    public static string IdentityOf(GeneratedBuilding building) => $"{building.SourceId}/{building.FeatureId}";

    /// <summary>
    /// Fits each building's box in runtime meters. Package footprints and base height are legacy game units,
    /// converted here with the factor RuntimeBridge applies to the building mesh. The box top is the highest
    /// rendered vertex of the building (a gabled roof rises above its eave), or the eave when it has no mesh ranges.
    /// </summary>
    public static void Materialize(Panopticon.Game game, BuildingLayerSet layer)
    {
        ArgumentNullException.ThrowIfNull(game);
        ArgumentNullException.ThrowIfNull(layer);

        var definition = GeneratedBuildingObjectDefinition.Register(game.AssetStore.ObjectDefinitions);
        var owner = game.PlayerManager.GetCivilianPlayer();
        var metersPerGameUnit = UnitConversionPolicy.GeneralsFeetToMeters;
        var integrity = game.GameLogic.GeneratedBuildingIntegrity;
        integrity.Clear();

        foreach (var building in layer.Buildings)
        {
            var identity = IdentityOf(building);
            var eaveZ = building.EaveZ * metersPerGameUnit;
            var renderedMaxZ = RenderedMaxGameZ(building, layer.MeshChunks);
            var topZ = Math.Max(eaveZ, renderedMaxZ is null ? eaveZ : renderedMaxZ.Value * metersPerGameUnit);
            var footprints = building.Parts.Select(part => ToMeters(part.Footprint, metersPerGameUnit)).ToArray();
            var box = GeneratedBuildingBoxFit.Fit(
                identity,
                footprints,
                building.BaseZ * metersPerGameUnit,
                topZ);
            var footprintArea = footprints.Sum(GeneratedBuildingGarrisonPolicy.FootprintArea);

            // Buildings without a structure stay indestructible (WP1098 behaviour), so they are not registered.
            if (building.Structure is not null)
            {
                integrity.Register(identity, new RegisteredBuildingStructure(building.Structure, building.BaseZ * metersPerGameUnit, metersPerGameUnit));
            }

            var gameObject = game.GameLogic.CreateObject(definition, owner);
            var body = gameObject.BodyModule as GeneratedBuildingBody
                ?? throw new InvalidOperationException($"Generated building object '{identity}' lacks its body module.");
            body.SourceId = identity;

            var garrison = gameObject.FindBehavior<GeneratedBuildingGarrisonContain>()
                ?? throw new InvalidOperationException($"Generated building object '{identity}' lacks its garrison module.");
            garrison.SetCapacity(GeneratedBuildingGarrisonPolicy.Capacity(footprintArea, building.HeightMeters));

            var shape = gameObject.Geometry.Shapes[0];
            shape.Type = GeometryType.Box;
            shape.MajorRadius = box.HalfLength;
            shape.MinorRadius = box.HalfWidth;
            shape.Height = box.Height;

            gameObject.UpdateTransform(
                new Vector3(box.CenterX, box.CenterY, box.BaseZ),
                Quaternion.CreateFromAxisAngle(Vector3.UnitZ, box.Yaw));
            gameObject.RebuildColliders();
        }
    }

    // Mesh vertices are legacy game units in the layer; the caller converts the returned height.
    private static double? RenderedMaxGameZ(GeneratedBuilding building, IReadOnlyList<BuildingMeshChunk> meshChunks)
    {
        double? maxZ = null;
        foreach (var part in building.Parts)
        {
            if (part.MeshRanges is null)
            {
                continue;
            }

            var chunk = meshChunks.FirstOrDefault(c => c.ChunkX == part.ChunkX && c.ChunkY == part.ChunkY);
            if (chunk is null)
            {
                continue;
            }

            foreach (var range in part.MeshRanges)
            {
                var segment = chunk.Segments[range.SegmentIndex];
                for (var i = range.FirstIndex; i < range.FirstIndex + range.IndexCount; i++)
                {
                    var z = segment.Vertices[(int)segment.Indices[i]].Z;
                    maxZ = maxZ is null ? z : Math.Max(maxZ.Value, z);
                }
            }
        }

        return maxZ;
    }

    private static VectorGeometry ToMeters(VectorGeometry geometry, double metersPerGameUnit)
    {
        switch (geometry)
        {
            case VectorPolygonGeometry polygon:
                return new VectorPolygonGeometry(
                    RingToMeters(polygon.OuterRing, metersPerGameUnit),
                    polygon.InnerRings.Select(ring => RingToMeters(ring, metersPerGameUnit)).ToArray());

            case VectorMultiGeometry multi:
                return new VectorMultiGeometry(multi.Geometries.Select(child => ToMeters(child, metersPerGameUnit)).ToArray());

            default:
                throw new InvalidDataException($"Unsupported building footprint geometry '{geometry.GetType().Name}'.");
        }
    }

    private static VectorRing RingToMeters(VectorRing ring, double metersPerGameUnit) =>
        new(ring.Positions.Select(p => p with { X = p.X * metersPerGameUnit, Y = p.Y * metersPerGameUnit }).ToArray());
}

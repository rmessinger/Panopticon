#nullable enable

using System;
using System.Linq;
using System.Numerics;
using Panopticon.Content.Importing.Maps;
using Panopticon.Logic.Object;

namespace Panopticon.Simulation.GeneratedBuildings;

/// <summary>Creates one game object per generated building at map load.</summary>
internal static class GeneratedBuildingObjects
{
    /// <summary>Stable identity of a building: its source and feature identifiers.</summary>
    public static string IdentityOf(GeneratedBuilding building) => $"{building.SourceId}/{building.FeatureId}";

    public static void Materialize(Panopticon.Game game, BuildingLayerSet layer)
    {
        ArgumentNullException.ThrowIfNull(game);
        ArgumentNullException.ThrowIfNull(layer);

        var definition = GeneratedBuildingObjectDefinition.Register(game.AssetStore.ObjectDefinitions);
        var owner = game.PlayerManager.GetCivilianPlayer();

        foreach (var building in layer.Buildings)
        {
            var identity = IdentityOf(building);
            var box = GeneratedBuildingBoxFit.Fit(identity, building.Parts.Select(part => part.Footprint), building.BaseZ, building.EaveZ);

            var gameObject = game.GameLogic.CreateObject(definition, owner);
            var body = gameObject.BodyModule as GeneratedBuildingBody
                ?? throw new InvalidOperationException($"Generated building object '{identity}' lacks its body module.");
            body.SourceId = identity;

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
}

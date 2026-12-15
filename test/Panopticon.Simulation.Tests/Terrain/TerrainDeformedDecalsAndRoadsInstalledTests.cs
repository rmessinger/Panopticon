#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Numerics;
using Panopticon.Logic;
using Panopticon.Mathematics;
using Panopticon.Network;
using Panopticon.Terrain;
using Panopticon.Terrain.Roads;
using Panopticon.Tests.Data;
using Xunit;
using Xunit.Abstractions;

namespace Panopticon.Tests.Terrain;

[Collection("SerialGameTests")]
public sealed class TerrainDeformedDecalsAndRoadsInstalledTests
{
    private const int CraterRadiusCells = 4;

    private readonly ITestOutputHelper _output;

    public TerrainDeformedDecalsAndRoadsInstalledTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [GameFact(SageGame.CncGenerals)]
    public void ShadowDecal_RebuildsOnNextUpdateOnlyWhenACraterTouchesIt()
    {
        RunOnAlpineAssault(game =>
        {
            var terrain = game.Scene3D.Terrain;
            var settings = game.EffectiveGraphicsSettings.WithShadowDecals(true);
            var heightMap = terrain.HeightMap;

            var inside = heightMap.GetPosition(40, 40);
            var insideCentre = new Vector2(inside.X, inside.Y);
            var halfExtents = new Vector2(3f * HeightMap.HorizontalScale, 3f * HeightMap.HorizontalScale);
            terrain.RegisterShadowDecal(1, "shadow", insideCentre, halfExtents);

            terrain.Update(game.Scene3D.Waters, default, settings);
            var built = terrain.ShadowDecalMeshBuildCount;

            // Heights are unchanged: the next update builds nothing.
            terrain.Update(game.Scene3D.Waters, default, settings);
            Assert.Equal(built, terrain.ShadowDecalMeshBuildCount);

            game.TerrainLogic.ApplyDeformation(Crater(heightMap, 40, 40));
            Assert.Equal(built, terrain.ShadowDecalMeshBuildCount);

            terrain.Update(game.Scene3D.Waters, default, settings);
            Assert.Equal(built + 1, terrain.ShadowDecalMeshBuildCount);

            // A crater well outside the decal footprint does not rebuild it.
            game.TerrainLogic.ApplyDeformation(Crater(heightMap, 120, 120));
            terrain.Update(game.Scene3D.Waters, default, settings);
            Assert.Equal(built + 1, terrain.ShadowDecalMeshBuildCount);
        });
    }

    [GameFact(SageGame.CncGenerals)]
    public void Road_IntersectingCraterIsRebuiltAndLowered_OtherRoadsKeepTheirMesh()
    {
        RunOnAlpineAssault(game =>
        {
            var terrain = game.Scene3D.Terrain;
            var roads = game.Scene3D.Roads.ToArray();
            Assert.True(roads.Length >= 2, $"Expected at least two roads, got {roads.Length}.");

            var source = roads.First(road => road.Positions.Count > 0);
            var anchor = source.Positions[source.Positions.Count / 2];
            var anchorLattice = terrain.HeightMap.GetTilePosition(new Vector3(anchor.X, anchor.Y, 0f))!.Value;

            var changed = new List<Rectangle>();
            void Capture(Rectangle bounds) => changed.Add(bounds);
            game.TerrainLogic.HeightsChanged += Capture;
            game.TerrainLogic.ApplyDeformation(Crater(terrain.HeightMap, anchorLattice.X, anchorLattice.Y));
            game.TerrainLogic.HeightsChanged -= Capture;

            var bounds = Assert.Single(changed);
            var worldBounds = WorldBounds(terrain.HeightMap, bounds);
            var heightBefore = source.Positions.ToArray();

            var countsBefore = roads.Select(road => road.MeshBuildCount).ToArray();

            // Roads are rebuilt from the Update drain, not during the logic tick.
            Assert.Equal(countsBefore, roads.Select(road => road.MeshBuildCount).ToArray());

            terrain.Update(game.Scene3D.Waters, default, game.EffectiveGraphicsSettings);

            for (var i = 0; i < roads.Length; i++)
            {
                var intersects = roads[i].Intersects(new[] { worldBounds });
                var rebuilt = roads[i].MeshBuildCount > countsBefore[i];
                Assert.Equal(intersects, rebuilt);
            }

            Assert.True(roads.Any(road => road.Intersects(new[] { worldBounds })), "No road intersects the crater.");
            Assert.True(roads.Any(road => !road.Intersects(new[] { worldBounds })), "Every road intersects the crater; the outside-road check is vacuous.");

            // Vertex counts can change with the heights, so vertices are compared by region, not by index.
            var insideBefore = heightBefore.Where(position => Inside(position, worldBounds)).ToArray();
            var insideAfter = source.Positions.Where(position => Inside(position, worldBounds)).ToArray();
            Assert.NotEmpty(insideBefore);
            Assert.NotEmpty(insideAfter);
            Assert.True(
                insideAfter.Min(position => position.Z) < insideBefore.Min(position => position.Z) - 0.01f,
                "Road vertices inside the crater were not lowered.");
        });
    }

    [GameFact(SageGame.CncGenerals)]
    public void RoadRebuild_IsMeasured()
    {
        RunOnAlpineAssault(game =>
        {
            var road = game.Scene3D.Roads.First(item => item.Positions.Count > 0);
            var samples = new List<double>();

            for (var i = 0; i < 5; i++)
            {
                var stopwatch = Stopwatch.StartNew();
                road.Rebuild();
                stopwatch.Stop();
                samples.Add(stopwatch.Elapsed.TotalMilliseconds);
            }

            _output.WriteLine($"Road rebuild ({road.Positions.Count} vertices): mean {samples.Average():F3} ms, max {samples.Max():F3} ms over {samples.Count} rebuilds.");
            Assert.NotEmpty(samples);
        });
    }

    private static void RunOnAlpineAssault(Action<Game> body)
    {
        Platform.Start();
        try
        {
            using var game = new Game(InstalledFilesTestData.GetInstallation(SageGame.CncGenerals), null,
                new Configuration { NoAudio = true, SkipStartingBuildings = true }, null);
            game.StartSkirmishOrMultiPlayerGame("maps/alpine assault/alpine assault.map", new EchoConnection(),
                [new PlayerSetting(0, "FactionAmerica", new ColorRgb(255, 0, 0), 0, PlayerOwner.EasyAi, "USA")], 1, false);
            body(game);
        }
        finally
        {
            Platform.Stop();
        }
    }

    private static TerrainDeformationStamp Crater(HeightMap heightMap, int latticeX, int latticeY)
    {
        var position = heightMap.GetPosition(latticeX, latticeY);
        return new TerrainDeformationStamp(new Vector2(position.X, position.Y), CraterRadiusCells * HeightMap.HorizontalScale, 1.5f);
    }

    private static bool Inside(Vector3 position, RectangleF bounds) =>
        position.X >= bounds.Left && position.X < bounds.Right && position.Y >= bounds.Top && position.Y < bounds.Bottom;

    private static RectangleF WorldBounds(HeightMap heightMap, Rectangle latticeBounds)
    {
        var scale = HeightMap.HorizontalScale;
        var border = heightMap.BorderWidth;
        return new RectangleF(
            (latticeBounds.X - border) * scale,
            (latticeBounds.Y - border) * scale,
            latticeBounds.Width * scale,
            latticeBounds.Height * scale);
    }
}

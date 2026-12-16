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
using Panopticon.Tests.Data;
using Xunit;
using Xunit.Abstractions;

namespace Panopticon.Tests.Terrain;

[Collection("SerialGameTests")]
public sealed class TerrainDirtyRegionInstalledTests
{
    private const int MaxRebuildsPerUpdate = 8;

    private readonly ITestOutputHelper _output;

    public TerrainDirtyRegionInstalledTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [GameFact(SageGame.CncGenerals)]
    public void Crater_RebuildsTheIntersectingPatchesWithinBudget()
    {
        RunOnAlpineAssault(game =>
        {
            var terrain = game.Scene3D.Terrain;
            var changed = new List<Rectangle>();
            void Capture(Rectangle bounds) => changed.Add(bounds);
            game.TerrainLogic.HeightsChanged += Capture;
            game.TerrainLogic.ApplyDeformation(Crater(terrain.HeightMap, 40, 40));
            game.TerrainLogic.HeightsChanged -= Capture;

            var bounds = Assert.Single(changed);
            var expected = IndicesIntersecting(terrain, bounds);
            Assert.Equal(9, expected.Length);

            var rebuiltPerUpdate = new List<int>();
            var pending = new HashSet<int>(expected);
            var rebuildsBefore = terrain.PatchRebuildCount;

            for (var update = 0; update < 3 && terrain.DirtyRegionCount > 0; update++)
            {
                var before = terrain.Patches.ToArray();

                terrain.Update(game.Scene3D.Waters, default, game.EffectiveGraphicsSettings);

                var rebuilt = ChangedIndices(terrain, before);
                rebuiltPerUpdate.Add(rebuilt.Length);
                Assert.True(rebuilt.Length <= MaxRebuildsPerUpdate, $"Rebuilt {rebuilt.Length} patches in one update.");
                Assert.All(rebuilt, index => Assert.Contains(index, pending));
                pending.ExceptWith(rebuilt);
            }

            Assert.Equal(0, terrain.DirtyRegionCount);
            Assert.Empty(pending);
            Assert.Equal(expected.Length, rebuiltPerUpdate.Sum());
            Assert.Equal(expected.Length, terrain.PatchRebuildCount - rebuildsBefore);
            _output.WriteLine($"Crater patch rebuilds per update: {string.Join(", ", rebuiltPerUpdate)}.");
        });
    }

    [GameFact(SageGame.CncGenerals)]
    public void HeightChange_CreatesNoVertexBuffersInsideLogicTick()
    {
        RunOnAlpineAssault(game =>
        {
            var terrain = game.Scene3D.Terrain;
            var rebuildsBefore = terrain.PatchRebuildCount;

            game.TerrainLogic.ApplyDeformation(Crater(terrain.HeightMap, 60, 60));

            Assert.Equal(rebuildsBefore, terrain.PatchRebuildCount);
            Assert.True(terrain.DirtyRegionCount > 0);

            terrain.Update(game.Scene3D.Waters, default, game.EffectiveGraphicsSettings);

            Assert.True(terrain.PatchRebuildCount > rebuildsBefore);
            Assert.Equal(0, terrain.DirtyRegionCount);
        });
    }

    [GameFact(SageGame.CncGenerals)]
    public void TwentyPatchChange_RebuildsAtMostEightPerUpdateNearestFirstAndCompletesInThree()
    {
        RunOnAlpineAssault(game =>
        {
            var terrain = game.Scene3D.Terrain;

            // Vertices 20..79 x 20..83 overlap patch columns 1..4 and rows 1..5: 20 patches.
            var bounds = new Rectangle(20, 20, 60, 64);
            terrain.OnHeightsChanged(bounds);

            var expected = IndicesIntersecting(terrain, bounds);
            Assert.Equal(20, expected.Length);

            var border = terrain.HeightMap.BorderWidth;
            var rebuiltPerUpdate = new List<int>();
            var pending = new HashSet<int>(expected);

            for (var update = 0; update < 3; update++)
            {
                var before = terrain.Patches.ToArray();

                terrain.Update(game.Scene3D.Waters, default, game.EffectiveGraphicsSettings);

                var rebuilt = ChangedIndices(terrain, before);
                rebuiltPerUpdate.Add(rebuilt.Length);
                Assert.All(rebuilt, index => Assert.Contains(index, pending));

                // Camera is absent, so distance is measured from the world origin; ties allow equal distances.
                var farthestRebuilt = rebuilt.Length == 0 ? 0f : rebuilt.Max(index => DistanceFromOrigin(terrain.Patches[index], border, terrain.HeightMap));
                var untouched = pending.Except(rebuilt).ToArray();
                Assert.All(untouched, index => Assert.True(DistanceFromOrigin(before[index], border, terrain.HeightMap) >= farthestRebuilt - 1e-3f));

                pending.ExceptWith(rebuilt);
            }

            Assert.Equal(new[] { 8, 8, 4 }, rebuiltPerUpdate);
            Assert.Empty(pending);
            Assert.Equal(0, terrain.DirtyRegionCount);
        });
    }

    [GameFact(SageGame.CncGenerals)]
    public void RebuiltPatch_PicksTheLoweredSurface()
    {
        RunOnAlpineAssault(game =>
        {
            var terrain = game.Scene3D.Terrain;
            var heightMap = terrain.HeightMap;
            var position = heightMap.GetPosition(40, 40);
            var before = heightMap.GetHeight(40, 40);

            game.TerrainLogic.ApplyDeformation(Crater(heightMap, 40, 40));
            terrain.Update(game.Scene3D.Waters, default, game.EffectiveGraphicsSettings);

            var after = heightMap.GetHeight(40, 40);
            Assert.True(after < before, $"Crater did not lower the vertex ({before} -> {after}).");

            var hit = terrain.Intersect(new Ray(new Vector3(position.X, position.Y, before + 500f), -Vector3.UnitZ));

            Assert.NotNull(hit);
            Assert.InRange(hit.Value.Z, after - 0.01f, after + 0.01f);
        });
    }

    [GameFact(SageGame.CncGenerals)]
    public void HeadlessAccumulation_StaysBoundedByPatchCount()
    {
        RunOnAlpineAssault(game =>
        {
            var terrain = game.Scene3D.Terrain;
            var patchCount = terrain.Patches.Count;

            for (var i = 0; i < 300; i++)
            {
                var x = 8 + (i * 7 % 150);
                var y = 8 + (i * 11 % 150);
                game.TerrainLogic.ApplyDeformation(Crater(terrain.HeightMap, x, y));
            }

            Assert.True(terrain.DirtyRegionCount > 0);
            Assert.True(terrain.DirtyRegionCount <= patchCount, $"{terrain.DirtyRegionCount} entries for {patchCount} patches.");
        });
    }

    [GameFact(SageGame.CncGenerals)]
    public void SinglePatchBuildAndUpload_IsMeasured()
    {
        RunOnAlpineAssault(game =>
        {
            var terrain = game.Scene3D.Terrain;
            var perPatchMs = new List<double>();

            for (var i = 0; i < 12; i++)
            {
                var x = 20 + (i * 16);
                var y = 20 + (i * 16 % 96);
                game.TerrainLogic.ApplyDeformation(Crater(terrain.HeightMap, x, y));

                var rebuildsBefore = terrain.PatchRebuildCount;
                var stopwatch = Stopwatch.StartNew();
                terrain.FlushDirtyRegions();
                stopwatch.Stop();

                var rebuilt = terrain.PatchRebuildCount - rebuildsBefore;
                if (rebuilt > 0)
                {
                    perPatchMs.Add(stopwatch.Elapsed.TotalMilliseconds / rebuilt);
                }
            }

            Assert.NotEmpty(perPatchMs);
            _output.WriteLine($"Single patch build+upload over {perPatchMs.Count} samples: mean {perPatchMs.Average():F3} ms, max {perPatchMs.Max():F3} ms.");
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
        return new TerrainDeformationStamp(new Vector2(position.X, position.Y), 4 * HeightMap.HorizontalScale, 1.5f);
    }

    private static int[] IndicesIntersecting(Panopticon.Terrain.Terrain terrain, Rectangle changed)
    {
        return Enumerable.Range(0, terrain.Patches.Count)
            .Where(index => Intersects(terrain.Patches[index].Bounds, changed))
            .ToArray();
    }

    private static int[] ChangedIndices(Panopticon.Terrain.Terrain terrain, IReadOnlyList<TerrainPatch> before)
    {
        return Enumerable.Range(0, before.Count)
            .Where(index => !ReferenceEquals(before[index], terrain.Patches[index]))
            .ToArray();
    }

    private static bool Intersects(Rectangle patch, Rectangle changed) =>
        patch.X < changed.Right && changed.X < patch.Right && patch.Y < changed.Bottom && changed.Y < patch.Bottom;

    private static float DistanceFromOrigin(TerrainPatch patch, int border, HeightMap heightMap)
    {
        var centre = new Vector2(patch.Bounds.X + (patch.Bounds.Width / 2) - border, patch.Bounds.Y + (patch.Bounds.Height / 2) - border) * HeightMap.HorizontalScale;
        return centre.LengthSquared();
    }
}

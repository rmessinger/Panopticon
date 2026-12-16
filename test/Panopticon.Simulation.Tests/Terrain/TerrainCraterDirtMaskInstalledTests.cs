using System;
using System.Linq;
using System.Numerics;
using Panopticon.FX;
using Panopticon.Logic;
using Panopticon.Mathematics;
using Panopticon.Network;
using Panopticon.Terrain;
using Panopticon.Terrain.Decals;
using Panopticon.Tests.Data;
using Xunit;

namespace Panopticon.Tests.Terrain;

[Collection("SerialGameTests")]
public sealed class TerrainCraterDirtMaskInstalledTests
{
    private const int CraterRadiusCells = 4;

    [GameFact(SageGame.CncGenerals)]
    public void Crater_ExposesDirtOverTheDiscAndEjecta_AndAddsNoDecal()
    {
        RunOnAlpineAssault(game =>
        {
            var terrain = game.Scene3D.Terrain;
            var heightMap = terrain.HeightMap;
            terrain.Decals.Clear();
            var version = terrain.Decals.Version;

            var events = 0;
            Rectangle last = default;
            void OnExposureChanged(Rectangle bounds)
            {
                events++;
                last = bounds;
            }

            game.TerrainLogic.ExposureChanged += OnExposureChanged;
            try
            {
                var stamp = Crater(heightMap, 40, 40);
                game.TerrainLogic.ApplyDeformation(stamp);

                var layer = game.TerrainLogic.Deformation;
                var dirtRadius = stamp.Radius * 1.2f;

                // Lattice (40, 40) sits on the boundary between texels 159 and 160; the texel holding the crater centre is (160, 160).
                Assert.Equal(255, layer.GetExposure(160, 160));

                for (var direction = 0; direction < 8; direction++)
                {
                    var angle = direction * MathF.PI / 4f;
                    var innerX = stamp.Center.X + (0.6f * dirtRadius * MathF.Cos(angle));
                    var innerY = stamp.Center.Y + (0.6f * dirtRadius * MathF.Sin(angle));

                    // Beyond the 2.5R ejecta ring and its interpolation tail the exposure is exactly 0.
                    var outerX = stamp.Center.X + (2.6f * dirtRadius * MathF.Cos(angle));
                    var outerY = stamp.Center.Y + (2.6f * dirtRadius * MathF.Sin(angle));
                    var innerTexelX = ExposureTexel(innerX, heightMap);
                    var innerTexelY = ExposureTexel(innerY, heightMap);
                    var outerTexelX = ExposureTexel(outerX, heightMap);
                    var outerTexelY = ExposureTexel(outerY, heightMap);
                    Assert.InRange(innerTexelX, 0, layer.ExposureWidth - 1);
                    Assert.InRange(innerTexelY, 0, layer.ExposureHeight - 1);
                    Assert.InRange(outerTexelX, 0, layer.ExposureWidth - 1);
                    Assert.InRange(outerTexelY, 0, layer.ExposureHeight - 1);
                    Assert.Equal(255, layer.GetExposure(innerTexelX, innerTexelY));
                    Assert.Equal(0, layer.GetExposure(outerTexelX, outerTexelY));
                }

                Assert.Equal(0, layer.GetExposure(4, 4));

                Assert.Equal(1, events);
                Assert.True(last.Left <= 160 && 160 < last.Right && last.Top <= 160 && 160 < last.Bottom);
                Assert.Equal(1, terrain.ExposureUploadCount);

                Assert.Equal(0, terrain.Decals.Count);
                Assert.Equal(version, terrain.Decals.Version);

                // A repeated stamp deepens the crater and exposes more texels, so the no-change check uses a zero-depth stamp.
                game.TerrainLogic.ApplyDeformation(new TerrainDeformationStamp(stamp.Center, stamp.Radius, 0f));
                Assert.Equal(1, events);
                Assert.Equal(1, terrain.ExposureUploadCount);
                Assert.Equal(0, terrain.Decals.Count);
                Assert.Equal(255, layer.GetExposure(160, 160));

                var nugget = game.AssetStore.FXLists.SelectMany(list => list.Nuggets)
                    .OfType<TerrainScorchFXNugget>().First(item => item.Type == TerrainScorchType.Random);
                var position = new Vector3(stamp.Center.X + 30f, stamp.Center.Y, 0);
                nugget.Execute(new FXListExecutionContext(Quaternion.Identity, position, game.GameEngine));
                Assert.Equal(1, terrain.Decals.Count);
                Assert.Equal(TerrainDecalTemplate.Scorch, terrain.Decals.Decals[0].Template);
            }
            finally
            {
                game.TerrainLogic.ExposureChanged -= OnExposureChanged;
            }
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

    // Inverse of the texel-to-world mapping in TerrainDeformationLayer.WriteExposure: texel = floor((world / HorizontalScale + border) * 4).
    private static int ExposureTexel(float world, HeightMap heightMap)
    {
        return (int)MathF.Floor(((world / HeightMap.HorizontalScale) + heightMap.BorderWidth) * 4);
    }
}

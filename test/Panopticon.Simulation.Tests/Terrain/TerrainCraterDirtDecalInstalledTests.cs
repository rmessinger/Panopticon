using System;
using System.Linq;
using System.Numerics;
using Panopticon.Logic;
using Panopticon.Mathematics;
using Panopticon.Network;
using Panopticon.Terrain;
using Panopticon.Terrain.Decals;
using Panopticon.Tests.Data;
using Xunit;

namespace Panopticon.Tests.Terrain;

[Collection("SerialGameTests")]
public sealed class TerrainCraterDirtDecalInstalledTests
{
    private const int CraterRadiusCells = 4;

    [GameFact(SageGame.CncGenerals)]
    public void CraterApplied_AddsOneDirtDecalAtCentreAndRebuildsItsMesh()
    {
        RunOnAlpineAssault(game =>
        {
            var terrain = game.Scene3D.Terrain;
            var heightMap = terrain.HeightMap;
            terrain.Decals.Clear();
            var stamp = Crater(heightMap, 40, 40);

            game.TerrainLogic.ApplyDeformation(stamp);

            var dirt = Assert.Single(terrain.Decals.Decals, decal => decal.Template == TerrainDecalTemplate.CraterDirt);
            Assert.Equal(stamp.Center.X, dirt.Position.X, 4);
            Assert.Equal(stamp.Center.Y, dirt.Position.Y, 4);
            Assert.Equal(heightMap.GetHeight(stamp.Center.X, stamp.Center.Y), dirt.Position.Z, 4);
            Assert.Equal(stamp.Radius * 1.3f, dirt.Radius, 4);
            Assert.InRange(dirt.Cell, 0, 3);

            var built = terrain.DecalMeshBuildCount;
            terrain.Update(game.Scene3D.Waters, default, game.EffectiveGraphicsSettings);
            Assert.Equal(built + 1, terrain.DecalMeshBuildCount);

            game.TerrainLogic.ApplyDeformation(stamp);
            Assert.Single(terrain.Decals.Decals, decal => decal.Template == TerrainDecalTemplate.CraterDirt);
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
}

using System;
using System.IO;
using System.Linq;
using System.Numerics;
using Panopticon.Data.Map;
using Panopticon.Logic.Object;
using Panopticon.Mods.Generals;
using Panopticon.Tests.Data;
using Xunit;

namespace Panopticon.Tests.Logic.Object;

[Collection("SerialGameTests")]
public sealed class MapPlacedTransportScaleTests
{
    [GameFact(SageGame.CncGenerals)]
    public void SinglePlayerMapLoad_PreservesPlacedTransportScale_AfterLogicTick()
    {
        var scratch = Path.Combine(Path.GetTempPath(), "opencode", "map-placed-transport-scale", Guid.NewGuid().ToString("N"));
        var mapPath = Path.Combine(scratch, "maps", "transport-scale.map");
        Directory.CreateDirectory(Path.GetDirectoryName(mapPath)!);

        try
        {
            var map = MapFile.CreateFromHeights(new ushort[131, 131], borderWidth: 3, textureName: GeneralsMapDefaults.DefaultTextureName, factionTemplateNames: GeneralsMapDefaults.DefaultSkirmishFactionTemplateNames);
            map.ObjectsList.AddObject(new MapObject(new Vector3(80f, 80f, 0f), 0f, 0, "AmericaVehicleHumvee"));
            using (var stream = File.Create(mapPath))
            {
                map.WriteTo(stream);
            }

            using var game = new Game(
                InstalledFilesTestData.GetInstallation(SageGame.CncGenerals),
                preferredBackend: null,
                new Configuration { NoAudio = true, SkipStartingBuildings = true, UserDataRootPath = scratch },
                window: null);
            game.StartSinglePlayerGame("maps/transport-scale.map", seed: 1);

            var vehicle = Assert.Single(game.Scene3D.GameObjects.Objects, o => o.Definition.Name == "AmericaVehicleHumvee");
            Assert.Equal(1f, vehicle.Definition.Scale);
            Assert.Equal(1f, vehicle.Transform.Scale);
            Assert.NotEqual(0f, vehicle.Transform.Scale);
            Assert.NotEqual(Vector3.Zero, Vector3.TransformNormal(Vector3.UnitX, vehicle.Transform.Matrix));

            game.StartRun();
            game.LogicStepper.AdvanceLogic(TimeSpan.FromMilliseconds(game.GameEngine.MsPerLogicFrame));
            Assert.NotEqual(0f, vehicle.Transform.Scale);
            Assert.NotEqual(Vector3.Zero, Vector3.TransformNormal(Vector3.UnitX, vehicle.Transform.Matrix));
        }
        finally
        {
            Directory.Delete(scratch, recursive: true);
        }
    }
}

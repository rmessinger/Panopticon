using System.Linq;
using System.Numerics;
using Panopticon.Logic;
using Panopticon.Logic.Object;
using Panopticon.Mathematics;
using Panopticon.Network;
using Panopticon.Tests.Data;
using Xunit;
using SageGame = Panopticon.SageGame;

namespace Panopticon.Tests.Logic;

// Shares the SerialGameTests collection with the other Game-creating tests, which avoids the
// static TranslationManager's duplicate-key failure when two Game instances exist at once.
[Collection("SerialGameTests")]
public class GameObjectQuadtreeTests
{
    // Regression for OP #1228. CreateObject inserts the object into the quadtree at the identity
    // transform. Positioning it and calling UpdateColliders changed its bounds before the
    // quadtree entry was removed, so the removal searched the new node and left the identity
    // entry behind as a ghost that later queries still returned.
    [GameFact(SageGame.CncGenerals)]
    public void CreatedObject_PositionedAway_HasSingleQuadtreeEntry()
    {
        var installation = InstalledFilesTestData.GetInstallation(SageGame.CncGenerals);
        using var game = new Game(installation, null, new Configuration { NoAudio = true, SkipStartingBuildings = true }, null);

        var playerSettings = new PlayerSetting[]
        {
            new(0, "FactionAmerica", new ColorRgb(255, 0, 0), 0, PlayerOwner.EasyAi, "USA"),
            new(1, "FactionChina", new ColorRgb(0, 255, 0), 0, PlayerOwner.EasyAi, "China"),
        };
        game.StartSkirmishOrMultiPlayerGame("maps/alpine assault/alpine assault.map", new EchoConnection(), playerSettings, 1, isMultiPlayer: false);
        game.StartRun();
        game.VictorySystem.ConditionRule = new NeverDefeatedVictoryConditionRule();
        game.IsLogicRunning = false;

        var scene = game.Scene3D;
        var definition = game.AssetStore.ObjectDefinitions.GetByName("AmericaInfantryRanger");
        var unit = scene.GameObjects.CreateObject(definition, scene.Players[0]);
        var position = new Vector3(600, 600, 0);
        unit.UpdateTransform(position, null);
        unit.UpdateColliders();

        var everywhere = new RectangleF(-100000, -100000, 200000, 200000);
        Assert.Equal(1, scene.Quadtree.FindIntersecting(everywhere).Count(o => ReferenceEquals(o, unit)));

        var nearPosition = new RectangleF(position.X - 50, position.Y - 50, 100, 100);
        Assert.Contains(scene.Quadtree.FindIntersecting(nearPosition), o => ReferenceEquals(o, unit));

        scene.GameObjects.DestroyObject(unit);
        Assert.Equal(0, scene.Quadtree.FindIntersecting(everywhere).Count(o => ReferenceEquals(o, unit)));
    }
}

using System;
using System.IO;
using System.Linq;
using Panopticon.Data.Sav;
using Panopticon.Logic;
using Panopticon.Logic.Object;
using Panopticon.Mathematics;
using Panopticon.Network;
using Panopticon.Tests.Data;
using Xunit;

namespace Panopticon.Tests.Logic;

[Collection("SerialGameTests")]
public sealed class ObjectKindIndexTests : MockedGameTest
{
    [Fact]
    public void WorldIndex_TracksCreationDestroyDeleteIdChangeAndReset()
    {
        var logic = Generals.GameLogic;
        var soldier = Definition("soldier", ObjectKinds.Infantry);
        var tank = Definition("tank", ObjectKinds.Vehicle);
        var first = logic.CreateObject(soldier, null);
        var second = logic.CreateObject(soldier, null);
        var third = logic.CreateObject(soldier, null);

        Assert.Equal(new[] { first, second, third }, logic.GetObjectsByDefinition(soldier));
        Assert.Equal(new[] { first, second, third }, logic.GetObjectsByKind(ObjectKinds.Infantry));
        first.Id = new ObjectId(30);
        Assert.Equal(new[] { second, third, first }, logic.GetObjectsByKind(ObjectKinds.Infantry));
        first.Id = new ObjectId(1);
        Assert.Equal(new[] { first, second, third }, logic.GetObjectsByKind(ObjectKinds.Infantry));

        logic.DestroyObject(first);
        Assert.Contains(first, logic.GetObjectsByDefinition(soldier));
        logic.DeleteDestroyed();
        Assert.DoesNotContain(first, logic.GetObjectsByDefinition(soldier));

        third.Id = new ObjectId(20);
        Assert.Equal(new[] { second, third }.Where(x => x.Definition.KindOf.Get(ObjectKinds.Infantry)).OrderBy(x => x.Id.Index),
            logic.GetObjectsByKind(ObjectKinds.Infantry));
        logic.Reset();
        Assert.Empty(logic.GetObjectsByDefinition(soldier));
        Assert.Empty(logic.GetObjectsByKind(ObjectKinds.Infantry));
    }

    [Fact]
    public void Death_RemovesOwnedMembershipButWorldMembershipWaitsForDelete()
    {
        var logic = Generals.GameLogic;
        var player = new Player(1, null, default, Generals);
        var definition = Definition("soldier", ObjectKinds.Infantry);
        var obj = logic.CreateObject(definition, player);

        Assert.Contains(obj, player.GetObjectsByDefinition(definition));
        Assert.Contains(obj, player.GetObjectsByKind(ObjectKinds.Infantry));
        Assert.Contains(obj, logic.GetObjectsByDefinition(definition));
        Assert.Contains(obj, logic.GetObjectsByKind(ObjectKinds.Infantry));

        obj.OnDie(default);

        Assert.DoesNotContain(obj, player.OwnedObjects);
        Assert.DoesNotContain(obj, player.GetObjectsByDefinition(definition));
        Assert.DoesNotContain(obj, player.GetObjectsByKind(ObjectKinds.Infantry));
        Assert.Contains(obj, logic.GetObjectsByDefinition(definition));
        Assert.Contains(obj, logic.GetObjectsByKind(ObjectKinds.Infantry));
        logic.DestroyObject(obj);
        Assert.Contains(obj, logic.GetObjectsByDefinition(definition));
        Assert.Contains(obj, logic.GetObjectsByKind(ObjectKinds.Infantry));
        logic.DeleteDestroyed();
        Assert.DoesNotContain(obj, logic.GetObjectsByDefinition(definition));
        Assert.DoesNotContain(obj, logic.GetObjectsByKind(ObjectKinds.Infantry));
    }

    [Fact]
    public void PlayerIndex_TracksSupportedOwnershipChangesAndDetectsDirectMutation()
    {
        var player = new Player(1, null, default, Generals);
        var another = new Player(2, null, default, Generals);
        var definition = Definition("soldier", ObjectKinds.Infantry);
        var obj = Generals.GameLogic.CreateObject(definition, player);
        Assert.Contains(obj, player.GetObjectsByDefinition(definition));
        Assert.Contains(obj, player.GetObjectsByKind(ObjectKinds.Infantry));

        obj.Owner = another;
        Assert.Empty(player.GetObjectsByDefinition(definition));
        Assert.Contains(obj, another.GetObjectsByDefinition(definition));
        var peers = new[]
        {
            Generals.GameLogic.CreateObject(definition, another),
            Generals.GameLogic.CreateObject(definition, another),
        };
        obj.Id = new ObjectId(40);
        Assert.Equal(new[] { peers[0], peers[1], obj }, another.GetObjectsByKind(ObjectKinds.Infantry));
        obj.Id = new ObjectId(1);
        Assert.Equal(new[] { obj, peers[0], peers[1] }, another.GetObjectsByKind(ObjectKinds.Infantry));
        another.RemoveOwnedObject(obj);
        Assert.Equal(peers, another.GetObjectsByKind(ObjectKinds.Infantry));

        var direct = new Player(3, null, default, Generals);
        var added = Generals.GameLogic.CreateObject(definition, null);
        direct.OwnedObjects.Add(added);
        Assert.Contains(added, direct.GetObjectsByKind(ObjectKinds.Infantry));
        direct.OwnedObjects.Add(Generals.GameLogic.CreateObject(definition, null));
        var error = Assert.Throws<InvalidOperationException>(() => direct.GetObjectsByKind(ObjectKinds.Infantry));
        Assert.Contains(nameof(Player.AddOwnedObject), error.Message);
        Assert.Contains(nameof(Player.RemoveOwnedObject), error.Message);
    }

    [GameFact(SageGame.CncGenerals)]
    public void LogicSaveLoad_RebuildsWorldAndOwnedIndexesFromRestoredObjects()
    {
        using var source = BootGame();
        var definition = source.AssetStore.ObjectDefinitions.GetByName("AmericaInfantryRanger");
        Assert.NotNull(definition);
        var sourcePlayer = source.Scene3D.Players[0];
        var created = new[]
        {
            source.GameLogic.CreateObject(definition, sourcePlayer),
            source.GameLogic.CreateObject(definition, sourcePlayer),
        };
        var createdIds = created.Select(obj => obj.Id.Index).OrderBy(id => id).ToArray();
        Assert.All(created, obj => Assert.Contains(obj, sourcePlayer.OwnedObjects));

        byte[] bytes;
        using (var stream = new MemoryStream())
        {
            using (var writer = new StateWriter(stream, source))
            {
                SaveFile.Persist(writer, SaveFile.IsLogicChunk);
            }

            bytes = stream.ToArray();
        }

        using var restored = BootGame();
        var originalTargetPlayer = restored.Scene3D.Players[0];
        _ = restored.GameLogic.GetObjectsByDefinition(definition);
        _ = restored.GameLogic.GetObjectsByKind(ObjectKinds.Infantry);
        foreach (var targetPlayer in restored.Scene3D.Players)
        {
            _ = targetPlayer.GetObjectsByDefinition(definition);
            _ = targetPlayer.GetObjectsByKind(ObjectKinds.Infantry);
        }

        using (var stream = new MemoryStream(bytes, writable: false))
        {
            SaveFile.LoadFromStream(stream, restored);
        }

        var loadedDefinition = restored.AssetStore.ObjectDefinitions.GetByName("AmericaInfantryRanger");
        var loadedPlayer = restored.Scene3D.Players[0];
        var loadedPlayers = restored.Scene3D.Players.ToArray();
        var originalPlayerWasRetained = loadedPlayers.Any(player => ReferenceEquals(player, originalTargetPlayer));
        var worldBacking = restored.GameLogic.Objects.ToArray();
        var loadedById = worldBacking.ToDictionary(obj => obj.Id.Index);
        foreach (var id in createdIds)
        {
            Assert.True(loadedById.TryGetValue(id, out var restoredObject), $"restored world object id {id} is missing");
            Assert.Same(loadedPlayer, restoredObject.Owner);
            Assert.Contains(restoredObject, loadedPlayer.OwnedObjects);
        }

        Assert.Equal(worldBacking.Where(obj => obj.Definition == loadedDefinition).OrderBy(obj => obj.Id.Index),
            restored.GameLogic.GetObjectsByDefinition(loadedDefinition));
        Assert.Equal(worldBacking.Where(obj => obj.Definition.KindOf.Get(ObjectKinds.Infantry)).OrderBy(obj => obj.Id.Index),
            restored.GameLogic.GetObjectsByKind(ObjectKinds.Infantry));
        foreach (var currentPlayer in loadedPlayers)
        {
            var ownedBacking = currentPlayer.OwnedObjects.ToArray();
            Assert.Equal(ownedBacking.Where(obj => obj.Definition == loadedDefinition).OrderBy(obj => obj.Id.Index),
                currentPlayer.GetObjectsByDefinition(loadedDefinition));
            Assert.Equal(ownedBacking.Where(obj => obj.Definition.KindOf.Get(ObjectKinds.Infantry)).OrderBy(obj => obj.Id.Index),
                currentPlayer.GetObjectsByKind(ObjectKinds.Infantry));
        }

        if (!originalPlayerWasRetained)
        {
            Assert.Empty(originalTargetPlayer.OwnedObjects);
            Assert.Empty(originalTargetPlayer.GetObjectsByDefinition(loadedDefinition));
            Assert.Empty(originalTargetPlayer.GetObjectsByKind(ObjectKinds.Infantry));
        }
    }

    [Fact]
    public void Indexes_AreOrderedAndEnumerationFailsAfterMembershipMutation()
    {
        var logic = Generals.GameLogic;
        var definition = Definition("soldier", ObjectKinds.Infantry);
        var first = logic.CreateObject(definition, null);
        var second = logic.CreateObject(definition, null);
        var view = logic.GetObjectsByDefinition(definition);
        Assert.Equal(new[] { first, second }, view);
        using var iterator = view.GetEnumerator();
        Assert.True(iterator.MoveNext());
        logic.CreateObject(definition, null);
        Assert.Throws<InvalidOperationException>(() => iterator.MoveNext());
    }

    [Fact]
    public void RandomizedMembershipOperations_MatchBackingObjectCollections()
    {
        const int seed = 1273;
        var random = new Random(seed);
        var logic = Generals.GameLogic;
        var player = new Player(1, null, default, Generals);
        var definitions = new[] { Definition("soldier", ObjectKinds.Infantry), Definition("tank", ObjectKinds.Vehicle) };
        var objects = logic.Objects.ToArray();

        foreach (var definition in definitions)
        {
            _ = logic.GetObjectsByDefinition(definition);
            _ = logic.GetObjectsByKind(ObjectKinds.Infantry);
            _ = logic.GetObjectsByKind(ObjectKinds.Vehicle);
            _ = player.GetObjectsByDefinition(definition);
            _ = player.GetObjectsByKind(ObjectKinds.Infantry);
            _ = player.GetObjectsByKind(ObjectKinds.Vehicle);
        }

        var secondPlayer = new Player(2, null, default, Generals);
        uint nextId = 100000;
        var currentOperation = -1;
        for (var operation = 0; operation < 120; operation++)
        {
            currentOperation = operation;
            var action = random.Next(5);
            if (objects.Length == 0 || action == 0)
            {
                logic.CreateObject(definitions[random.Next(definitions.Length)], random.Next(2) == 0 ? player : null);
                objects = logic.Objects.ToArray();
            }
            else
            {
                var obj = objects[random.Next(objects.Length)];
                if (obj.IsDestroyed)
                {
                    logic.DeleteDestroyed();
                    objects = logic.Objects.ToArray();
                    AssertIndexesMatch(logic, player, definitions, objects, currentOperation);
                    continue;
                }

                if (action == 1)
                {
                    obj.Owner = obj.Owner == player ? secondPlayer : player;
                }
                else if (action == 2)
                {
                    obj.Id = new ObjectId(nextId++);
                }
                else if (action == 3)
                {
                    logic.DestroyObject(obj);
                }
                else if (obj.IsDestroyed)
                {
                    logic.DeleteDestroyed();
                    objects = logic.Objects.ToArray();
                }
            }

            objects = logic.Objects.ToArray();
            AssertIndexesMatch(logic, player, definitions, objects, currentOperation);
        }
    }

    private static void AssertIndexesMatch(GameLogic logic, Player player, ObjectDefinition[] definitions, GameObject[] objects, int operation)
    {
        var ownedObjects = player.OwnedObjects.ToArray();
        var worldObjects = logic.Objects.ToArray();
        foreach (var definition in definitions)
        {
            var expectedWorld = worldObjects.Where(x => x.Definition == definition).OrderBy(x => x.Id.Index).ToArray();
            var actualWorld = logic.GetObjectsByDefinition(definition).ToArray();
            Assert.True(expectedWorld.SequenceEqual(actualWorld),
                $"operation {operation}, world {definition.Name}: expected [{string.Join(",", expectedWorld.Select(x => x.Id.Index))}], actual [{string.Join(",", actualWorld.Select(x => x.Id.Index))}]");
            var expectedOwned = ownedObjects.Where(x => x.Definition == definition).OrderBy(x => x.Id.Index).ToArray();
            var actualOwned = player.GetObjectsByDefinition(definition).ToArray();
            Assert.True(expectedOwned.SequenceEqual(actualOwned),
                $"operation {operation}, player {definition.Name}: expected [{string.Join(",", expectedOwned.Select(x => x.Id.Index))}], actual [{string.Join(",", actualOwned.Select(x => x.Id.Index))}]");
        }

        var expectedWorldKind = worldObjects.Where(x => x.Definition.KindOf.Get(ObjectKinds.Infantry)).OrderBy(x => x.Id.Index).ToArray();
        var actualWorldKind = logic.GetObjectsByKind(ObjectKinds.Infantry).ToArray();
        Assert.True(expectedWorldKind.SequenceEqual(actualWorldKind),
            $"operation {operation}, world infantry: expected [{string.Join(",", expectedWorldKind.Select(x => x.Id.Index))}], actual [{string.Join(",", actualWorldKind.Select(x => x.Id.Index))}]");
        var expectedOwnedKind = ownedObjects.Where(x => x.Definition.KindOf.Get(ObjectKinds.Infantry)).OrderBy(x => x.Id.Index).ToArray();
        var actualOwnedKind = player.GetObjectsByKind(ObjectKinds.Infantry).ToArray();
        Assert.True(expectedOwnedKind.SequenceEqual(actualOwnedKind),
            $"operation {operation}, player infantry: expected [{string.Join(",", expectedOwnedKind.Select(x => x.Id.Index))}], actual [{string.Join(",", actualOwnedKind.Select(x => x.Id.Index))}]");
    }

    private static ObjectDefinition Definition(string name, ObjectKinds kind)
    {
        var definition = new ObjectDefinition(name);
        definition.KindOf.Set(kind, true);
        return definition;
    }

    private static Game BootGame()
    {
        var installation = InstalledFilesTestData.GetInstallation(SageGame.CncGenerals);
        Platform.Start();
        var game = new Game(installation, null, new Configuration { NoAudio = true, SkipStartingBuildings = true }, null);
        var settings = new[]
        {
            new PlayerSetting(0, "FactionAmerica", new ColorRgb(255, 0, 0), 0, PlayerOwner.Player, "USA"),
            new PlayerSetting(1, "FactionChina", new ColorRgb(0, 255, 0), 0, PlayerOwner.EasyAi, "China"),
        };
        game.StartSkirmishOrMultiPlayerGame("maps/alpine assault/alpine assault.map", new EchoConnection(), settings, 1273, isMultiPlayer: false);
        game.StartRun();
        return game;
    }
}

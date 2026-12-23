using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using Panopticon.Content;
using Panopticon.Gui.ControlBar;
using Panopticon.Logic;
using Panopticon.Logic.AI;
using Panopticon.Logic.Map;
using Panopticon.Logic.Object;
using Panopticon.Logic.Orders;
using Panopticon.Mathematics;
using Xunit;

namespace Panopticon.Tests.Logic.AI;

// Insertion order into OwnedObjects and Enemies is what exposes reference-order selection,
// so each case inserts objects in an order that differs from their ObjectId or Player.Id order.
public sealed class RuleBasedAIDeterminismTests : MockedGameTest
{
    [Fact]
    public void IssueGatherOrders_WithPreferredSupplyCenters_AssignsLowestIndexHarvestersToLowestIndexCenter()
    {
        var supplyCenterDefinition = CreateDefinition("AITestSupplyCenter", ObjectKinds.Structure);
        var harvesterDefinition = CreateDefinition("AITestHarvester", ObjectKinds.Harvester);

        var buildInfo = CreateBuildListInfo(supplyCenterDefinition.Name, isSupplyBuilding: true, priorityBuild: true);
        Generals.AssetStore.AIData.Current.SkirmishBuildLists.Add(CreateBuildList("FactionGLA", [buildInfo]));

        var manager = CreateManager();
        var aiPlayer = manager.Players[3];

        aiPlayer.AddOwnedObject(CreateHarvester(harvesterDefinition, aiPlayer, 30));
        aiPlayer.AddOwnedObject(CreateHarvester(harvesterDefinition, aiPlayer, 20));
        aiPlayer.AddOwnedObject(CreateHarvester(harvesterDefinition, aiPlayer, 10));
        aiPlayer.AddOwnedObject(CreateFakeGameObject(supplyCenterDefinition, aiPlayer, 400, isStructure: true, canAttack: false));
        aiPlayer.AddOwnedObject(CreateFakeGameObject(supplyCenterDefinition, aiPlayer, 100, isStructure: true, canAttack: false));

        var orders = DecideNextOrders(aiPlayer);

        Assert.Equal(
            new[]
            {
                (OrderType.SetSelection, 10u),
                (OrderType.GatherDumpSupplies, 100u),
                (OrderType.SetSelection, 20u),
                (OrderType.GatherDumpSupplies, 100u),
            },
            orders.Select(ToOrderTarget).ToArray());
    }

    [Fact]
    public void IssueGatherOrders_WithFallbackGatheringCenters_ChoosesLowestIndexCenter()
    {
        var centerDefinition = CreateDefinition("AITestGatheringCenter", ObjectKinds.Structure, ObjectKinds.SupplyGatheringCenter);
        var harvesterDefinition = CreateDefinition("AITestHarvester", ObjectKinds.Harvester);

        Generals.AssetStore.AIData.Current.SkirmishBuildLists.Add(CreateBuildList("FactionGLA", new List<BuildListInfo>()));

        var manager = CreateManager();
        var aiPlayer = manager.Players[3];

        aiPlayer.AddOwnedObject(CreateFakeGameObject(centerDefinition, aiPlayer, 200, isStructure: true, canAttack: false));
        aiPlayer.AddOwnedObject(CreateFakeGameObject(centerDefinition, aiPlayer, 100, isStructure: true, canAttack: false));
        aiPlayer.AddOwnedObject(CreateHarvester(harvesterDefinition, aiPlayer, 10));

        var orders = DecideNextOrders(aiPlayer);

        Assert.Equal(
            new[]
            {
                (OrderType.SetSelection, 10u),
                (OrderType.GatherDumpSupplies, 100u),
            },
            orders.Select(ToOrderTarget).ToArray());
    }

    [Fact]
    public void TryCreateUnitProductionOrder_WithTwoProducers_UsesLowestIndexProducer()
    {
        var alphaUnit = CreateDefinition("AITestAlphaUnit", ObjectKinds.CanAttack);
        var zuluUnit = CreateDefinition("AITestZuluUnit", ObjectKinds.CanAttack);
        SetProperty(alphaUnit, nameof(ObjectDefinition.BuildCost), 50f);
        SetProperty(zuluUnit, nameof(ObjectDefinition.BuildCost), 50f);
        Assert.NotEqual(alphaUnit.InstanceId, zuluUnit.InstanceId);

        var alphaFactory = CreateProducerDefinition("AITestAlphaFactory", alphaUnit);
        var zuluFactory = CreateProducerDefinition("AITestZuluFactory", zuluUnit);

        var manager = CreateManager();
        var aiPlayer = manager.Players[3];
        aiPlayer.BankAccount.Money = 1_000;

        aiPlayer.AddOwnedObject(CreateFakeGameObject(alphaFactory, aiPlayer, 200, isStructure: true, canAttack: false));
        aiPlayer.AddOwnedObject(CreateFakeGameObject(zuluFactory, aiPlayer, 100, isStructure: true, canAttack: false));

        var order = RuleBasedAIDecisionPolicy.TryCreateUnitProductionOrder(aiPlayer, 3);

        Assert.NotNull(order);
        Assert.Equal(OrderType.CreateUnit, order!.OrderType);
        Assert.Equal((int)zuluUnit.InstanceId, order.Arguments[0].Value.Integer);
    }

    [Fact]
    public void CreateAttackOrders_WithUnsortedForce_CanonicalizesSelectionByObjectIndex()
    {
        var manager = CreateManager();
        var owner = manager.Players[3];
        var unitDefinition = CreateDefinition("AITestForceUnit", ObjectKinds.CanAttack);
        var targetDefinition = CreateDefinition("AITestForceTarget", ObjectKinds.Structure);

        var force = new List<GameObject>
        {
            CreateFakeGameObject(unitDefinition, owner, 30, isStructure: false, canAttack: true),
            CreateFakeGameObject(unitDefinition, owner, 20, isStructure: false, canAttack: true),
            CreateFakeGameObject(unitDefinition, owner, 10, isStructure: false, canAttack: true),
        };
        var target = CreateFakeGameObject(targetDefinition, owner, 500, isStructure: true, canAttack: false);

        var orders = RuleBasedAIDecisionPolicy.CreateAttackOrders(3, force, target);

        Assert.Equal(2, orders.Count);
        Assert.Equal(new uint[] { 10, 20, 30 }, ObjectIndices(orders[0]));
    }

    [Fact]
    public void FindDefensiveTarget_WithEnemiesInReverseIdOrder_ChoosesLowestPlayerThenLowestAttacker()
    {
        var manager = CreateManager();
        var owner = manager.Players[3];
        AddOwnedStructure(owner, 90);
        AddOwnedAttackers(owner, 300, 200, 100);

        var enemy9 = CreateEnemyPlayer(9);
        var enemy4 = CreateEnemyPlayer(4);
        AddEnemyAttackers(enemy9, 20, 10);
        AddEnemyAttackers(enemy4, 40, 30);
        owner.Enemies.Clear();
        owner.Enemies.Add(enemy9);
        owner.Enemies.Add(enemy4);

        var force = RuleBasedAIDecisionPolicy.TrySelectAttackForce(owner);
        Assert.NotNull(force);
        var target = RuleBasedAIDecisionPolicy.FindDefensiveTarget(owner);
        Assert.NotNull(target);

        var orders = RuleBasedAIDecisionPolicy.CreateAttackOrders(3, force!, target!);

        Assert.Equal(new uint[] { 100, 200, 300 }, ObjectIndices(orders[0]));
        Assert.Equal(30u, target!.Id.Index);
    }

    [Fact]
    public void FindOffensiveTargetStructure_WithEnemiesInReverseIdOrder_ChoosesLowestPlayerThenLowestStructure()
    {
        var manager = CreateManager();
        var owner = manager.Players[3];
        owner.Enemies.Clear();

        var enemy9 = CreateEnemyPlayer(9);
        var enemy4 = CreateEnemyPlayer(4);
        AddEnemyStructures(enemy9, 200, 100);
        AddEnemyStructures(enemy4, 400, 300);
        owner.Enemies.Add(enemy9);
        owner.Enemies.Add(enemy4);

        var target = RuleBasedAIDecisionPolicy.FindOffensiveTargetStructure(owner);

        Assert.NotNull(target);
        Assert.Equal(300u, target!.Id.Index);
    }

    private PlayerManager CreateManager()
    {
        var manager = new PlayerManager(Generals);
        RegisterPlayerTemplates();
        manager.OnNewGame(CreateMapPlayers(), GameType.Skirmish, CreatePlayerSettings());
        return manager;
    }

    private static IReadOnlyList<Order> DecideNextOrders(Player aiPlayer)
    {
        return new RuleBasedAIDecisionPolicy().DecideNextOrders(new AIDecisionContext(aiPlayer, 3, 1));
    }

    private static (OrderType, uint) ToOrderTarget(Order order)
    {
        return (order.OrderType, ObjectIndices(order).Last());
    }

    private static uint[] ObjectIndices(Order order)
    {
        return order.Arguments
            .Where(x => x.ArgumentType == OrderArgumentType.ObjectId)
            .Select(x => x.Value.ObjectId.Index)
            .ToArray();
    }

    private ObjectDefinition CreateDefinition(string name, params ObjectKinds[] kinds)
    {
        var definition = new ObjectDefinition(name);
        foreach (var kind in kinds)
        {
            definition.KindOf.Set(kind, true);
        }

        Generals.AssetStore.ObjectDefinitions.Add(definition);
        return definition;
    }

    private ObjectDefinition CreateProducerDefinition(string name, ObjectDefinition unitDefinition)
    {
        var producerDefinition = CreateDefinition(name, ObjectKinds.Structure);

        var commandSet = new CommandSet();
        var unitBuildButton = new CommandButton(
            CommandType.UnitBuild,
            new LazyAssetReference<ObjectDefinition>(unitDefinition));
        commandSet.Buttons[1] = new LazyAssetReference<CommandButton>(unitBuildButton);
        producerDefinition.CommandSet = new LazyAssetReference<CommandSet>(commandSet);

        return producerDefinition;
    }

    private static GameObject CreateHarvester(ObjectDefinition definition, Player owner, uint objectId)
    {
        var harvester = CreateFakeGameObject(definition, owner, objectId, isStructure: false, canAttack: false);

        // FindBehavior<T> reads a first-behavior cache keyed by T; seed it with a concrete supply update
        // because SupplyAIUpdate is abstract.
        var supplyUpdate = (SupplyAIUpdate)RuntimeHelpers.GetUninitializedObject(typeof(SupplyTruckAIUpdate));
        var cache = new Dictionary<Type, object> { [typeof(SupplyAIUpdate)] = supplyUpdate }.ToFrozenDictionary();
        SetField(harvester, "_firstBehaviorCache", cache);

        return harvester;
    }

    private void AddOwnedStructure(Player owner, uint objectId)
    {
        var definition = CreateDefinition($"AITestOwnedStructure{objectId}", ObjectKinds.Structure);
        owner.AddOwnedObject(CreateFakeGameObject(definition, owner, objectId, isStructure: true, canAttack: false));
    }

    private void AddOwnedAttackers(Player owner, params uint[] objectIds)
    {
        var definition = CreateDefinition("AITestOwnedAttacker", ObjectKinds.CanAttack);
        foreach (var objectId in objectIds)
        {
            owner.AddOwnedObject(CreateFakeGameObject(definition, owner, objectId, isStructure: false, canAttack: true));
        }
    }

    private void AddEnemyAttackers(Player enemy, params uint[] objectIds)
    {
        var definition = CreateDefinition("AITestEnemyAttacker", ObjectKinds.CanAttack);
        foreach (var objectId in objectIds)
        {
            enemy.OwnedObjects.Add(CreateFakeGameObject(definition, enemy, objectId, isStructure: false, canAttack: true));
        }
    }

    private void AddEnemyStructures(Player enemy, params uint[] objectIds)
    {
        var definition = CreateDefinition("AITestEnemyStructure", ObjectKinds.Structure);
        foreach (var objectId in objectIds)
        {
            enemy.OwnedObjects.Add(CreateFakeGameObject(definition, enemy, objectId, isStructure: true, canAttack: false));
        }
    }

    // Player.Id and OwnedObjects are populated directly because map-driven players only cover Ids 0..3.
    private static Player CreateEnemyPlayer(uint id)
    {
        var player = (Player)RuntimeHelpers.GetUninitializedObject(typeof(Player));
        SetField(player, "<Id>k__BackingField", id);
        SetField(player, "<OwnedObjects>k__BackingField", new HashSet<GameObject>());
        SetField(player, "<Enemies>k__BackingField", new HashSet<Player>());
        return player;
    }

    private static GameObject CreateFakeGameObject(
        ObjectDefinition definition,
        Player owner,
        uint objectId,
        bool isStructure,
        bool canAttack)
    {
        var gameObject = (GameObject)RuntimeHelpers.GetUninitializedObject(typeof(GameObject));

        SetField(gameObject, "_id", new ObjectId(objectId));
        SetField(gameObject, "Definition", definition);
        SetProperty(gameObject, nameof(GameObject.IsStructure), isStructure);
        SetProperty(gameObject, nameof(GameObject.CanAttack), canAttack);
        gameObject.Owner = owner;

        return gameObject;
    }

    private static AISkirmishBuildList CreateBuildList(string name, IReadOnlyList<BuildListInfo> structures)
    {
        var result = new AISkirmishBuildList();
        SetProperty(result, nameof(AISkirmishBuildList.Name), name);

        foreach (var structure in structures)
        {
            result.Structures.Add(structure);
        }

        return result;
    }

    private static BuildListInfo CreateBuildListInfo(string templateName, bool isSupplyBuilding, bool priorityBuild)
    {
        var result = new BuildListInfo();
        SetProperty(result, nameof(BuildListInfo.TemplateName), templateName);
        SetProperty(result, nameof(BuildListInfo.Location), new Vector3(10, 20, 0));
        SetProperty(result, nameof(BuildListInfo.Angle), 0.5f);
        SetProperty(result, nameof(BuildListInfo.NumRebuilds), 1u);
        SetProperty(result, nameof(BuildListInfo.IsSupplyBuilding), isSupplyBuilding);
        SetProperty(result, nameof(BuildListInfo.PriorityBuild), priorityBuild);
        return result;
    }

    private static void SetField<TInstance, TValue>(TInstance instance, string fieldName, TValue value)
    {
        var field = typeof(TInstance).GetField(
            fieldName,
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        Assert.NotNull(field);
        field!.SetValue(instance, value);
    }

    private static void SetProperty<TInstance, TValue>(TInstance instance, string propertyName, TValue value)
    {
        var property = typeof(TInstance).GetProperty(
            propertyName,
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        Assert.NotNull(property);
        property!.SetValue(instance, value);
    }

    private static Panopticon.Data.Map.Player[] CreateMapPlayers() =>
    [
        Panopticon.Data.Map.Player.CreateNeutralPlayer(),
        Panopticon.Data.Map.Player.CreateCivilianPlayer(),
        new Panopticon.Data.Map.Player
        {
            Name = "human",
            Faction = "FactionAmerica",
            DisplayName = "Human",
            IsHuman = true,
        },
        new Panopticon.Data.Map.Player
        {
            Name = "ai",
            Faction = "FactionGLA",
            DisplayName = "AI",
            IsHuman = false,
        },
    ];

    private static PlayerSetting[] CreatePlayerSettings() =>
    [
        new PlayerSetting(1, "FactionAmerica", new ColorRgb(255, 255, 255), 1, PlayerOwner.Player, "human", true),
        new PlayerSetting(2, "FactionGLA", new ColorRgb(255, 128, 64), 2, PlayerOwner.EasyAi, "ai"),
    ];

    private void RegisterPlayerTemplates()
    {
        Generals.AssetStore.PlayerTemplates.Add(CreatePlayerTemplate("FactionAmerica"));
        Generals.AssetStore.PlayerTemplates.Add(CreatePlayerTemplate("FactionGLA"));
    }

    private static PlayerTemplate CreatePlayerTemplate(string name)
    {
        var template = new PlayerTemplate();
        var setNameAndInstanceId = typeof(PlayerTemplate).GetMethod(
            "SetNameAndInstanceId",
            BindingFlags.Instance | BindingFlags.NonPublic);
        setNameAndInstanceId!.Invoke(template, new object[] { "PlayerTemplate", name });
        return template;
    }
}

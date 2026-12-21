#nullable enable

using System.Collections.Generic;
using ImGuiNET;
using Panopticon.Content;
using Panopticon.Data.Ini;
using Panopticon.Mathematics;

namespace Panopticon.Logic.Object;

public sealed class HordeUpdate : UpdateModule
{
    private readonly HordeUpdateModuleData _moduleData;

    private bool _isInHorde;

    // Reused per update; cleared at the start of each query so no per-frame allocation occurs.
    private readonly List<GameObject> _nearby = new();
    private readonly List<HordeUpdate> _nearbyInConstraints = new();

    internal HordeUpdate(GameObject gameObject, IGameEngine gameEngine, HordeUpdateModuleData moduleData)
        : base(gameObject, gameEngine)
    {
        _moduleData = moduleData;
    }

    /// <summary>
    /// Delays the initial wake by a fixed per-object phase so units created together do not share one pass.
    /// Called by <see cref="GameLogic.CreateObject"/> after the object ID is assigned and before the sleepy heap Add.
    /// </summary>
    internal void ScheduleInitialWake()
    {
        var rate = _moduleData.UpdateRate.Value;
        if (rate == 0)
        {
            return;
        }

        NextCallFrame += new LogicFrameSpan(GameObject.Id.Index % rate);
    }

    public override UpdateSleepTime Update()
    {
        _nearby.Clear();
        GameEngine.Scene3D.Quadtree.FindNearbyInto(GameObject, GameObject.Transform, _moduleData.Radius, null, _nearby);

        _nearbyInConstraints.Clear();
        foreach (var candidate in _nearby)
        {
            if (MatchesAlliance(candidate) && MatchesType(candidate))
            {
                _nearbyInConstraints.Add(candidate.FindBehavior<HordeUpdate>());
            }
        }

        if (_nearbyInConstraints.Count >= _moduleData.Count - 1) // this list doesn't include us, but count does
        {
            foreach (var nearbyItem in _nearbyInConstraints)
            {
                // enable horde mode iff count succeeds
                nearbyItem.AddToHorde();
            }

            AddToHorde();
        }
        else if (_isInHorde)
        {
            // check if there are others who are in a horde near us
            // I don't think this behavior is strictly correct, but it seems the simplest way to implement this logic in the spirit of the data names and descriptions
            _nearby.Clear();
            GameEngine.Scene3D.Quadtree.FindNearbyInto(GameObject, GameObject.Transform, _moduleData.RubOffRadius, null, _nearby);
            var nearbyRubOffInConstraints = 0;
            foreach (var candidate in _nearby)
            {
                if (MatchesAlliance(candidate) && MatchesType(candidate) && candidate.FindBehavior<HordeUpdate>() is { _isInHorde: true })
                {
                    nearbyRubOffInConstraints++;
                }
            }

            if (nearbyRubOffInConstraints < _moduleData.Count - 1) // this list doesn't include us, but count does
            {
                RemoveFromHorde();
            }
        }

        return UpdateSleepTime.Frames(_moduleData.UpdateRate);
    }

    private void AddToHorde()
    {
        _isInHorde = true;
        GameObject.Client?.SetTerrainDecal(GameObjectDecalType);
        GameObject.AddWeaponBonusType(_moduleData.Action);
    }

    private void RemoveFromHorde()
    {
        _isInHorde = false;
        GameObject.Client?.SetTerrainDecal(ObjectDecalType.None);
        GameObject.RemoveWeaponBonusType(_moduleData.Action);
    }

    // todo: should this be hardcoded?
    // The id is the hash GetByName computes for this name. The asset is not cached because asset scopes pop at runtime.
    private static readonly uint NationalismUpgradeId = AssetHash.GetHash("Upgrade_Nationalism");

    private UpgradeTemplate? NationalismUpgrade
    {
        get
        {
            var upgrades = GameEngine.AssetLoadContext.AssetStore.Upgrades;
            return upgrades.GetByInstanceId(NationalismUpgradeId) ?? upgrades.GetByName("Upgrade_Nationalism");
        }
    }

    private bool HasNationalism => NationalismUpgrade != null && GameObject.Owner.HasUpgrade(NationalismUpgrade);

    private ObjectDecalType GameObjectDecalType => HasNationalism switch
    {
        true => GameObject.IsKindOf(ObjectKinds.Infantry) ? ObjectDecalType.NationalismInfantry : ObjectDecalType.NationalismVehicle,
        false => GameObject.IsKindOf(ObjectKinds.Infantry) ? ObjectDecalType.HordeInfantry : ObjectDecalType.HordeVehicle,
    };

    private bool MatchesAlliance(GameObject gameObject)
    {
        return !_moduleData.AlliesOnly || gameObject.Owner == GameObject.Owner || gameObject.Owner.Allies.Contains(GameObject.Owner);
    }

    private bool MatchesType(GameObject gameObject)
    {
        return _moduleData.ExactMatch
            ? gameObject.Definition == GameObject.Definition // if the definitions match, then we have everything we need
            : gameObject.FindBehavior<HordeUpdate>() != null && // otherwise, we need the horde update behavior
              gameObject.Definition.KindOf.Intersects(_moduleData.KindOf); // and the kindof needs to match
    }

    internal override void Load(StatePersister reader)
    {
        reader.PersistVersion(1);

        reader.BeginObject("Base");
        base.Load(reader);
        reader.EndObject();

        reader.PersistBoolean(ref _isInHorde);

        reader.SkipUnknownBytes(1);
    }

    internal override void DrawInspector()
    {
        base.DrawInspector();
        ImGui.LabelText("In horde", _isInHorde.ToString());
    }
}

/// <summary>
/// Hardcoded to apply the following textures to objects that are affected by this module:
/// EXHorde, EXHorde_UP, EXHordeB, EXHordeB_UP.
/// </summary>
public sealed class HordeUpdateModuleData : UpdateModuleData
{
    internal static HordeUpdateModuleData Parse(IniParser parser) => parser.ParseBlock(FieldParseTable);

    private static readonly IniParseTable<HordeUpdateModuleData> FieldParseTable = new IniParseTable<HordeUpdateModuleData>
    {
        { "RubOffRadius", (parser, x) => x.RubOffRadius = parser.ParseInteger() },
        { "UpdateRate", (parser, x) => x.UpdateRate = parser.ParseTimeMillisecondsToLogicFrames() },
        { "Radius", (parser, x) => x.Radius = parser.ParseInteger() },
        { "KindOf", (parser, x) => x.KindOf = parser.ParseEnumBitArray<ObjectKinds>() },
        { "AlliesOnly", (parser, x) => x.AlliesOnly = parser.ParseBoolean() },
        { "ExactMatch", (parser, x) => x.ExactMatch = parser.ParseBoolean() },
        { "Count", (parser, x) => x.Count = parser.ParseInteger() },
        { "Action", (parser, x) => x.Action = parser.ParseEnum<WeaponBonusType>() }
    };

    /// <summary>
    /// if I am this close to a real hordesman, I will get to be an honorary hordesman
    /// </summary>
    public int RubOffRadius { get; private set; }
    /// <summary>
    /// how often to recheck horde status (msec)
    /// </summary>
    public LogicFrameSpan UpdateRate { get; private set; }
    /// <summary>
    /// how close other units must be to us to count towards our horde-ness
    /// </summary>
    public int Radius { get; private set; }
    /// <summary>
    /// what KindOf's must match to count towards horde-ness
    /// </summary>
    public BitArray<ObjectKinds> KindOf { get; private set; } = new();
    /// <summary>
    /// do we only count allies towards horde status?
    /// </summary>
    public bool AlliesOnly { get; private set; }
    /// <summary>
    /// do we only count units of our exact same type towards horde status? (overrides kindof)
    /// </summary>
    public bool ExactMatch { get; private set; }
    /// <summary>
    /// how many units must be within Radius to grant us horde-ness
    /// </summary>
    public int Count { get; private set; }
    /// <summary>
    /// when horde-ing, grant us the HORDE bonus
    /// </summary>
    public WeaponBonusType Action { get; private set; }

    internal override BehaviorModule CreateModule(GameObject gameObject, IGameEngine gameEngine)
    {
        return new HordeUpdate(gameObject, gameEngine, this);
    }
}

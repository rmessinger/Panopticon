#nullable enable

using System;
using System.Collections.Generic;
using ImGuiNET;
using Panopticon.Content;
using Panopticon.Data.Ini;
using Panopticon.DataStructures;
using Panopticon.Mathematics;

namespace Panopticon.Logic.Object;

public sealed class HordeUpdate : UpdateModule
{
    private readonly HordeUpdateModuleData _moduleData;

    private bool _isInHorde;

    // Not persisted. True when the bonus bit and the decal written by the last AddToHorde are still in place.
    private bool _hordeEffectsCurrent;

    // Location of this module's entry in the horde neighbour index: -1 none, -2 overflow list, otherwise the grid cell.
    internal int IndexCell = -1;
    internal int IndexSlot;

    // Reused per update; cleared at the start of each query so no per-frame allocation occurs.
    private readonly List<GameObject> _nearby = new();
    private readonly List<HordeUpdate> _nearbyInConstraints = new();

    // Wake phases follow position tiles: neighbours share one pass frame, which keeps their quadtree queries
    // cache-local, and passes spread over the update period instead of spiking on one frame. A tile is eight
    // query radii wide so one pass covers the whole query footprint; the floor keeps tiny radii from
    // scattering a crowd. An XOR of odd prime products sends adjacent tiles to unrelated phases for any rate.
    private const int TileSideRadiusMultiplier = 8;
    private const int MinimumTileSide = 128;
    private const int TileXPrime = 73856093;
    private const int TileYPrime = 19349663;

    internal HordeUpdate(GameObject gameObject, IGameEngine gameEngine, HordeUpdateModuleData moduleData)
        : base(gameObject, gameEngine)
    {
        _moduleData = moduleData;
    }

    public override UpdateSleepTime Update()
    {
        if (GameEngine.Quadtree is HordeNeighbourQuadtree indexed)
        {
            UpdateFromIndex(indexed.Index);
        }
        else
        {
            UpdateFromQuadtree();
        }

        return UpdateSleepTime.Frames(NextDelay());
    }

    // The index holds the same entries as the quadtree query filtered by MatchesAlliance and MatchesType,
    // so both branches below mirror UpdateFromQuadtree.
    private void UpdateFromIndex(HordeNeighbourIndex index)
    {
        index.FindNeighbours(GameObject, _moduleData, _moduleData.Radius, _nearbyInConstraints);
        if (_nearbyInConstraints.Count >= _moduleData.Count - 1) // this list doesn't include us, but count does
        {
            foreach (var nearbyItem in _nearbyInConstraints)
            {
                nearbyItem.AddToHorde();
            }

            AddToHorde();
            return;
        }

        if (!_isInHorde)
        {
            return;
        }

        index.FindNeighbours(GameObject, _moduleData, _moduleData.RubOffRadius, _nearbyInConstraints);
        var nearbyRubOffInConstraints = 0;
        foreach (var candidate in _nearbyInConstraints)
        {
            if (candidate._isInHorde)
            {
                nearbyRubOffInConstraints++;
            }
        }

        if (nearbyRubOffInConstraints < _moduleData.Count - 1)
        {
            RemoveFromHorde();
        }
    }

    private void UpdateFromQuadtree()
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
    }

    /// <summary>
    /// Delay in [1, <see cref="HordeUpdateModuleData.UpdateRate"/>] to the next frame congruent to the tile phase.
    /// </summary>
    internal LogicFrameSpan NextDelay()
    {
        var rate = _moduleData.UpdateRate.Value;
        if (rate <= 1)
        {
            return _moduleData.UpdateRate;
        }

        var position = GameObject.Transform.Translation;
        var phase = TilePhase(position.X, position.Y, _moduleData.Radius, rate);
        var next = GameEngine.GameLogic.CurrentFrame.Value + 1;
        var offset = (phase + rate - next % rate) % rate;
        return new LogicFrameSpan(offset + 1);
    }

    /// <summary>
    /// Phase of the tile holding (<paramref name="x"/>, <paramref name="y"/>), in [0, <paramref name="rate"/>).
    /// </summary>
    internal static uint TilePhase(float x, float y, int radius, uint rate)
    {
        ArgumentOutOfRangeException.ThrowIfZero(rate);

        var tileSide = Math.Max(radius * TileSideRadiusMultiplier, MinimumTileSide);
        var tileX = (int)MathF.Floor(x / tileSide);
        var tileY = (int)MathF.Floor(y / tileSide);
        return ((uint)(tileX * TileXPrime) ^ (uint)(tileY * TileYPrime)) % rate;
    }

    private void AddToHorde()
    {
        if (_isInHorde && _hordeEffectsCurrent)
        {
            return;
        }

        _isInHorde = true;
        GameObject.Client?.SetTerrainDecal(GameObjectDecalType);
        GameObject.AddWeaponBonusType(_moduleData.Action);
        // Without a client no decal was applied, so a client attached later must still receive it.
        _hordeEffectsCurrent = GameObject.Client != null;
    }

    // Called by every writer of the bonus bit, the terrain decal or the nationalism state: GameObject.RemoveWeaponBonusType,
    // GameObject.Owner, Drawable.SetTerrainDecal, ArmorUpgrade.OnUpgrade, Player.AddUpgrade and HordeUpdate.Load.
    internal void InvalidateHordeEffects() => _hordeEffectsCurrent = false;

    private void RemoveFromHorde()
    {
        _hordeEffectsCurrent = false;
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

    internal static bool MatchesAlliance(GameObject gameObject, GameObject searcher, HordeUpdateModuleData moduleData)
    {
        return !moduleData.AlliesOnly || gameObject.Owner == searcher.Owner || gameObject.Owner.Allies.Contains(searcher.Owner);
    }

    internal static bool MatchesType(GameObject gameObject, GameObject searcher, HordeUpdateModuleData moduleData)
    {
        return moduleData.ExactMatch
            ? gameObject.Definition == searcher.Definition // if the definitions match, then we have everything we need
            : gameObject.FindBehavior<HordeUpdate>() != null && // otherwise, we need the horde update behavior
              gameObject.Definition.KindOf.Intersects(moduleData.KindOf); // and the kindof needs to match
    }

    internal override void Load(StatePersister reader)
    {
        reader.PersistVersion(1);

        reader.BeginObject("Base");
        base.Load(reader);
        reader.EndObject();

        reader.PersistBoolean(ref _isInHorde);

        reader.SkipUnknownBytes(1);

        _hordeEffectsCurrent = false;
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

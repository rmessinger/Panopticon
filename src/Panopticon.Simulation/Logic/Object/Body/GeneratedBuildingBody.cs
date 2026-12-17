#nullable enable

using System;
using System.Collections.Generic;
using System.Numerics;
using Panopticon.Simulation.GeneratedBuildings.Integrity;

namespace Panopticon.Logic.Object;

/// <summary>
/// Body of a generated building. It has no health pool: loads are routed into the building's structure, which collapses
/// section by section. The object is destroyed only when its last section collapses. A building without a structure
/// (package versions without one) takes no effect and never dies.
/// </summary>
public sealed class GeneratedBuildingBody : BodyModule
{
    private const byte StateVersion = 2;

    private readonly IGameEngine _engine;
    private string _sourceId = string.Empty;
    private BuildingIntegrityModel? _model;

    internal GeneratedBuildingBody(GameObject gameObject, IGameEngine gameEngine)
        : base(gameObject, gameEngine)
    {
        _engine = gameEngine;
    }

    /// <summary>Stable building identity, "SourceId/FeatureId". Persisted with the object.</summary>
    public string SourceId
    {
        get => _sourceId;
        internal set => _sourceId = value;
    }

    /// <summary>Overall structural state. Standing until a load reaches the structure.</summary>
    public GeneratedBuildingState IntegrityState => _model?.State ?? GeneratedBuildingState.Standing;

    /// <summary>Number of structural sections; zero when the building has no structure.</summary>
    public int IntegritySectionCount
    {
        get
        {
            if (_model is not null)
            {
                return _model.SectionCount;
            }

            return _engine.GameLogic.GeneratedBuildingIntegrity.TryGetStructure(_sourceId, out var registered) && registered is not null
                ? registered.Structure.Sections.Count
                : 0;
        }
    }

    /// <summary>State of one section, in package section order.</summary>
    public GeneratedSectionState GetSectionState(int sectionIndex)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(sectionIndex);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(sectionIndex, IntegritySectionCount);
        return _model?.SectionState(sectionIndex) ?? GeneratedSectionState.Standing;
    }

    /// <summary>Damage level of one standing section; Intact when the building has no structure.</summary>
    public GeneratedSectionDamageLevel GetSectionDamageLevel(int sectionIndex)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(sectionIndex);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(sectionIndex, IntegritySectionCount);
        return _model?.SectionDamageLevel(sectionIndex) ?? GeneratedSectionDamageLevel.Intact;
    }

    /// <summary>Identity of one section as named by the package; null when the building has no structure.</summary>
    public string? GetSectionId(int sectionIndex) => _model?.SectionId(sectionIndex);

    /// <summary>Raw damage is not a health number here: it is scaled, routed to the structure, and never reported back.</summary>
    public override float Health => 0.0f;

    /// <summary>Pristine while standing, Damaged while partial, Rubble once destroyed. Setting is ignored.</summary>
    public override BodyDamageType DamageState
    {
        get => IntegrityState switch
        {
            GeneratedBuildingState.Standing => BodyDamageType.Pristine,
            GeneratedBuildingState.Partial => BodyDamageType.Damaged,
            _ => BodyDamageType.Rubble,
        };
        set { }
    }

    internal GameObject BuildingObject => GameObject;

    // Pending structural steps: support refreshes and section evaluations.
    internal bool HasStepWork => _model is not null && _model.HasPendingWork;

    // Structural steps or damage-level changes waiting to be reported.
    internal bool HasIntegrityWork => _model is not null && (_model.HasPendingWork || _model.HasDamageLevelChanges);

    internal bool TryTakeDamageLevelChange(out int section, out GeneratedSectionDamageLevel previous, out GeneratedSectionDamageLevel current)
    {
        if (_model is not null)
        {
            return _model.TryTakeDamageLevelChange(out section, out previous, out current);
        }

        section = BuildingIntegrityModel.NoCollapse;
        previous = GeneratedSectionDamageLevel.Intact;
        current = GeneratedSectionDamageLevel.Intact;
        return false;
    }

    internal bool IsIntegrityDestroyed => _model?.IsDestroyed == true;

    internal string SectionIdOf(int sectionIndex) => _model?.SectionId(sectionIndex) ?? string.Empty;

    // Returns the section collapsed by this unit, or a negative value when none collapsed.
    internal int StepIntegrity() => _model?.Step() ?? BuildingIntegrityModel.NoCollapse;

    public override DamageInfoOutput AttemptDamage(in DamageInfoInput damageInput)
    {
        if (damageInput.DamageType == DamageType.Healing)
        {
            return AttemptHealing(damageInput);
        }

        var integrity = _engine.GameLogic.GeneratedBuildingIntegrity;
        if (!integrity.TryGetStructure(_sourceId, out var registered) || registered is null || IsIntegrityDestroyed)
        {
            return new DamageInfoOutput { NoEffect = true };
        }

        var amount = damageInput.Amount * GeneratedBuildingDamageScale.Scale(damageInput.DamageType, registered.Structure.MaterialClass);
        if (!(amount > 0f))
        {
            return new DamageInfoOutput { NoEffect = true };
        }

        _model ??= integrity.CreateModel(_sourceId);
        if (_model is null)
        {
            return new DamageInfoOutput { NoEffect = true };
        }

        var source = SourcePosition(damageInput.SourceID);
        var impact = damageInput.ImpactPosition ?? (source is { } sourcePoint ? NearestPointOfBox(sourcePoint) : BoxMidHeight());
        _model.ApplyLoad(amount, impact, source, damageInput.ShockWaveRadius);
        if (HasIntegrityWork)
        {
            integrity.Activate(this);
        }

        return new DamageInfoOutput { NoEffect = true };
    }

    public override DamageInfoOutput AttemptHealing(in DamageInfoInput damageInput) => new() { NoEffect = true };

    public override float EstimateDamage(in DamageInfoInput damageInput) => 0.0f;

    public override void SetAflame(bool setting) { }

    public override void OnVeterancyLevelChanged(VeterancyLevel oldLevel, VeterancyLevel newLevel, bool provideFeedback) { }

    public override void SetArmorSetFlag(ArmorSetCondition armorSetType) { }

    public override void ClearArmorSetFlag(ArmorSetCondition armorSetType) { }

    public override bool TestArmorSetFlag(ArmorSetCondition armorSetType) => false;

    public override void InternalChangeHealth(float delta) { }

    internal override void Load(StatePersister reader)
    {
        var version = reader.PersistVersion(StateVersion);

        reader.BeginObject("Base");
        base.Load(reader);
        reader.EndObject();

        reader.PersistAsciiString(ref _sourceId);
        if (version < 2)
        {
            // Version 1 recorded every hit and nothing else. The records are read and dropped; strengths start full.
            var legacyHits = new List<GeneratedBuildingHit>();
            reader.PersistListWithUInt32Count(legacyHits, GeneratedBuildingHit.Persist, "Hits");
        }
        else
        {
            PersistIntegrity(reader);
        }

        // Geometry is persisted before modules, so the restored box can replace the definition's default collider.
        if (reader.Mode == StatePersistMode.Read)
        {
            GameObject.RebuildColliders();
            if (HasIntegrityWork)
            {
                _engine.GameLogic.GeneratedBuildingIntegrity.Activate(this);
            }
        }
    }

    private void PersistIntegrity(StatePersister reader)
    {
        var hasModel = _model is not null;
        reader.PersistBoolean(ref hasModel, "HasIntegrityState");
        if (!hasModel)
        {
            return;
        }

        if (reader.Mode == StatePersistMode.Read)
        {
            _model = _engine.GameLogic.GeneratedBuildingIntegrity.CreateModel(_sourceId) ?? throw new InvalidStateException();
        }

        _model!.Persist(reader);
    }

    private Vector3? SourcePosition(ObjectId sourceId)
    {
        if (!sourceId.IsValid)
        {
            return null;
        }

        var source = _engine.GameLogic.GetObjectById(sourceId);
        return source is null || source.IsDestroyed ? null : source.Translation;
    }

    // Nearest point of the fitted box (local X along the length, Y along the width, Z from base to top) to a world point.
    private Vector3 NearestPointOfBox(Vector3 point)
    {
        var shape = GameObject.Geometry.Shapes[0];
        var rotation = GameObject.Transform.Rotation;
        var local = Vector3.Transform(point - GameObject.Translation, Quaternion.Inverse(rotation));
        var clamped = new Vector3(
            Math.Clamp(local.X, -shape.MajorRadius, shape.MajorRadius),
            Math.Clamp(local.Y, -shape.MinorRadius, shape.MinorRadius),
            Math.Clamp(local.Z, 0f, shape.Height));
        return GameObject.Translation + Vector3.Transform(clamped, rotation);
    }

    private Vector3 BoxMidHeight() => GameObject.Translation + new Vector3(0f, 0f, GameObject.Geometry.Shapes[0].Height * 0.5f);
}

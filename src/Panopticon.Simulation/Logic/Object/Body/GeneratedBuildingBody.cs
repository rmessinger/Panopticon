#nullable enable

using System.Collections.Generic;
using System.Numerics;

namespace Panopticon.Logic.Object;

/// <summary>
/// Body of a generated building. It has no health pool: each hit is recorded with its impact
/// position and otherwise ignored, so the object never dies. WP1166 replaces this module.
/// </summary>
public sealed class GeneratedBuildingBody : BodyModule
{
    private readonly List<GeneratedBuildingHit> _hits = new();
    private string _sourceId = string.Empty;

    internal GeneratedBuildingBody(GameObject gameObject, IGameEngine gameEngine)
        : base(gameObject, gameEngine)
    {
    }

    /// <summary>Stable building identity, "SourceId/FeatureId". Persisted with the object.</summary>
    public string SourceId
    {
        get => _sourceId;
        internal set => _sourceId = value;
    }

    public IReadOnlyList<GeneratedBuildingHit> Hits => _hits;

    public override float Health => 0.0f;

    public override BodyDamageType DamageState
    {
        get => BodyDamageType.Pristine;
        set { }
    }

    public override DamageInfoOutput AttemptDamage(in DamageInfoInput damageInput)
    {
        if (damageInput.DamageType == DamageType.Healing)
        {
            return AttemptHealing(damageInput);
        }

        _hits.Add(new GeneratedBuildingHit(damageInput.ImpactPosition, damageInput.Amount, damageInput.DamageType));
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
        reader.PersistVersion(1);

        reader.BeginObject("Base");
        base.Load(reader);
        reader.EndObject();

        reader.PersistAsciiString(ref _sourceId);
        reader.PersistListWithUInt32Count(_hits, GeneratedBuildingHit.Persist, "Hits");

        // Geometry is persisted before modules, so the restored box can replace the definition's default collider.
        if (reader.Mode == StatePersistMode.Read)
        {
            GameObject.RebuildColliders();
        }
    }
}

#nullable enable

using System.Numerics;

namespace Panopticon.Logic.Object;

/// <summary>One damage event recorded by <see cref="GeneratedBuildingBody"/>. Null impact means the source gave no position.</summary>
public readonly record struct GeneratedBuildingHit(Vector3? ImpactPosition, float Amount, DamageType DamageType)
{
    internal static void Persist(StatePersister persister, ref GeneratedBuildingHit hit)
    {
        var hasImpact = hit.ImpactPosition.HasValue;
        persister.PersistBoolean(ref hasImpact, "HasImpactPosition");

        var impact = hit.ImpactPosition ?? Vector3.Zero;
        persister.PersistLengthVector3(ref impact, "ImpactPosition");

        var amount = hit.Amount;
        persister.PersistSingle(ref amount, "Amount");

        var damageType = hit.DamageType;
        persister.PersistEnum(ref damageType, "DamageType");

        hit = new GeneratedBuildingHit(hasImpact ? impact : null, amount, damageType);
    }
}

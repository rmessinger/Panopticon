#nullable enable

using System.Numerics;

namespace Panopticon.Logic.Object;

/// <summary>
/// Version 1 record of <see cref="GeneratedBuildingBody"/> damage. Read only, to skip the list in version 1 saves;
/// version 2 saves do not write it. Null impact means the source gave no position.
/// </summary>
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

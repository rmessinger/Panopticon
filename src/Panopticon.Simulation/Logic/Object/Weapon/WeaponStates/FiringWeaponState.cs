using System;
using System.Numerics;
using Panopticon.FX;

namespace Panopticon.Logic.Object;

internal sealed class FiringWeaponState : FixedDurationWeaponState
{
    protected override RangeDuration Duration => Context.Weapon.Template.FiringDuration;

    public FiringWeaponState(WeaponStateContext context)
        : base(context)
    {
    }

    protected override ModelConditionFlag[] GetModelConditionFlags(int weaponIndex) =>
        new[]
        {
            ModelConditionFlagUtility.GetFiringFlag(weaponIndex),
            ModelConditionFlagUtility.GetFiringOrPreAttackFlag(weaponIndex),
            ModelConditionFlagUtility.GetFiringOrReloadingFlag(weaponIndex)
        };

    protected override void OnEnterStateImpl()
    {
        base.OnEnterStateImpl();

        if (Context.Weapon.UsesClip)
        {
            Context.Weapon.CurrentRounds--;
        }

        Context.GameEngine.AudioSystem.PlayAudioEvent(
            Context.Weapon.Template.FireSound?.Value);

        var weaponEffectExecutionContext = new WeaponEffectExecutionContext(Context.Weapon, Context.GameEngine);
        foreach (var nugget in Context.Weapon.Template.Nuggets)
        {
            // Projectile weapons carry their damage and crater nuggets on the projectile's warhead,
            // which executes them at detonation (see ProjectileNugget). Executing them
            // here as well would damage the target at launch, playing the impact effect
            // before the projectile has left the muzzle.
            if (Context.Weapon.Template.DeliversDamageViaProjectile && nugget is DamageNugget or CraterNugget)
            {
                continue;
            }

            nugget.Execute(weaponEffectExecutionContext);
        }

        TriggerWeaponFireFX();
    }

    private void TriggerWeaponFireFX()
    {
        var fireFXTransform = Context.GameObject.Client.GetWeaponFireFXBoneTransform(
            Context.Weapon.Slot,
            Context.Weapon.WeaponIndex);
        if (fireFXTransform == null)
        {
            return;
        }

        var fireFXListData = Context.Weapon.Template.FireFX?.Value;
        if (fireFXListData == null)
        {
            return;
        }

        Matrix4x4.Decompose(
            fireFXTransform.Value,
            out _,
            out var rotation,
            out var translation);

        fireFXListData.Execute(
            new FXListExecutionContext(
                rotation,
                translation,
                Context.GameEngine));
    }

    public override WeaponState? GetNextState()
    {
        if (!Context.Weapon.HasValidTarget)
        {
            return WeaponState.Inactive;
        }

        if (IsTimeToExitState())
        {
            return WeaponState.IdleAfterFiring;
        }

        return null;
    }
}

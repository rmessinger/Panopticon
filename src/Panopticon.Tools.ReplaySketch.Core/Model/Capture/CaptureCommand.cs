using System.Text.Json.Serialization;

namespace Panopticon.Tools.ReplaySketch.Model.Capture;

/// <summary>
/// A scripted action executed before the simulation tick of its capture-relative logic frame,
/// in declaration order. Concrete types are discriminated by the JSON <c>Type</c> property.
/// </summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "Type")]
[JsonDerivedType(typeof(CaptureAttackCommand), "Attack")]
[JsonDerivedType(typeof(CaptureConstructCommand), "Construct")]
[JsonDerivedType(typeof(CaptureApplyImpulseCommand), "ApplyImpulse")]
[JsonDerivedType(typeof(CaptureMoveCommand), "Move")]
[JsonDerivedType(typeof(CaptureGrantUpgradeCommand), "GrantUpgrade")]
[JsonDerivedType(typeof(CaptureWeaponImpactCommand), "WeaponImpact")]
public abstract class CaptureCommand
{
    /// <summary>Capture-relative logic frame to execute on; 0 is the first captured tick.</summary>
    public int Frame { get; set; } = 0;

    /// <summary>
    /// Actor ID whose finished death animation becomes frame 0 for <see cref="Frame"/>, which must
    /// then be at least 1. Empty keeps <see cref="Frame"/> capture-relative.
    /// </summary>
    public string AfterDeathOf { get; set; } = "";

    /// <summary>The frame the runner starts the command on, counted like <see cref="Frame"/>.</summary>
    [JsonIgnore]
    public virtual int StartFrame => Frame;

    public abstract string Describe();
}

/// <summary>
/// Commands the source actor's weapon directly (an AttackObject order would move the actor and
/// drift the framing). The weapon keeps its target until it dies.
/// </summary>
public sealed class CaptureAttackCommand : CaptureCommand
{
    public string SourceActorId { get; set; } = "";

    public string TargetActorId { get; set; } = "";

    /// <summary>
    /// Optional weapon template name (e.g. a non-primary slot weapon like the Humvee's TOW).
    /// Empty uses the actor's current weapon.
    /// </summary>
    public string WeaponName { get; set; } = "";

    /// <summary>
    /// Fire even when the target is outside the weapon's range, so the attacker can stand out of a
    /// wide shot. The weapon keeps this for the rest of the run.
    /// </summary>
    public bool IgnoreRange { get; set; } = false;

    public override string Describe() => $"Attack {SourceActorId} -> {TargetActorId}"
        + (string.IsNullOrWhiteSpace(WeaponName) ? "" : $" with {WeaponName}");
}

/// <summary>
/// Places a building through the real engine build order: the builder is verified to have a
/// builder AI, funds are verified, exactly that builder is selected, and
/// <c>Order.CreateBuildObject</c> is dispatched. The synchronously created building object is
/// bound to <see cref="ResultActorId"/> and tracked from then on.
/// </summary>
public sealed class CaptureConstructCommand : CaptureCommand
{
    public string BuilderActorId { get; set; } = "";

    public string BuildingDefinition { get; set; } = "";

    public float X { get; set; }

    public float Y { get; set; }

    /// <summary>Building facing in degrees.</summary>
    public float FacingDegrees { get; set; } = 0f;

    /// <summary>Stable actor ID assigned to the created building. Must not collide with existing IDs.</summary>
    public string ResultActorId { get; set; } = "";

    public override string Describe() => $"Construct {BuildingDefinition} by {BuilderActorId} as {ResultActorId}";
}

/// <summary>
/// Applies a mass-independent velocity change to an actor with physics:
/// <c>ApplyForce(DeltaVelocity * Mass)</c>, so the resulting velocity delta is the configured
/// value regardless of the actor's mass.
/// </summary>
public sealed class CaptureApplyImpulseCommand : CaptureCommand
{
    public string ActorId { get; set; } = "";

    public float DeltaVelocityX { get; set; }

    public float DeltaVelocityY { get; set; }

    public float DeltaVelocityZ { get; set; }

    public override string Describe() =>
        $"ApplyImpulse {ActorId} ({DeltaVelocityX:0.##}, {DeltaVelocityY:0.##}, {DeltaVelocityZ:0.##})";
}

/// <summary>
/// Issues a normal move order (pathfinded through <see cref="AIUpdate.SetTargetPoint"/>), so the
/// actor locomotes for real: the MOVING condition flag raises on dispatch and clears on arrival.
/// </summary>
public sealed class CaptureMoveCommand : CaptureCommand
{
    public string ActorId { get; set; } = "";

    public float X { get; set; }

    public float Y { get; set; }

    public override string Describe() => $"Move {ActorId} to ({X:0.#}, {Y:0.#})";
}

/// <summary>
/// Grants an upgrade (research) to the actor's owner: player upgrades flip weapon sets (e.g.
/// the Humvee's TOW, the Scorpion's missile), object upgrades change the unit itself.
/// </summary>
public sealed class CaptureGrantUpgradeCommand : CaptureCommand
{
    public string ActorId { get; set; } = "";

    public string UpgradeName { get; set; } = "";

    public override string Describe() => $"GrantUpgrade {UpgradeName} to {ActorId}";
}

/// <summary>
/// Detonates one round of a projectile weapon on the ground at an actor's position, with the
/// weapon's own damage, crater, and detonation FX, on <see cref="CaptureCommand.Frame"/>. Nothing is
/// visible before the impact unless <see cref="DiveFrames"/> is set. Once an
/// <see cref="CaptureCommand.AfterDeathOf"/> actor finishes dying, impacts on it land at the centre
/// of its corpse.
/// </summary>
public sealed class CaptureWeaponImpactCommand : CaptureCommand
{
    public string TargetActorId { get; set; } = "";

    public string WeaponName { get; set; } = "";

    /// <summary>
    /// Shows the projectile for this many frames before the impact, falling in a straight line at
    /// <see cref="DiveSpeed"/>; 0 shows none. The dive starts in mid-air, so use enough frames to
    /// start it out of view.
    /// </summary>
    public int DiveFrames { get; set; } = 0;

    /// <summary>Speed of the dive in metres per second.</summary>
    public float DiveSpeed { get; set; } = 0f;

    /// <summary>Compass direction the dive travels toward, in the same degrees as an actor's facing.</summary>
    public float DiveHeadingDegrees { get; set; } = 0f;

    /// <summary>How far below the horizon the dive points; 90 is straight down.</summary>
    public float DiveAngleDegrees { get; set; } = 45f;

    public override int StartFrame => Frame - DiveFrames;

    public override string Describe() => $"WeaponImpact {WeaponName} on {TargetActorId}";
}

#nullable enable

using System;
using Panopticon.Graphics;
using Panopticon.Gui.ControlBar;
using Panopticon.Logic.Orders;

namespace Panopticon.Logic.OrderGenerators;

// Single policy-aware source for hover-context cursor names. Legacy returns the original Generals
// names; Enhanced returns canonical names resolved from the built-in embedded art set.
// these are all of the cursors listed in the Mouse.ini files
public static class Cursors
{
    // enhanced canonical names (EnhancedCursorFileSystem resolves these as <name>.ani)
    public const string EnhancedPointer = "pointer";
    public const string EnhancedSelect = "select";
    public const string EnhancedMove = "move";
    public const string EnhancedNoAction = "no-action";
    public const string EnhancedAttack = "attack";
    public const string EnhancedAttackMove = "attack-move";
    public const string EnhancedForceAttack = "force-attack";
    public const string EnhancedGuard = "guard";
    public const string EnhancedEnter = "enter";
    public const string EnhancedRepair = "repair";
    public const string EnhancedCapture = "capture";
    public const string EnhancedGather = "gather";
    public const string EnhancedSell = "sell";
    public const string EnhancedRally = "rally";
    public const string EnhancedWaypoint = "waypoint";
    public const string EnhancedPlaceValid = "place-valid";
    public const string EnhancedPlaceInvalid = "place-invalid";
    public const string EnhancedAbilityValid = "ability-valid";
    public const string EnhancedAbilityInvalid = "ability-invalid";
    public const string EnhancedMinimap = "minimap";

    /// <summary>Directional prefix; the direction index is appended as <c>scroll0</c> through <c>scroll7</c>.</summary>
    public const string EnhancedScroll = "scroll";

    // generals
    private const string Normal = "Normal"; // standard cursor // bfme ini comment: ; "Normal" is not quite correct, as it shouldn't ever be used.  Just seems to be a spare entry. :P - MDC
    private const string Arrow = "Arrow"; // also standard cursor
    private const string Scroll = "Scroll"; // prefix for sccscroll0-7 - used when right-click scrolling
    private const string Target = "Target"; // todo: what is this?
    private const string Move = "Move"; // unit move to location
    private const string AttackMove = "AttackMove"; // attack move ability
    private const string AttackObj = "AttackObj"; // attack an object
    private const string ForceAttackObj = "ForceAttackObj"; // force attack an object
    private const string ForceAttackGround = "ForceAttackGround"; // force attack the ground
    private const string Select = "Select"; // select a unit
    private const string GenericInvalid = "GenericInvalid"; // invalid cursor when no other cursor applies?
    private const string EnterFriendly = "EnterFriendly"; // garrison building, enter transport, etc
    private const string EnterAggressive = "EnterAggressive"; // combat drop
    private const string CaptureBuilding = "CaptureBuilding"; // ranger/rebel/red guard capture
    private const string SnipeVehicle = "SnipeVehicle"; // kell snipe vehicle
    private const string FireBomb = "FireBomb"; // "hidden" special power in generals
    private const string Defector = "Defector"; // "hidden" special power in generals
    private const string LaserGuidedMissiles = "LaserGuidedMissiles"; // usa missile defender ability
    private const string TankHunterTntAttack = "TankHunterTNTAttack"; // china tank hunter ability
    private const string StabAttack = "StabAttack"; // colonel burton ability
    private const string Hack = "Hack"; // black lotus/hacker ability
    private const string StabAttackInvalid = "StabAttackInvalid"; // colonel burton ability (invalid)
    private const string PlaceRemoteCharge = "PlaceRemoteCharge"; // colonel burton ability
    private const string PlaceTimedCharge = "PlaceTimedCharge"; // colonel burton ability
    private const string PlaceChargeInvalid = "PlaceChargeInvalid"; // colonel burton ability (invalid)
    private const string SetRallyPoint = "SetRallyPoint"; // set a rally point for a building
    private const string Dock = "Dock"; // todo: what is this? uses Enter cursor icon
    private const string GetRepaired = "GetRepaired"; // send vehicle back to war factory to repair
    private const string GetHealed = "GetHealed"; // todo: what is this?
    private const string DoRepair = "DoRepair"; // dozer repair structure
    private const string ResumeConstruction = "ResumeConstruction"; // dozer resume construction of incomplete structure
    private const string FireFlame = "FireFlame"; // dragon tank ability
    private const string PlaceBeacon = "PlaceBeacon"; // place beacon in multiplayer game
    private const string DisguiseAsVehicle = "DisguiseAsVehicle"; // bomb truck ability
    private const string Waypoint = "Waypoint"; // add new pathing waypoint
    private const string OutRange = "OutRange"; // todo: what is this?
    private const string ParticleUplinkCannon = "ParticleUplinkCannon"; // particle cannon ability

    // bfme
    private const string Axe = "Axe";
    private const string EvilAbilityObj = "EvilAbilityObj";
    private const string LightPointParticle = "LightPointParticle";
    private const string LivingWorldZoom = "LivingWorldZoom";
    private const string WeaponUpgrade = "WeaponUpgrade";
    private const string ArmorUpgrade = "ArmorUpgrade";
    private const string JoinHorde = "JoinHorde";
    private const string Beam = "Beam";
    private const string Bombard = "Bombard";
    private const string PickUp = "PickUp";

    // bfme2
    private const string SendToDeath = "SendToDeath";
    private const string DeliverRing = "DeliverRing";
    private const string Patrol = "Patrol";

    /// <summary>The pointer used when nothing is selected or hovered.</summary>
    public static string PointerForPolicy(CursorMappingPolicy policy)
    {
        return policy == CursorMappingPolicy.Enhanced ? EnhancedPointer : Arrow;
    }

    /// <summary>The directional prefix for edge and right-click scrolling; append the direction index.</summary>
    public static string ScrollForPolicy(CursorMappingPolicy policy)
    {
        return policy == CursorMappingPolicy.Enhanced ? EnhancedScroll : Scroll;
    }

    /// <summary>
    /// Gets the cursor that should be used for a given order. This does not work for special powers, which have their own cursors.
    /// <paramref name="forceFire"/> (Ctrl held) selects the force-attack cursor for <see cref="OrderType.AttackObject"/> under Enhanced.
    /// </summary>
    public static string CursorForOrder(OrderType? orderType, CursorMappingPolicy policy = CursorMappingPolicy.Legacy, bool forceFire = false)
    {
        return policy == CursorMappingPolicy.Enhanced
            ? EnhancedCursorForOrder(orderType, forceFire)
            : LegacyCursorForOrder(orderType);
    }

    /// <summary>
    /// Cursor for a command-button mode or command. Returns null when the command has no cursor hook.
    /// </summary>
    public static string? CursorForCommand(CommandType commandType, CursorMappingPolicy policy, bool isValid = true)
    {
        if (policy != CursorMappingPolicy.Enhanced)
        {
            return null;
        }

        return commandType switch
        {
            CommandType.Guard or CommandType.GuardWithoutPursuit or CommandType.GuardFlyingUnitsOnly => isValid ? EnhancedGuard : EnhancedNoAction,
            CommandType.Sell => isValid ? EnhancedSell : EnhancedNoAction,
            CommandType.AttackMove => isValid ? EnhancedAttackMove : EnhancedNoAction,
            CommandType.SetRallyPoint => isValid ? EnhancedRally : EnhancedNoAction,
            _ => null,
        };
    }

    /// <summary>Cursor for structure placement. Legacy has no placement cursor and returns null.</summary>
    public static string? CursorForPlacement(bool isValid, CursorMappingPolicy policy)
    {
        if (policy != CursorMappingPolicy.Enhanced)
        {
            return null;
        }

        return isValid ? EnhancedPlaceValid : EnhancedPlaceInvalid;
    }

    /// <summary>
    /// Cursor for special-power targeting. Legacy returns the raw INI names. Enhanced maps capture, enter,
    /// move, and guard names to their own cursors, and every other power to the ability cursors.
    /// </summary>
    public static string? CursorForSpecialPower(string? cursorName, string? invalidCursorName, bool isValid, CursorMappingPolicy policy)
    {
        if (policy != CursorMappingPolicy.Enhanced)
        {
            return isValid ? cursorName : invalidCursorName;
        }

        if (string.Equals(cursorName, CaptureBuilding, StringComparison.OrdinalIgnoreCase))
        {
            return isValid ? EnhancedCapture : EnhancedNoAction;
        }

        if (!isValid)
        {
            return EnhancedAbilityInvalid;
        }

        return (cursorName ?? string.Empty).ToLowerInvariant() switch
        {
            "enterfriendly" or "enteraggressive" => EnhancedEnter,
            "move" => EnhancedMove,
            "guard" => EnhancedGuard,
            _ => EnhancedAbilityValid,
        };
    }

    /// <summary>
    /// Cursor over the minimap or radar. Under Enhanced an active attack-move or special-power generator
    /// takes precedence, then selected units show the move cursor, and otherwise the minimap cursor is used.
    /// </summary>
    public static string CursorForMinimap(bool hasSelectedUnits, CursorMappingPolicy policy, IOrderGenerator? activeGenerator = null)
    {
        if (policy != CursorMappingPolicy.Enhanced)
        {
            return Arrow;
        }

        if (activeGenerator is AttackMoveOrderGenerator)
        {
            return EnhancedAttackMove;
        }

        if (activeGenerator is SpecialPowerOrderGenerator)
        {
            return EnhancedAbilityValid;
        }

        return hasSelectedUnits ? EnhancedMove : EnhancedMinimap;
    }

    private static string EnhancedCursorForOrder(OrderType? orderType, bool forceFire)
    {
        return orderType switch
        {
            OrderType.Zero => EnhancedPointer,
            OrderType.SetSelection => EnhancedSelect,
            OrderType.MoveTo => EnhancedMove,
            OrderType.AttackObject when forceFire => EnhancedForceAttack,
            OrderType.AttackObject => EnhancedAttack,
            OrderType.AttackMove => EnhancedAttackMove,
            OrderType.ForceAttackObject => EnhancedForceAttack,
            OrderType.ForceAttackGround => EnhancedForceAttack,
            OrderType.Enter => EnhancedEnter,
            OrderType.RepairStructure => EnhancedRepair,
            OrderType.ResumeBuild => EnhancedRepair,
            OrderType.RepairVehicle => EnhancedRepair,
            OrderType.GatherDumpSupplies => EnhancedGather,
            OrderType.SetRallyPoint => EnhancedRally,
            OrderType.AddWaypoint => EnhancedWaypoint,
            OrderType.DirectParticleCannon => EnhancedAbilityValid,
            _ => EnhancedNoAction,
        };
    }

    private static string LegacyCursorForOrder(OrderType? orderType)
    {
        return orderType switch
        {
            OrderType.Zero => Arrow,
            // Keep the plain arrow when merely hovering a selectable object; Scene25D draws a
            // screen-space outline around the pointer instead of switching cursor shape.
            OrderType.SetSelection => Arrow,
            OrderType.SetRallyPoint => SetRallyPoint,
            OrderType.AttackObject => AttackObj,
            OrderType.ForceAttackObject => ForceAttackObj,
            OrderType.ForceAttackGround => ForceAttackGround,
            OrderType.RepairVehicle => GetRepaired,
            OrderType.ResumeBuild => ResumeConstruction,
            OrderType.RepairStructure => DoRepair,
            OrderType.Enter => EnterFriendly,
            OrderType.GatherDumpSupplies => EnterFriendly,
            OrderType.MoveTo => Move,
            OrderType.AttackMove => AttackMove,
            OrderType.AddWaypoint => Waypoint,
            OrderType.DirectParticleCannon => ParticleUplinkCannon,
            _ => GenericInvalid,
        };
    }
}

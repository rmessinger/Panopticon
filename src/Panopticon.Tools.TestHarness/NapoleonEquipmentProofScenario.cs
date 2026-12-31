using System.IO;
using System.Linq;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.Warscape;
using Panopticon.Data;
using Panopticon.Settings;

namespace Panopticon.Tools.TestHarness;

/// <summary>
/// Opt-in headless equipment proof of the NAPOLEON French fusilier (<c>Inf_Line_French_Fusiliers</c>, faction <c>france</c>,
/// seed 1): primary weapon and the themed equipment attached, captured from the bind, item, rear, and squad views. Shared
/// core: <see cref="WarscapeEquipmentProof"/>. Output: <c>artifacts/proofs/c13f/&lt;stamp&gt;-napoleon/</c>.
/// </summary>
/// <remarks>
/// Requires <c>NAPOLEON_TOTAL_WAR_PATH</c> and the Generals install (the Game host). <c>EMPIRE_TOTAL_WAR_PATH</c> must be unset.
/// </remarks>
internal static class NapoleonEquipmentProofScenario
{
    internal const string Unit = "Inf_Line_French_Fusiliers";
    internal const string Faction = "france";

    private const int Seed = 1;
    private const string PrimarySlot = "equipment_primary_weapon";

    private static readonly WarscapeEquipmentProof.EquipmentProofTitle Title = new(
        Slug: "napoleon",
        Label: "NAPOLEON",
        DataVariable: "NAPOLEON_TOTAL_WAR_PATH",
        OtherVariable: "EMPIRE_TOTAL_WAR_PATH",
        Unit: Unit,
        Seed: Seed,
        Compose: Compose);

    /// <summary>Runs every topic. Returns 0 when every check passes, 1 for a setup error, 5 when a check fails.</summary>
    public static int Run(GameInstallation installation, TestHarnessConfig config, ITestHarnessReporter reporter)
    {
        return WarscapeEquipmentProof.Run(installation, config, reporter, Title);
    }

    private static WarscapeEquipmentProof.EquipmentFigure Compose(
        WarscapeAnimatedProof.Session session,
        ExternalImportDiagnostics diagnostics,
        int index)
    {
        var composer = new NapoleonSoldierComposer(session.Packs, diagnostics);
        NapoleonComposedSoldier composed = composer.Compose(Unit, Faction, index, Seed, attachWeapon: true, attachEquipment: true);
        var binding = composed.Binding;
        var picks = composed.Picks
            .Select(pick => $"pick slot '{pick.Slot}' choice {pick.ChoiceIndex} mesh '{pick.MeshPath}' tinted {pick.Tinted}.")
            .Concat(composed.EmptySlots.Select(slot => $"slot '{slot}' has no part choices."))
            .ToList();
        WarscapeEquipmentProof.EquipmentWeapon? weapon = null;
        var weaponLine = "weapon none.";
        if (composed.Weapon is { } picked)
        {
            weapon = new WarscapeEquipmentProof.EquipmentWeapon(PrimarySlot, picked.Name, picked.Name, picked.PartName, picked.Bone);
            weaponLine = $"weapon '{picked.Name}' part '{picked.PartName}' bone {picked.Bone}.";
        }

        var signature = string.Join(";", composed.Picks.Select(pick => pick.Slot + ":" + pick.ChoiceIndex))
            + "#" + (weapon?.Item ?? "none")
            + "#" + string.Join(";", composed.EquipmentPicks.Where(pick => pick.Attached).Select(pick => pick.Name));
        var figure = new WarscapeAnimatedProof.ProofFigure(
            composed.Model,
            binding,
            ClipPath(binding.Idle, "idle"),
            ClipPath(binding.March, "march"),
            picks,
            weaponLine,
            weapon?.SubObjectName,
            signature);
        return new WarscapeEquipmentProof.EquipmentFigure(figure, weapon, composed.EquipmentPicks);
    }

    /// <summary>The first bound clip of a slot. A slot with no bound clip fails the unit's composition.</summary>
    private static string ClipPath(ClipSlotBinding slot, string name)
    {
        if (slot.Variants.Count == 0)
        {
            throw new InvalidDataException($"unit '{Unit}' has no bound {name} clip.");
        }

        return slot.Variants[0].File.Path;
    }
}

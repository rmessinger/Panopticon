using System.IO;
using System.Linq;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.Warscape;
using Panopticon.Data;

namespace Panopticon.Tools.TestHarness;

/// <summary>
/// Opt-in headless proof of the animated NAPOLEON French fusilier (<c>Inf_Line_French_Fusiliers</c>, faction <c>france</c>,
/// seed 1): composed parts, the primary-weapon musket, and the bound idle and march clips. The topics and checks are shared
/// with the EMPIRE proof in <see cref="WarscapeAnimatedProof"/>. This file supplies the NAPOLEON composer and the clip paths
/// taken from the binding. Output: <c>artifacts/proofs/c13d/&lt;stamp&gt;-napoleon/</c>, with one <c>hashes.tsv</c> per run.
/// </summary>
/// <remarks>
/// Requires <c>NAPOLEON_TOTAL_WAR_PATH</c> and the Generals install (the scale ranger). <c>EMPIRE_TOTAL_WAR_PATH</c> must be unset.
/// </remarks>
internal static class NapoleonAnimatedProofScenario
{
    internal const string Unit = "Inf_Line_French_Fusiliers";
    internal const string Faction = "france";

    private const int Seed = 1;

    private static readonly WarscapeAnimatedProof.ProofTitle Title = new(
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
        return WarscapeAnimatedProof.Run(installation, config, reporter, Title);
    }

    private static WarscapeAnimatedProof.ProofFigure Compose(
        WarscapeAnimatedProof.Session session,
        ExternalImportDiagnostics diagnostics,
        int index,
        bool attachWeapon)
    {
        var composer = new NapoleonSoldierComposer(session.Packs, diagnostics);
        NapoleonComposedSoldier composed = composer.Compose(Unit, Faction, index, Seed, attachWeapon);
        var binding = composed.Binding;
        var picks = composed.Picks
            .Select(pick => $"pick slot '{pick.Slot}' choice {pick.ChoiceIndex} mesh '{pick.MeshPath}' tinted {pick.Tinted}.")
            .Concat(composed.EmptySlots.Select(slot => $"slot '{slot}' has no part choices."))
            .ToList();
        var weaponLine = composed.Weapon is null
            ? "weapon none."
            : $"weapon '{composed.Weapon.Name}' part '{composed.Weapon.PartName}' bone {composed.Weapon.Bone}.";
        var signature = string.Join(";", composed.Picks.Select(pick => pick.Slot + ":" + pick.ChoiceIndex))
            + "#" + (composed.Weapon?.Name ?? "none");
        return new WarscapeAnimatedProof.ProofFigure(
            composed.Model,
            binding,
            ClipPath(binding.Idle, "idle"),
            ClipPath(binding.March, "march"),
            picks,
            weaponLine,
            composed.Weapon?.Name,
            signature);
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

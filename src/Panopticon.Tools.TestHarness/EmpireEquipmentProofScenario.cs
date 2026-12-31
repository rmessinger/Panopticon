using System;
using System.Collections.Generic;
using System.Linq;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.Warscape;
using Panopticon.Data;
using Panopticon.Settings;

namespace Panopticon.Tools.TestHarness;

/// <summary>
/// Opt-in headless equipment proof of the EMPIRE soldier (<c>euro_line_infantry</c>, seed 1): primary weapon and the themed
/// equipment attached, captured from the bind, item, rear, and squad views. Shared core: <see cref="WarscapeEquipmentProof"/>.
/// Output: <c>artifacts/proofs/c13f/&lt;stamp&gt;-empire/</c>.
/// </summary>
/// <remarks>
/// Requires <c>EMPIRE_TOTAL_WAR_PATH</c> and the Generals install (the Game host). <c>NAPOLEON_TOTAL_WAR_PATH</c> must be unset.
/// </remarks>
internal static class EmpireEquipmentProofScenario
{
    internal const string Unit = "euro_line_infantry";

    private const int Seed = 1;
    private const string Faction = "britain";
    private const string PrimarySlot = "primary_weapon";
    private const string IdlePath = "animations/men/musket/mus_stand_trained/mus_t_idle_1.anim";
    private const string MarchPath = "animations/men/musket/mus_trained_locomotion/mus_t_walk_100.anim";

    private static readonly WarscapeEquipmentProof.EquipmentProofTitle Title = new(
        Slug: "empire",
        Label: "EMPIRE",
        DataVariable: "EMPIRE_TOTAL_WAR_PATH",
        OtherVariable: "NAPOLEON_TOTAL_WAR_PATH",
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
        var composer = new EmpireSoldierComposer(session.Packs, diagnostics);
        EmpireComposedSoldier composed = composer.Compose(Unit, index, Seed, includeWeapon: true, faction: Faction, includeEquipment: true);
        var attachedNames = new HashSet<string>(StringComparer.Ordinal);
        if (composed.Weapon is { } musket)
        {
            attachedNames.Add(musket.RecordName);
        }

        foreach (var pick in composed.Equipment.Where(pick => pick.Attached))
        {
            attachedNames.Add(pick.Name!);
        }

        var bodySubs = composed.Model.SubObjects.Where(sub => !attachedNames.Contains(sub.DisplayName)).ToList();
        var attachedSubs = composed.Model.SubObjects.Where(sub => attachedNames.Contains(sub.DisplayName)).ToList();
        var picks = new List<string>
        {
            $"faction '{Faction}': {bodySubs.Count(IsEmbeddedBaseColour)} of {bodySubs.Count} soldier parts and "
                + $"{attachedSubs.Count(IsEmbeddedBaseColour)} of {attachedSubs.Count} weapon and equipment items have an embedded (tinted) base colour.",
        };
        picks.AddRange(composed.Parts.Select(part => $"pick slot '{part.Slot}' part '{part.PartName}' of {part.ChoiceCount}."));
        WarscapeEquipmentProof.EquipmentWeapon? weapon = null;
        var weaponLine = "weapon none.";
        if (composed.Weapon is { } picked)
        {
            weapon = new WarscapeEquipmentProof.EquipmentWeapon(PrimarySlot, picked.Item, picked.RecordName, picked.RecordName, picked.Bone);
            weaponLine = $"weapon item '{picked.Item}' record '{picked.RecordName}' bone {picked.Bone}.";
        }

        var signature = string.Join(";", composed.Parts.Select(part => part.PartName))
            + "#" + (weapon?.Record ?? "none")
            + "#" + string.Join(";", composed.Equipment.Where(pick => pick.Attached).Select(pick => pick.Name));
        var figure = new WarscapeAnimatedProof.ProofFigure(
            composed.Model,
            composed.Binding,
            IdlePath,
            MarchPath,
            picks,
            weaponLine,
            weapon?.SubObjectName,
            signature);
        return new WarscapeEquipmentProof.EquipmentFigure(figure, weapon, composed.Equipment);
    }

    private static bool IsEmbeddedBaseColour(ImportedSubObject sub)
    {
        if (sub.RenderObject is not ImportedMesh mesh || mesh.Materials.Count == 0)
        {
            return false;
        }

        var source = mesh.Materials[0].PbrMetallicRoughness?.BaseColorTexture?.ImageSource;
        return source is not null && source.Kind == ImportedImageSourceKind.EmbeddedBytes;
    }
}

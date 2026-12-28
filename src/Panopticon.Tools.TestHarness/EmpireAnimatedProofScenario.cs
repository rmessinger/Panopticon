using System.Linq;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.Warscape;
using Panopticon.Data;

namespace Panopticon.Tools.TestHarness;

/// <summary>
/// Opt-in headless proof of the animated EMPIRE soldier (<c>euro_line_infantry</c>, seed 1): one part per slot and the
/// primary-weapon musket, playing the bound idle and march clips. The topics and checks are shared with the NAPOLEON proof
/// in <see cref="WarscapeAnimatedProof"/>. This file supplies the EMPIRE composer and the clip paths.
/// Output: <c>artifacts/proofs/c13d/&lt;stamp&gt;-empire/</c>, with one <c>hashes.tsv</c> per run.
/// </summary>
/// <remarks>
/// Requires <c>EMPIRE_TOTAL_WAR_PATH</c> and the Generals install (the scale ranger). <c>NAPOLEON_TOTAL_WAR_PATH</c> must be unset.
/// </remarks>
internal static class EmpireAnimatedProofScenario
{
    internal const string Unit = "euro_line_infantry";

    private const int Seed = 1;
    private const string IdlePath = "animations/men/musket/mus_stand_trained/mus_t_idle_1.anim";
    private const string MarchPath = "animations/men/musket/mus_trained_locomotion/mus_t_walk_100.anim";

    private static readonly WarscapeAnimatedProof.ProofTitle Title = new(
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
        return WarscapeAnimatedProof.Run(installation, config, reporter, Title);
    }

    private static WarscapeAnimatedProof.ProofFigure Compose(
        WarscapeAnimatedProof.Session session,
        ExternalImportDiagnostics diagnostics,
        int index,
        bool attachWeapon)
    {
        var composer = new EmpireSoldierComposer(session.Packs, diagnostics);
        EmpireComposedSoldier composed = composer.Compose(Unit, index, Seed, attachWeapon);
        var picks = composed.Parts
            .Select(part => $"pick slot '{part.Slot}' part '{part.PartName}' of {part.ChoiceCount}.")
            .ToList();
        var weaponLine = composed.Weapon is null
            ? "weapon none."
            : $"weapon item '{composed.Weapon.Item}' record '{composed.Weapon.RecordName}' bone {composed.Weapon.Bone}.";
        var signature = string.Join(";", composed.Parts.Select(part => part.PartName)) + "#" + (composed.Weapon?.RecordName ?? "none");
        return new WarscapeAnimatedProof.ProofFigure(
            composed.Model,
            composed.Binding,
            IdlePath,
            MarchPath,
            picks,
            weaponLine,
            composed.Weapon?.RecordName,
            signature);
    }
}

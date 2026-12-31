using Panopticon.Content.Importing.Warscape;
using Panopticon.Data;
using Panopticon.Settings;

namespace Panopticon.Tools.TestHarness;

/// <summary>
/// Opt-in headless artillery proof of the EMPIRE piece (<c>12_lber_land_cannon</c>): stills, FIRE motion, a FIRE then
/// RETURN_TO_FIRING_POSITION GIF, the destruction clip, one scale capture beside a Generals Ranger, and a text report.
/// Shared core: <see cref="WarscapeArtilleryProof"/>. Output: <c>artifacts/proofs/c13g/&lt;stamp&gt;-empire/</c>.
/// </summary>
/// <remarks>
/// Requires <c>EMPIRE_TOTAL_WAR_PATH</c> and the Generals install (the Game host). <c>NAPOLEON_TOTAL_WAR_PATH</c> must be unset.
/// </remarks>
internal static class EmpireArtilleryProofScenario
{
    internal const string Unit = "12_lber_land_cannon";

    private static readonly WarscapeArtilleryProof.ArtilleryProofTitle Title = new(
        Slug: "empire",
        Label: "EMPIRE",
        DataVariable: "EMPIRE_TOTAL_WAR_PATH",
        OtherVariable: "NAPOLEON_TOTAL_WAR_PATH",
        Unit: Unit,
        Title: WarscapeTitle.Empire);

    /// <summary>Runs every topic. Returns 0 when every check passes, 1 for a setup error, 5 when a check fails.</summary>
    public static int Run(GameInstallation installation, TestHarnessConfig config, ITestHarnessReporter reporter)
    {
        return WarscapeArtilleryProof.Run(installation, config, reporter, Title);
    }
}

#nullable enable

namespace Panopticon.Content.Importing.W3d;

/// <summary>
/// Inferred scale that lets a BFME-family model stand beside a Generals or Zero Hour model of the
/// same nominal size: BFME-family models are authored about 1.46x larger in W3D source units.
/// Rule (head-bone heights, as for RoN): Ranger head pivot height over Gondor soldier head pivot
/// height in bind pose, AIRNGR HEAD 12.0307 over BAT_HEAD 17.6039 = 0.6834. Cross-checks: overall
/// bind heights 14.6085 / 21.6812 = 0.6738 and INI GeometryHeight 13.0 / 19.2 = 0.6771, both
/// within 3 percent of the head ratio. Relative sizes inside each game stay as shipped: one
/// uniform factor, no per-model adjustment. Not applied at import and not used in native
/// BFME-family sessions (terrain, speeds, and collision share the larger units); applied only
/// where a BFME-family model stands beside another game's models, as a uniform scale about the
/// skeleton origin. OP #1353.
/// </summary>
internal static class BfmeFamilyScale
{
    public const float ToGeneralsUnits = 0.6834f;
}

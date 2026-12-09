using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace Panopticon.Tests.Tools.GeoImport;

internal sealed record SedanWaterProofReceipt(
    string ProofRoot,
    string RunRoot,
    string OffPackageSha256,
    string OnPackageSha256,
    IReadOnlyList<string> PackageDelta,
    int NativeTriggerCount,
    int OffWaterItems,
    int OnWaterItems,
    string Caveat)
{
    internal const string DefaultCaveat =
        "Levels are per-body provisional rendering estimates, not survey truth. Each body uses the LiDAR class-9 median when it holds at least 100 class-9 points, otherwise the level of the connected main-channel pool it joins. The east channel (SURF_EAU0000000026821985) has no LiDAR water evidence and sits at the weir pool level by connected-pool assignment. North has a same-day gauge cross-check (Hub'eau B502001001, residual within 0.05 m); other bodies have no independent same-day gauge level. Channel depth is 2.2 m from the VNF 2017 regulation (arrete inter-prefectoral du 7 septembre 2017, article 5). The vertical origin is re-referenced by 10 game units (3.048 m) only under the --water-source opt-in; world heights of the water planes are unchanged. Terrain under each plane is carved to plane minus depth with a two-cell bank taper; pixel masks are computed from the uncarved proof geometry. Under the 25 m direct centerline gate, two surfaces exceed it at 28.671 m and 47.250 m; they are accepted only through positive shared boundaries with the main surface, 26.683 m and 19.485 m. Excluded Retenue cleab SURF_EAU0000002007232431 has no water feature or native trigger. Shoreline supervised-classification land-FPR gate failed and is outside this native package/render proof. No aerial positional residual is claimed.";

    public void Write(string path) =>
        File.WriteAllText(path, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
}

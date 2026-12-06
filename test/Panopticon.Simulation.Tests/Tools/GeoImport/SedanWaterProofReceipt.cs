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
    public void Write(string path) =>
        File.WriteAllText(path, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
}

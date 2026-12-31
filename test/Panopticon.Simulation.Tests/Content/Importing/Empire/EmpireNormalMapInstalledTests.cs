using System;
using System.Linq;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.Warscape;
using Panopticon.IO;
using Xunit;
using Xunit.Abstractions;

namespace Panopticon.Tests.Content.Importing.Empire;

/// <summary>
/// Normal-map binding on the installed EMPIRE soldier: every sub-object binds base colour and normal, and the stored
/// tangent frame agrees with the UV gradient. Interactive: requires EMPIRE_TOTAL_WAR_PATH; skips at discovery when unset.
/// </summary>
[Trait("Category", "Interactive")]
public sealed class EmpireNormalMapInstalledTests
{
    private const string UnitKey = "euro_line_infantry";
    private const int Seed = 1;
    // Gates on the whole model. Measured with the weighted.fx blend (installed run, 2026-12-28): Empire tangent 93.63%,
    // binormal 74.41%; Napoleon tangent 87.23%, binormal 83.59%; Napoleon plumes 99.64% / 100%. Untransformed weighted
    // vectors measure 53.32% / 30.82% on Empire, so a dropped, swapped, or negated frame falls below these gates.
    private const double RequiredTangentFraction = 0.8;
    private const double RequiredBinormalFraction = 0.65;

    private readonly ITestOutputHelper _output;

    public EmpireNormalMapInstalledTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [EmpireFact]
    public void ArmedSoldierBindsBaseColourAndNormalOnEverySubObject()
    {
        using var fileSystem = EmpireInstall.CreateFileSystem();
        var diagnostics = new ExternalImportDiagnostics();
        EmpireComposedSoldier composed = new EmpireSoldierComposer(fileSystem, diagnostics).Compose(UnitKey, 0, Seed);

        Assert.NotNull(composed.Weapon);
        Assert.NotEmpty(composed.Model.SubObjects);
        foreach (ImportedSubObject sub in composed.Model.SubObjects)
        {
            ImportedMesh mesh = Assert.IsType<ImportedMesh>(sub.RenderObject);
            Assert.All(mesh.Materials, material =>
            {
                Assert.NotNull(material.PbrMetallicRoughness!.BaseColorTexture);
                Assert.NotNull(material.PbrMetallicRoughness.NormalTexture);
            });
        }

        string[] unexpected = ["unsupported_dds", "missing_texture", "missing_normal_map", "normal_map_layout_unmapped"];
        Assert.DoesNotContain(diagnostics.Entries, entry => unexpected.Contains(entry.Reason));
        _output.WriteLine($"[empire] {composed.Model.SubObjects.Count} sub-objects, all base colour and normal bound");
    }

    [EmpireFact]
    public void StoredTangentFrameAgreesWithTheUvGradientOnEveryNormalMappedCorner()
    {
        using var fileSystem = EmpireInstall.CreateFileSystem();
        EmpireComposedSoldier composed = new EmpireSoldierComposer(fileSystem, null).Compose(UnitKey, 0, Seed);

        WarscapeTangentFrameMeasure.Result result = WarscapeTangentFrameMeasure.Measure(composed.Model.SubObjects);
        _output.WriteLine("[empire check 7] " + WarscapeTangentFrameMeasure.Describe("euro_line_infantry seed 1 armed", result));

        foreach (ImportedSubObject sub in composed.Model.SubObjects)
        {
            WarscapeTangentFrameMeasure.Result part = WarscapeTangentFrameMeasure.Measure([sub]);
            if (part.Corners > 0)
            {
                _output.WriteLine("[empire check 7 part] " + WarscapeTangentFrameMeasure.Describe(sub.FullName, part));
            }
        }

        Assert.True(result.Corners > 0, "no normal-mapped corners were measured.");
        Assert.True(
            result.TangentFraction > RequiredTangentFraction,
            $"tangent aligned fraction {result.TangentFraction:P2} is not above {RequiredTangentFraction:P0}.");
        Assert.True(
            result.BinormalFraction > RequiredBinormalFraction,
            $"binormal aligned fraction {result.BinormalFraction:P2} is not above {RequiredBinormalFraction:P0}.");
    }
}

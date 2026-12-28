using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.Warscape;
using Panopticon.FileFormats.Pack;
using Panopticon.IO;
using Panopticon.Tests.Content.Importing.Empire;
using Xunit;
using Xunit.Abstractions;

namespace Panopticon.Tests.Content.Importing.Napoleon;

/// <summary>
/// Normal-map binding on the installed NAPOLEON soldier and its plumes. Interactive: requires NAPOLEON_TOTAL_WAR_PATH.
/// </summary>
[Trait("Category", "Interactive")]
public sealed class NapoleonNormalMapInstalledTests
{
    private const string UnitKey = "Inf_Line_French_Fusiliers";
    private const string Faction = "france";
    private const int Seed = 1;
    private const int PlumeUnitLimit = 40;
    // Gates on the whole model. Measured with the weighted.fx blend (installed run, 2026-12-28): Empire tangent 93.63%,
    // binormal 74.41%; Napoleon tangent 87.23%, binormal 83.59%; Napoleon plumes 99.64% / 100%. Untransformed weighted
    // vectors measure 53.32% / 30.82% on Empire, so a dropped, swapped, or negated frame falls below these gates.
    private const double RequiredTangentFraction = 0.8;
    private const double RequiredBinormalFraction = 0.65;
    private const string WeaponNormalPath = "variantmodels/equipment/texture_normal.dds";
    private const string PlumePrefix = "Plumes.";

    private readonly ITestOutputHelper _output;

    public NapoleonNormalMapInstalledTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [NapoleonFact]
    public void ArmedSoldierBindsBaseColourAndNormalOnEveryPartButTheWeapon()
    {
        using var fileSystem = NapoleonInstall.CreateFileSystem();
        var diagnostics = new ExternalImportDiagnostics();
        NapoleonComposedSoldier composed = new NapoleonSoldierComposer(fileSystem, diagnostics).Compose(UnitKey, Faction, 0, Seed, attachWeapon: true);

        NapoleonWeaponPick weapon = Assert.IsType<NapoleonWeaponPick>(composed.Weapon);
        foreach (ImportedSubObject sub in composed.Model.SubObjects)
        {
            ImportedMesh mesh = Assert.IsType<ImportedMesh>(sub.RenderObject);
            bool isWeapon = string.Equals(sub.DisplayName, weapon.Name, StringComparison.Ordinal);
            Assert.All(mesh.Materials, material =>
            {
                Assert.NotNull(material.PbrMetallicRoughness!.BaseColorTexture);
                if (isWeapon)
                {
                    Assert.Null(material.PbrMetallicRoughness.NormalTexture);
                }
                else
                {
                    Assert.NotNull(material.PbrMetallicRoughness.NormalTexture);
                }
            });
        }

        string[] unexpected = ["unsupported_dds", "missing_texture", "missing_normal_map", "normal_map_layout_unmapped"];
        Assert.DoesNotContain(diagnostics.Entries, entry => unexpected.Contains(entry.Reason));
        if (fileSystem.GetFile(WeaponNormalPath) is not null)
        {
            ExternalImportDiagnostic tangent = Assert.Single(diagnostics.Entries, entry => entry.Reason == "normal_map_tangent_missing");
            Assert.Contains(WeaponNormalPath, tangent.Slot, StringComparison.Ordinal);
        }

        _output.WriteLine($"[napoleon] {composed.Model.SubObjects.Count} sub-objects; weapon '{weapon.Name}' normal unbound");
    }

    [NapoleonFact]
    public void StoredTangentFrameAgreesWithTheUvGradientOnEveryNormalMappedCorner()
    {
        using var fileSystem = NapoleonInstall.CreateFileSystem();
        NapoleonComposedSoldier composed = new NapoleonSoldierComposer(fileSystem, null).Compose(UnitKey, Faction, 0, Seed, attachWeapon: true);

        WarscapeTangentFrameMeasure.Result result = WarscapeTangentFrameMeasure.Measure(composed.Model.SubObjects);
        _output.WriteLine("[napoleon check 7] " + WarscapeTangentFrameMeasure.Describe("Inf_Line_French_Fusiliers france seed 1 armed", result));

        foreach (ImportedSubObject sub in composed.Model.SubObjects)
        {
            WarscapeTangentFrameMeasure.Result part = WarscapeTangentFrameMeasure.Measure([sub]);
            if (part.Corners > 0)
            {
                _output.WriteLine("[napoleon check 7 part] " + WarscapeTangentFrameMeasure.Describe(sub.FullName, part));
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

    /// <summary>
    /// Plume parts are rigid (VMPF format 0) and carry stored tangents. Every plume part of the first
    /// <see cref="PlumeUnitLimit"/> plume-bearing uniforms at seed 1 is measured whatever its normal binding, so the
    /// result decides whether their tangents fit.
    /// </summary>
    [NapoleonFact]
    public void PlumeTangentFrameAgreesWithTheUvGradient()
    {
        using var fileSystem = NapoleonInstall.CreateFileSystem();
        var uniforms = WarscapeTestHelpers.ReadEffectiveTable(fileSystem, NapoleonDbSchema.Uniforms);
        var composer = new NapoleonSoldierComposer(fileSystem, new ExternalImportDiagnostics());
        var plumes = new List<ImportedSubObject>();
        var units = 0;
        foreach (var row in uniforms.Rows)
        {
            if (units >= PlumeUnitLimit)
            {
                break;
            }

            NapoleonComposedSoldier soldier;
            try
            {
                soldier = composer.Compose(row.Get<string>("unit"), row.Get<string>("faction"), 0, Seed);
            }
            catch (Exception exception) when (exception is InvalidDataException or NotSupportedException)
            {
                continue;
            }

            var unitPlumes = soldier.Model.SubObjects.Where(sub => sub.FullName.StartsWith(PlumePrefix, StringComparison.Ordinal)).ToList();
            if (unitPlumes.Count == 0)
            {
                continue;
            }

            plumes.AddRange(unitPlumes);
            units++;
        }

        Assert.True(units > 0, "no uniform composes with a Plumes part.");
        WarscapeTangentFrameMeasure.Result result = WarscapeTangentFrameMeasure.Measure(plumes, normalMappedOnly: false);
        _output.WriteLine("[napoleon check 8] " + WarscapeTangentFrameMeasure.Describe($"{units} plume units, seed 1, every plume part", result));

        Assert.True(result.Corners > 0, "no plume corners were measured.");
        Assert.True(
            result.TangentFraction > RequiredTangentFraction,
            $"plume tangent aligned fraction {result.TangentFraction:P2} is not above {RequiredTangentFraction:P0}.");
        Assert.True(
            result.BinormalFraction > RequiredBinormalFraction,
            $"plume binormal aligned fraction {result.BinormalFraction:P2} is not above {RequiredBinormalFraction:P0}.");
    }
}

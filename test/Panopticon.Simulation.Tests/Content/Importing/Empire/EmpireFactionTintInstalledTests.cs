using System;
using System.Collections.Generic;
using System.Linq;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.Warscape;
using Panopticon.Content.Loaders;
using Xunit;

namespace Panopticon.Tests.Content.Importing.Empire;

/// <summary>
/// Installed checks of the EMPIRE faction tint on <c>euro_line_infantry</c>, seed 1. Skip without
/// <c>EMPIRE_TOTAL_WAR_PATH</c>. The means are over texels whose gloss alpha is above 229, the strong-weight texels.
/// </summary>
public sealed class EmpireFactionTintInstalledTests
{
    private const string UnitKey = "euro_line_infantry";
    private const int Seed = 1;
    private const byte StrongWeight = 229;
    private const string DiffuseSuffix = "_diffuse.dds";
    private const string GlossSuffix = "_gloss_map.dds";

    private sealed record PartMean(string Part, int Texels, double R, double G, double B);

    [EmpireFact]
    public void BritainTintsSoldierBaseColoursRedOnStrongGlossTexels()
    {
        var means = MeasureTinted("britain");

        Console.WriteLine("britain means: " + string.Join("; ", means.Select(m => $"{m.Part} n={m.Texels} R={m.R:F1} G={m.G:F1} B={m.B:F1}")));
        Assert.Contains(means, m => m.R > 2 * m.G);
    }

    [EmpireFact]
    public void UnitedStatesTintsSoldierBaseColoursBlueOnStrongGlossTexels()
    {
        var means = MeasureTinted("united_states");

        Console.WriteLine("united_states means: " + string.Join("; ", means.Select(m => $"{m.Part} n={m.Texels} R={m.R:F1} G={m.G:F1} B={m.B:F1}")));
        Assert.Contains(means, m => m.B > m.R && m.B > m.G);
    }

    [EmpireFact]
    public void NoFactionKeepsThePlainDiffuseAndReportsTheUnboundGlossOnce()
    {
        using var fileSystem = EmpireInstall.CreateFileSystem();
        var diagnostics = new ExternalImportDiagnostics();
        var soldier = new EmpireSoldierComposer(fileSystem, diagnostics).Compose(UnitKey, 0, Seed, includeWeapon: false);

        Assert.NotEmpty(soldier.Parts);
        foreach (var sub in soldier.Model.SubObjects)
        {
            var source = BaseColour(sub);
            Assert.NotNull(source);
            Assert.Equal(ImportedImageSourceKind.VirtualPath, source!.Kind);
            Assert.EndsWith(DiffuseSuffix, source.VirtualPath, StringComparison.Ordinal);
            Assert.NotNull(fileSystem.GetFile(source.VirtualPath));
        }

        Assert.Equal(1, diagnostics.Entries.Count(entry => entry.Reason == "faction_colour_unbound"));
    }

    [EmpireFact]
    public void UnknownFactionComposesUntintedAndReportsTheMissingColours()
    {
        using var fileSystem = EmpireInstall.CreateFileSystem();
        var diagnostics = new ExternalImportDiagnostics();
        var soldier = new EmpireSoldierComposer(fileSystem, diagnostics).Compose(UnitKey, 0, Seed, includeWeapon: false, faction: "no_such_faction");

        Assert.NotEmpty(soldier.Model.SubObjects);
        Assert.All(soldier.Model.SubObjects, sub => Assert.Equal(ImportedImageSourceKind.VirtualPath, BaseColour(sub)!.Kind));
        Assert.Equal(1, diagnostics.Entries.Count(entry => entry.Reason == "faction_colours_missing"));
    }

    [EmpireFact]
    public void RigidEquipmentIsNeverTinted()
    {
        using var fileSystem = EmpireInstall.CreateFileSystem();
        var soldier = new EmpireSoldierComposer(fileSystem, new ExternalImportDiagnostics()).Compose(UnitKey, 0, Seed, includeWeapon: true, faction: "britain");

        Assert.NotNull(soldier.Weapon);
        var equipment = soldier.Model.SubObjects.Skip(soldier.Parts.Count).ToList();
        Assert.NotEmpty(equipment);
        Assert.All(equipment, sub => Assert.NotEqual(ImportedImageSourceKind.EmbeddedBytes, BaseColour(sub)?.Kind ?? ImportedImageSourceKind.VirtualPath));
    }

    private static List<PartMean> MeasureTinted(string faction)
    {
        using var fileSystem = EmpireInstall.CreateFileSystem();
        var composer = new EmpireSoldierComposer(fileSystem, new ExternalImportDiagnostics());
        var plain = composer.Compose(UnitKey, 0, Seed, includeWeapon: false);
        var tinted = composer.Compose(UnitKey, 0, Seed, includeWeapon: false, faction: faction);

        var means = new List<PartMean>();
        for (var index = 0; index < tinted.Model.SubObjects.Count; index++)
        {
            var source = BaseColour(tinted.Model.SubObjects[index]);
            if (source is null || source.Kind != ImportedImageSourceKind.EmbeddedBytes)
            {
                continue;
            }

            var diffusePath = BaseColour(plain.Model.SubObjects[index])!.VirtualPath;
            var glossPath = diffusePath.Replace(DiffuseSuffix, GlossSuffix, StringComparison.Ordinal);
            var baked = ImportedImageDecoder.Decode(source, fileSystem);
            var gloss = ImportedImageDecoder.Decode(ImportedImageSource.CreateVirtualPath(glossPath), fileSystem);
            Assert.Equal(baked.Width, gloss.Width);
            Assert.Equal(baked.Height, gloss.Height);

            var rgba = baked.RgbaPixels.Span;
            var alpha = gloss.RgbaPixels.Span;
            double r = 0, g = 0, b = 0;
            var texels = 0;
            for (var texel = 0; texel < baked.Width * baked.Height; texel++)
            {
                if (alpha[texel * 4 + 3] <= StrongWeight)
                {
                    continue;
                }

                r += rgba[texel * 4];
                g += rgba[texel * 4 + 1];
                b += rgba[texel * 4 + 2];
                texels++;
            }

            if (texels > 0)
            {
                means.Add(new PartMean(tinted.Parts[index].PartName, texels, r / texels, g / texels, b / texels));
            }
        }

        Assert.NotEmpty(means);
        return means;
    }

    private static ImportedImageSource? BaseColour(ImportedSubObject sub)
    {
        var mesh = Assert.IsType<ImportedMesh>(sub.RenderObject);
        return mesh.Materials.Single().PbrMetallicRoughness?.BaseColorTexture?.ImageSource;
    }
}

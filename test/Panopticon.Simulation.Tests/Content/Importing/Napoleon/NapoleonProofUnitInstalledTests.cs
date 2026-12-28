using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.Shogun2;
using Panopticon.Content.Importing.Warscape;
using Panopticon.FileFormats.Pack;
using Panopticon.IO;
using Panopticon.Tests.Content.Importing.Empire;
using Xunit;
using Xunit.Abstractions;

namespace Panopticon.Tests.Content.Importing.Napoleon;

/// <summary>
/// Installed proof unit (Inf_Line_French_Fusiliers, france), squad determinism, and a plume unit. Interactive: requires
/// NAPOLEON_TOTAL_WAR_PATH.
/// </summary>
[Trait("Category", "Interactive")]
public sealed class NapoleonProofUnitInstalledTests
{
    private const string Unit = "Inf_Line_French_Fusiliers";
    private const string Faction = "france";
    private const int SquadSize = 8;
    private static readonly string[] ExpectedSlots = { "hands", "Heads", "belts", "Hats", "Legs", "Torsos" };

    private readonly ITestOutputHelper _output;

    public NapoleonProofUnitInstalledTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [NapoleonFact]
    public void ProofUnitComposesWithBriefedSlotsEquipmentSkeletonAndTint()
    {
        using var fileSystem = NapoleonInstall.CreateFileSystem();
        var soldier = new NapoleonSoldierComposer(fileSystem, new ExternalImportDiagnostics()).Compose(Unit, Faction, 0, 1);

        Assert.Equal(ExpectedSlots, soldier.Picks.Select(p => p.Slot));
        Assert.Contains("Plumes", soldier.EmptySlots);
        Assert.Contains("shoulders", soldier.EmptySlots);
        Assert.Contains(soldier.Equipment, e => e.Slot == "equipment_ambient" && e.Names.Count > 0);
        Assert.Contains(soldier.Equipment, e => e.Slot == "equipment_primary_weapon" && e.Names.Count > 0);
        Assert.Equal(soldier.Picks.Count, soldier.Model.SubObjects.Count);

        Assert.Equal(ImportedSkeletonOrigin.Referenced, soldier.Model.SkeletonOrigin);
        Assert.Equal(41, soldier.Model.Skeleton.Bones.Count);

        var vertices = soldier.Model.SubObjects.SelectMany(s => Mesh(s).Vertices).ToList();
        Assert.All(vertices, v => Assert.Equal(1f, v.BoneWeight0 + v.BoneWeight1, 4));

        var minZ = vertices.Min(v => v.Position.Z);
        var maxZ = vertices.Max(v => v.Position.Z);
        Assert.InRange(maxZ - minZ, 1.7f, 2.3f);
        Assert.InRange(minZ, -0.05f, 0.05f);

        Assert.True(soldier.Picks.Single(p => p.Slot == "Torsos").Tinted);
        var binding = new WarscapeUnitResolver(fileSystem, WarscapeTitle.Napoleon).Resolve(Unit, Faction);
        Assert.True(binding.IsBound, binding.Reason);
        var colours = NapoleonUniformColours.Find(fileSystem, Faction, binding.Value!.Variant!.UniformName, diagnostics: null);
        Assert.NotNull(colours);
        Assert.Equal(new Shogun2ColourTriple(49, 65, 100), colours!.Colour0);
        Assert.Equal(new Shogun2ColourTriple(170, 0, 0), colours.Colour1);
        Assert.Equal(new Shogun2ColourTriple(255, 255, 255), colours.Colour2);
    }

    [NapoleonFact]
    public void SquadIsDeterministicAcrossComposersVariesAndSeedChangesIt()
    {
        using var fileSystem = NapoleonInstall.CreateFileSystem();
        var first = Squad(fileSystem, 1);
        var second = Squad(fileSystem, 1);
        var other = Squad(fileSystem, 2);

        Assert.Equal(first, second);
        Assert.True(first.Select(d => d.Picks).Distinct().Count() >= 3, "fewer than three distinct pick signatures");
        Assert.False(first.Select(d => d.Picks).SequenceEqual(other.Select(d => d.Picks)));

        for (var i = 0; i < first.Count; i++)
        {
            _output.WriteLine($"seed 1 soldier {i}: {first[i].Picks}");
        }
    }

    [NapoleonFact]
    public void SoldierWithPlumesPlacesThePlumeAboveTheHat()
    {
        using var fileSystem = NapoleonInstall.CreateFileSystem();
        var uniforms = WarscapeTestHelpers.ReadEffectiveTable(fileSystem, NapoleonDbSchema.Uniforms);
        var composer = new NapoleonSoldierComposer(fileSystem, new ExternalImportDiagnostics());

        foreach (var row in uniforms.Rows)
        {
            var unit = row.Get<string>("unit");
            var faction = row.Get<string>("faction");
            NapoleonComposedSoldier soldier;
            try
            {
                soldier = composer.Compose(unit, faction, 0, 1);
            }
            catch (Exception exception) when (exception is InvalidDataException or NotSupportedException)
            {
                continue;
            }

            if (!soldier.Picks.Any(p => p.Slot == "Plumes"))
            {
                continue;
            }

            var hatTop = soldier.Model.SubObjects
                .Where(s => s.FullName.StartsWith("Hats.", StringComparison.Ordinal))
                .SelectMany(s => Mesh(s).Vertices)
                .Max(v => v.Position.Z);
            var plumeBottom = soldier.Model.SubObjects
                .Where(s => s.FullName.StartsWith("Plumes.", StringComparison.Ordinal))
                .SelectMany(s => Mesh(s).Vertices)
                .Min(v => v.Position.Z);
            _output.WriteLine($"plume unit {unit} faction {faction}: hat top {hatTop:F3} m, plume bottom {plumeBottom:F3} m");
            Assert.True(
                MathF.Abs(plumeBottom - hatTop) <= 0.25f,
                $"plume bottom {plumeBottom} is not within 0.25 m of hat top {hatTop}");
            Assert.True(plumeBottom > 1.6f, $"plume bottom {plumeBottom} is not above 1.6 m");
            return;
        }

        Assert.Fail("no uniform composes with a Plumes part");
    }

    private static IReadOnlyList<SoldierDigest> Squad(FileSystem fileSystem, int seed)
    {
        var composer = new NapoleonSoldierComposer(fileSystem, new ExternalImportDiagnostics());
        return Enumerable.Range(0, SquadSize)
            .Select(i => Digest(composer.Compose(Unit, Faction, i, seed)))
            .ToList();
    }

    private static SoldierDigest Digest(NapoleonComposedSoldier soldier)
    {
        var picks = string.Join(" ", soldier.Picks.Select(p => $"{p.Slot}={p.MeshPath}@{p.DiffusePath}"));
        var geometry = string.Join(";", soldier.Model.SubObjects.SelectMany(s => Mesh(s).Vertices.Select(v =>
            $"{BitConverter.SingleToInt32Bits(v.Position.X)},{BitConverter.SingleToInt32Bits(v.Position.Y)},"
            + $"{BitConverter.SingleToInt32Bits(v.Position.Z)},{v.BoneIndex0},{BitConverter.SingleToInt32Bits(v.BoneWeight0)}")));
        return new SoldierDigest(picks, geometry);
    }

    private static ImportedMesh Mesh(ImportedSubObject sub)
    {
        return (ImportedMesh)sub.RenderObject;
    }

    private sealed record SoldierDigest(string Picks, string Geometry);
}

using System;
using System.IO;
using System.Linq;
using System.Numerics;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.Warscape;
using Panopticon.FileFormats.Pack;
using Panopticon.Tests.Content.Importing.Empire;
using Panopticon.Tests.Data.Dds;
using Xunit;
using static Panopticon.Tests.Content.Importing.Napoleon.NapoleonSoldierSynthetic;

namespace Panopticon.Tests.Content.Importing.Napoleon;

/// <summary>Composition of a synthetic NAPOLEON soldier from real VMPF v0 bytes, with the expected geometry derived by hand.</summary>
public sealed class NapoleonSoldierComposerTests
{
    private const float Tolerance = 1e-4f;
    private const int Seed = 1;
    private const uint Dxt5FourCc = 0x35545844;

    [Fact]
    public void ValidCompositionBindsSkinnedGeometryAndRecordsPicksSlotsAndEquipment()
    {
        WarscapeTestHelpers.Mount(fileSystem =>
        {
            var soldier = new NapoleonSoldierComposer(fileSystem, new ExternalImportDiagnostics()).Compose(UnitKey, Faction, 0, Seed);

            var headChoice = WarscapeVariantSelection.Pick(Seed, UnitKey, 0, "Heads", HeadNames.Length);
            Assert.Equal(
                new[] { "Heads", "Hats", "Plumes" },
                soldier.Picks.Select(p => p.Slot));
            Assert.Equal(headChoice, soldier.Picks[0].ChoiceIndex);
            Assert.Equal($"unitmodels/parts/{HeadNames[headChoice]}.variant_part_mesh", soldier.Picks[0].MeshPath);
            Assert.All(soldier.Picks, pick => Assert.False(pick.Tinted));
            Assert.Equal(new[] { "Badges" }, soldier.EmptySlots);
            Assert.Equal("Muskets", Assert.Single(soldier.Equipment).Slot);
            Assert.Equal(new[] { "musket_01" }, Assert.Single(soldier.Equipment).Names);

            Assert.Equal(ImportedSkeletonOrigin.Referenced, soldier.Model.SkeletonOrigin);
            Assert.Equal(3, soldier.Model.Skeleton.Bones.Count);
            Assert.Equal(
                new[] { $"Heads.{headChoice}.{HeadNames[headChoice]}", "Hats.0.hat_a", "Plumes.0.plumes_a" },
                soldier.Model.SubObjects.Select(s => s.FullName));

            var head = Mesh(soldier.Model.SubObjects[0].RenderObject);
            Assert.True(head.IsSkinned);
            Assert.Equal(new[] { 0, 1, 1 }, head.Indices.Select(i => (int)i));

            // Vertex A: single influence on the head bone at world (0,1.5,0). Source (0,1.5,0) is engine (0,0,1.5).
            AssertVector(new Vector3(0f, 0f, 1.5f), head.Vertices[0].Position);
            Assert.Equal(2u, head.Vertices[0].BoneIndex0);
            Assert.Equal(1.0f, head.Vertices[0].BoneWeight0);

            // Vertex B: both influences land on source (0.25,1,0), engine (0,-0.25,1). Weights are w/255 and 1-w/255.
            AssertVector(new Vector3(0f, -0.25f, 1f), head.Vertices[1].Position);
            AssertVector(new Vector3(0f, -0.25f, 1f), head.Vertices[1].SecondaryPosition!.Value);
            Assert.Equal(1u, head.Vertices[1].BoneIndex0);
            Assert.Equal(2u, head.Vertices[1].BoneIndex1);
            Assert.Equal(128f / 255f, head.Vertices[1].BoneWeight0, Tolerance);
            Assert.Equal(127f / 255f, head.Vertices[1].BoneWeight1, Tolerance);

            Assert.True(Mesh(soldier.Model.SubObjects[1].RenderObject).IsSkinned);
        }, SoldierContent());
    }

    [Fact]
    public void RigidPlumeIsPlacedThroughTheHatAttachment()
    {
        WarscapeTestHelpers.Mount(fileSystem =>
        {
            var soldier = new NapoleonSoldierComposer(fileSystem, new ExternalImportDiagnostics()).Compose(UnitKey, Faction, 0, Seed);

            var plume = Mesh(soldier.Model.SubObjects[2].RenderObject);
            Assert.Equal(new[] { "Heads", "Hats", "Plumes" }, soldier.Picks.Select(p => p.Slot));

            // Attachment translation (0.25, 0.5, 0) in the head bone's space; the head bone sits at (0,1.5,0) in the source.
            // Source (0.25, 2.0, 0) is engine (z, -x, y) = (0, -0.25, 2.0).
            AssertVector(new Vector3(0f, -0.25f, 2f), plume.Vertices[0].Position);
            Assert.Equal(2u, plume.Vertices[0].BoneIndex0);
            Assert.Equal(1.0f, plume.Vertices[0].BoneWeight0);
        }, SoldierContent());
    }

    [Fact]
    public void RigidPartWithoutMatchingAttachmentFailsNamingUnitSlotAndPath()
    {
        WarscapeTestHelpers.Mount(fileSystem =>
        {
            var error = Assert.Throws<InvalidDataException>(() =>
                new NapoleonSoldierComposer(fileSystem, new ExternalImportDiagnostics()).Compose(UnitKey, Faction, 0, Seed));

            Assert.Contains(UnitKey, error.Message);
            Assert.Contains("'Plumes'", error.Message);
            Assert.Contains(PlumeMesh, error.Message);
        }, SoldierContent(hatAttached: false));
    }

    [Fact]
    public void MissingPartMeshFailsNamingUnitSlotAndPath()
    {
        WarscapeTestHelpers.Mount(fileSystem =>
        {
            var error = Assert.Throws<InvalidDataException>(() =>
                new NapoleonSoldierComposer(fileSystem, new ExternalImportDiagnostics()).Compose(UnitKey, Faction, 0, Seed));

            Assert.Contains(UnitKey, error.Message);
            Assert.Contains("'Hats'", error.Message);
            Assert.Contains(HatMesh, error.Message);
        }, RemovingHat(SoldierContent()));
    }

    [Fact]
    public void SameSeedGivesSamePicksAndByteEqualGeometryAcrossComposers()
    {
        var seedWithDifferentHead = Enumerable.Range(2, 200)
            .First(seed => WarscapeVariantSelection.Pick(seed, UnitKey, 0, "Heads", HeadNames.Length)
                != WarscapeVariantSelection.Pick(Seed, UnitKey, 0, "Heads", HeadNames.Length));

        WarscapeTestHelpers.Mount(fileSystem =>
        {
            var first = new NapoleonSoldierComposer(fileSystem, new ExternalImportDiagnostics()).Compose(UnitKey, Faction, 0, Seed);
            var second = new NapoleonSoldierComposer(fileSystem, new ExternalImportDiagnostics()).Compose(UnitKey, Faction, 0, Seed);
            var other = new NapoleonSoldierComposer(fileSystem, new ExternalImportDiagnostics()).Compose(UnitKey, Faction, 0, seedWithDifferentHead);

            Assert.Equal(
                first.Picks.Select(p => (p.Slot, p.ChoiceIndex, p.MeshPath)),
                second.Picks.Select(p => (p.Slot, p.ChoiceIndex, p.MeshPath)));
            Assert.Equal(VertexData(first.Model), VertexData(second.Model));

            Assert.NotEqual(first.Picks[0].ChoiceIndex, other.Picks[0].ChoiceIndex);
            Assert.NotEqual(first.Picks[0].MeshPath, other.Picks[0].MeshPath);
        }, SoldierContent());
    }

    [Fact]
    public void FactionRowTintsOnlyPartsWithAColourMask()
    {
        var content = SoldierContent(edit: c =>
        {
            c.AddRow(NapoleonDbSchema.FactionUniformColours,
                ("faction", Faction),
                ("Colour0R", 200), ("Colour0G", 0), ("Colour0B", 0),
                ("Colour1R", 0), ("Colour1G", 200), ("Colour1B", 0),
                ("Colour2R", 0), ("Colour2G", 0), ("Colour2B", 200));
            foreach (var name in HeadNames)
            {
                c.AddBytes($"unitmodels/parts/textures/{name}_colour_mask.dds", Dds());
            }
        });

        WarscapeTestHelpers.Mount(fileSystem =>
        {
            var soldier = new NapoleonSoldierComposer(fileSystem, new ExternalImportDiagnostics()).Compose(UnitKey, Faction, 0, Seed);

            Assert.True(soldier.Picks[0].Tinted);
            Assert.False(soldier.Picks[1].Tinted);
            var headMaterial = Mesh(soldier.Model.SubObjects[0].RenderObject).Materials.Single();
            var source = headMaterial.PbrMetallicRoughness!.BaseColorTexture!.ImageSource;
            Assert.Equal(ImportedImageSourceKind.EmbeddedBytes, source.Kind);
            Assert.Equal("image/x-tga", source.MimeType);
            var hatSource = Mesh(soldier.Model.SubObjects[1].RenderObject).Materials.Single().PbrMetallicRoughness!.BaseColorTexture!.ImageSource;
            Assert.Equal(ImportedImageSourceKind.VirtualPath, hatSource.Kind);
        }, content);
    }

    /// <summary>The content with the hat's mesh removed, so the variant fails to bind.</summary>
    private static WarscapeSyntheticContent RemovingHat(WarscapeSyntheticContent content)
    {
        content.RemoveFile(HatMesh);
        return content;
    }

    [Fact]
    public void SkinnedPartAndRigidPlumeBindTheirNormalMapsWithTheXInRedYInAlphaRemap()
    {
        WarscapeTestHelpers.Mount(fileSystem =>
        {
            var diagnostics = new ExternalImportDiagnostics();
            var soldier = new NapoleonSoldierComposer(fileSystem, diagnostics).Compose(UnitKey, Faction, 0, Seed);

            var head = Mesh(soldier.Model.SubObjects[0].RenderObject);
            var plume = Mesh(soldier.Model.SubObjects.Single(s => s.FullName.StartsWith("Plumes.", StringComparison.Ordinal)).RenderObject);
            foreach (ImportedMesh mesh in new[] { head, plume })
            {
                ImportedTextureBinding normal = Assert.IsType<ImportedTextureBinding>(mesh.Materials[0].PbrMetallicRoughness!.NormalTexture);
                Assert.Equal(ImportedTextureRole.Normal, normal.Role);
                Assert.Equal(ImportedChannelRemap.NormalXInRedYInAlpha, normal.ChannelRemap);
            }

            Assert.DoesNotContain(diagnostics.Entries, entry => entry.Reason.StartsWith("normal_", StringComparison.Ordinal) || entry.Reason == "missing_normal_map");
        }, SoldierContent(edit: content =>
        {
            foreach (var name in HeadNames)
            {
                content.AddBytes($"unitmodels/parts/textures/{name}_normal.dds", Dxt5Dds(alpha: 0));
            }

            content.AddBytes("unitmodels/parts/textures/plumes_a_normal.dds", Dxt5Dds(alpha: 0));
        }));
    }

    [Fact]
    public void ConstantAlphaNormalMapOfAPartIsNotBoundAndRecordsLayoutUnmapped()
    {
        WarscapeTestHelpers.Mount(fileSystem =>
        {
            var diagnostics = new ExternalImportDiagnostics();
            var soldier = new NapoleonSoldierComposer(fileSystem, diagnostics).Compose(UnitKey, Faction, 0, Seed);

            var head = Mesh(soldier.Model.SubObjects[0].RenderObject);
            Assert.Null(head.Materials[0].PbrMetallicRoughness!.NormalTexture);
            Assert.Equal(1, diagnostics.Entries.Count(entry => entry.Reason == "normal_map_layout_unmapped"));
        }, SoldierContent(edit: content =>
        {
            foreach (var name in HeadNames)
            {
                content.AddBytes($"unitmodels/parts/textures/{name}_normal.dds", Dxt5Dds(alpha: 255));
            }
        }));
    }

    /// <summary>A 4x4 DXT5 with every texel at <paramref name="alpha"/>.</summary>
    private static byte[] Dxt5Dds(byte alpha)
    {
        var payload = SyntheticDdsBuilder.BuildPayload(4, 4, 16);
        payload[0] = alpha;
        payload[1] = alpha;
        return SyntheticDdsBuilder.Build(4, 4, Dxt5FourCc, payload);
    }

    private static ImportedMesh Mesh(ImportedRenderObject render)
    {
        return Assert.IsType<ImportedMesh>(render);
    }

    private static void AssertVector(Vector3 expected, Vector3 actual)
    {
        Assert.Equal(expected.X, actual.X, Tolerance);
        Assert.Equal(expected.Y, actual.Y, Tolerance);
        Assert.Equal(expected.Z, actual.Z, Tolerance);
    }

    /// <summary>Positions and bone data of every sub-object, as exact values.</summary>
    private static (string, Vector3, uint, float)[] VertexData(ImportedModel model)
    {
        return model.SubObjects
            .SelectMany(s => Mesh(s.RenderObject).Vertices.Select(v => (s.FullName, v.Position, v.BoneIndex0, v.BoneWeight0)))
            .ToArray();
    }
}

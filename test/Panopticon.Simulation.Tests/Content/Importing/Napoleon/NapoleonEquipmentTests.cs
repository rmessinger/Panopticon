using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.Warscape;
using Panopticon.Tests.Content.Importing.Empire;
using Panopticon.Tests.Content.Importing.Shogun2;
using Xunit;

namespace Panopticon.Tests.Content.Importing.Napoleon;

/// <summary>
/// Synthetic checks for the NAPOLEON equipment the theme draws. The unit, theme, variant, and library parts are built here,
/// so no install is needed. Test numbers match the c13f-napoleon brief.
/// </summary>
public sealed class NapoleonEquipmentTests
{
    private const string Unit = "nap_eq_unit";
    private const string Theme = "nap_eq_theme";
    private const string Faction = WarscapeSyntheticContent.NapoleonFaction;
    private const string UniformFile = "nap_eq_uniform";
    private const string VariantPath = "variantmodels/units/nap_eq_uniform.soldier.unit_variant";
    private const string Musket = "musket_01";
    private const string Mesh1 = NapoleonEquipmentResolver.LibraryMesh;
    private const string Mesh2 = NapoleonEquipmentResolver.LibraryMesh2;
    private const int Seed = 1;
    private const int ChainLength = 32;
    private const int MusketBone = 30;
    private const float BoneStep = 0.1f;
    private const float Tolerance = 1e-5f;

    private static readonly Vector3[] Triangle =
    [
        new Vector3(0.1f, 0f, 0f),
        new Vector3(0f, 0.2f, 0f),
        new Vector3(0f, 0f, 0.3f),
    ];

    /// <summary>Test 1. A theme item resolves through its variant names, and the seeded pick varies across soldiers and seeds.</summary>
    [Fact]
    public void ThemeItemResolvesThroughVariantNamesAndTheSeededPickVaries()
    {
        var names = new[] { "rigid_equip_nap_ammopouch01", "rigid_equip_nap_ammopouch02", "rigid_equip_nap_ammopouch03", "rigid_equip_nap_ammopouch04" };
        var content = Content(
            new[] { ("equipment_ambient", (IReadOnlyList<string>)names) },
            new[] { ("ambient", "nap_ammopouch") },
            names.Select(n => new LibPart(Mesh1, n + "_lod1", 0)).ToList());
        WarscapeTestHelpers.Mount(fileSystem =>
        {
            var composer = new NapoleonSoldierComposer(fileSystem, null);
            string Pick(int soldier, int seed)
            {
                var pick = composer.Compose(Unit, Faction, soldier, seed, attachEquipment: true).EquipmentPicks.Single();
                Assert.True(pick.Attached);
                Assert.Equal(names.Length, pick.ChoiceCount);
                return pick.Name!;
            }

            Assert.Equal(Pick(3, Seed), Pick(3, Seed));
            Assert.Contains(Pick(0, Seed), names.Select(n => n + "_lod1"));
            Assert.True(Enumerable.Range(0, 8).Select(soldier => Pick(soldier, Seed)).Distinct(StringComparer.Ordinal).Count() > 1);
            Assert.True(Enumerable.Range(1, 8).Select(seed => Pick(0, seed)).Distinct(StringComparer.Ordinal).Count() > 1);
        }, content);
    }

    /// <summary>Test 2. A theme item with no variant slot resolves by its library part name, from mesh2, with the texture2 diffuse.</summary>
    [Fact]
    public void ThemeItemWithoutVariantSlotResolvesByLibraryPartFromMesh2WithTexture2()
    {
        var content = Content(
            Array.Empty<(string, IReadOnlyList<string>)>(),
            new[] { ("personal", "nap_backpack_french") },
            new[] { new LibPart(Mesh2, "rigid_equip_nap_backpack_french_lod1", 13) });
        WarscapeTestHelpers.Mount(fileSystem =>
        {
            var composed = new NapoleonSoldierComposer(fileSystem, new ExternalImportDiagnostics())
                .Compose(Unit, Faction, 0, Seed, attachEquipment: true);

            var pick = composed.EquipmentPicks.Single();
            Assert.True(pick.Attached);
            Assert.Equal("rigid_equip_nap_backpack_french_lod1", pick.Name);
            Assert.Equal(13u, pick.Bone);
            Assert.Equal(1, pick.ChoiceCount);

            var sub = composed.Model.SubObjects.Single(s => s.DisplayName == pick.Name);
            var mesh = Assert.IsType<ImportedMesh>(sub.RenderObject);
            Assert.Equal("variantmodels/equipment/texture2_diffuse.dds", BaseColourPath(mesh));
        }, content);
    }

    /// <summary>Test 3. Attachment on bone 0 and bone 13: each vertex lands at the item position through that bone's bind world, weight 1.</summary>
    [Fact]
    public void AttachmentOnBoneZeroAndBoneThirteenLandsEachVertexThroughTheBindWorldWithWeightOne()
    {
        var content = Content(
            new[] { ("equipment_ambient", (IReadOnlyList<string>)new[] { "rigid_equip_nap_ammopouch01" }) },
            new[] { ("ambient", "nap_ammopouch"), ("personal", "nap_backpack_french") },
            new[]
            {
                new LibPart(Mesh1, "rigid_equip_nap_ammopouch01_lod1", 0),
                new LibPart(Mesh2, "rigid_equip_nap_backpack_french_lod1", 13),
            });
        WarscapeTestHelpers.Mount(fileSystem =>
        {
            var composed = new NapoleonSoldierComposer(fileSystem, null).Compose(Unit, Faction, 0, Seed, attachEquipment: true);
            foreach (var (name, bone) in new[] { ("rigid_equip_nap_ammopouch01_lod1", 0u), ("rigid_equip_nap_backpack_french_lod1", 13u) })
            {
                var mesh = Assert.IsType<ImportedMesh>(composed.Model.SubObjects.Single(s => s.DisplayName == name).RenderObject);
                Assert.Equal(Triangle.Length, mesh.Vertices.Count());
                for (var i = 0; i < Triangle.Length; i++)
                {
                    // Source space: the item is in bone space, so source = item + bone world. Source to engine: (z, -x, y).
                    var source = Triangle[i] + BoneWorld((int)bone);
                    AssertNear(new Vector3(source.Z, -source.X, source.Y), mesh.Vertices[i].Position);
                    Assert.Equal(bone, mesh.Vertices[i].BoneIndex0);
                    Assert.Equal(1f, mesh.Vertices[i].BoneWeight0, Tolerance);
                }
            }
        }, content);
    }

    /// <summary>Test 4. Bones 1, 2, 3, 29, 30 and -1 are not carried: each item is not attached and gets a bone diagnostic.</summary>
    [Fact]
    public void UncarriedBonesAndNoBoneGiveBoneNotCarriedWithADiagnostic()
    {
        (string Item, int Bone)[] items =
        [
            ("nap_alpha", 1), ("nap_bravo", 2), ("nap_charlie", 3), ("nap_delta", 29), ("nap_echo", 30), ("nap_foxtrot", -1),
        ];
        var content = Content(
            Array.Empty<(string, IReadOnlyList<string>)>(),
            items.Select((x, i) => (i % 2 == 0 ? "ambient" : "personal", x.Item)).ToArray(),
            items.Select(x => new LibPart(Mesh1, "rigid_equip_" + x.Item + "_lod1", x.Bone)).ToList());
        WarscapeTestHelpers.Mount(fileSystem =>
        {
            var diagnostics = new ExternalImportDiagnostics();
            var composed = new NapoleonSoldierComposer(fileSystem, diagnostics).Compose(Unit, Faction, 0, Seed, attachEquipment: true);

            Assert.Equal(items.Length, composed.EquipmentPicks.Count);
            foreach (var (item, bone) in items)
            {
                var pick = composed.EquipmentPicks.Single(p => p.Item == item);
                Assert.False(pick.Attached);
                Assert.Equal(WarscapeEquipmentRules.BoneNotCarriedReason, pick.Reason);
            }

            Assert.Equal(items.Length, diagnostics.Entries.Count(e => e.Reason == WarscapeEquipmentRules.BoneNotCarriedReason));
            Assert.Equal(composed.Picks.Count, composed.Model.SubObjects.Count);
        }, content);
    }

    /// <summary>Test 5. An unresolved item gets a diagnostic, and the rest of the soldier composes with its carried item attached.</summary>
    [Fact]
    public void UnresolvedItemGetsADiagnosticAndTheRestOfTheSoldierComposes()
    {
        var content = Content(
            Array.Empty<(string, IReadOnlyList<string>)>(),
            new[] { ("ambient", "nap_ammopouch"), ("personal", "nap_missing") },
            new[] { new LibPart(Mesh1, "rigid_equip_nap_ammopouch_lod1", 0) });
        WarscapeTestHelpers.Mount(fileSystem =>
        {
            var diagnostics = new ExternalImportDiagnostics();
            var composed = new NapoleonSoldierComposer(fileSystem, diagnostics).Compose(Unit, Faction, 0, Seed, attachEquipment: true);

            var missing = composed.EquipmentPicks.Single(p => p.Item == "nap_missing");
            Assert.False(missing.Attached);
            Assert.Null(missing.Name);
            Assert.Equal(WarscapeEquipmentRules.ItemUnresolvedReason, missing.Reason);
            var diagnostic = Assert.Single(diagnostics.Entries, e => e.Reason == WarscapeEquipmentRules.ItemUnresolvedReason);
            Assert.Contains("nap_missing", diagnostic.Slot);

            var ammopouch = composed.EquipmentPicks.Single(p => p.Item == "nap_ammopouch");
            Assert.True(ammopouch.Attached);
            Assert.Contains(composed.Model.SubObjects, sub => sub.DisplayName == "rigid_equip_nap_ammopouch_lod1");
            Assert.Equal(composed.Picks.Count + 1, composed.Model.SubObjects.Count);
        }, content);
    }

    /// <summary>
    /// Test 6. A kind the variant lists and the theme does not draw gives <c>equipment_choice_not_in_theme</c>, once with
    /// each wording: the theme slot is empty, and the theme slot does not name the kind.
    /// </summary>
    [Fact]
    public void VariantKindNotNamedByThemeIsReportedWithEitherWording()
    {
        var content = Content(
            new (string, IReadOnlyList<string>)[]
            {
                ("equipment_ambient", new[] { "rigid_equip_nap_ammopouch01", "rigid_equip_euro_bag01", "rigid_equip_euro_bag02" }),
                ("equipment_personal", new[] { "rigid_equip_euro_flask01" }),
            },
            new[] { ("ambient", "nap_ammopouch") },
            new[] { new LibPart(Mesh1, "rigid_equip_nap_ammopouch01_lod1", 0) });
        WarscapeTestHelpers.Mount(fileSystem =>
        {
            var diagnostics = new ExternalImportDiagnostics();
            var composed = new NapoleonSoldierComposer(fileSystem, diagnostics).Compose(Unit, Faction, 0, Seed, attachEquipment: true);

            var bag = composed.EquipmentPicks.Single(p => p.Item == "euro_bag");
            Assert.False(bag.Attached);
            Assert.Null(bag.Name);
            Assert.Null(bag.Bone);
            Assert.Equal(2, bag.ChoiceCount);
            Assert.Equal(WarscapeEquipmentRules.ChoiceNotInThemeReason, bag.Reason);

            var flask = composed.EquipmentPicks.Single(p => p.Item == "euro_flask");
            Assert.Equal(1, flask.ChoiceCount);
            Assert.Equal(WarscapeEquipmentRules.ChoiceNotInThemeReason, flask.Reason);

            var listed = diagnostics.Entries.Where(e => e.Reason == WarscapeEquipmentRules.ChoiceNotInThemeReason).ToList();
            Assert.Equal(2, listed.Count);
            Assert.Contains(listed, e => e.Slot!.Contains("'equipment_ambient' with 2 choices", StringComparison.Ordinal)
                && e.Slot.Contains("the theme 'nap_eq_theme' ambient slot does not name it", StringComparison.Ordinal));
            Assert.Contains(listed, e => e.Slot!.Contains("'equipment_personal' with 1 choices", StringComparison.Ordinal)
                && e.Slot.Contains("the theme 'nap_eq_theme' personal slot is empty (the unit carries none)", StringComparison.Ordinal));
            Assert.True(composed.EquipmentPicks.Single(p => p.Item == "nap_ammopouch").Attached);
        }, content);
    }

    /// <summary>
    /// Test 7. With attachEquipment true, the part picks, the musket pick, and the body plus musket vertex data equal the
    /// false output. With both flags false, nothing extra is attached.
    /// </summary>
    [Fact]
    public void AttachingEquipmentLeavesPartsMusketAndBodyPlusMusketVertexDataUnchanged()
    {
        var content = Content(
            new[] { ("equipment_ambient", (IReadOnlyList<string>)new[] { "rigid_equip_nap_ammopouch01" }) },
            new[] { ("ambient", "nap_ammopouch") },
            new[]
            {
                new LibPart(Mesh1, "rigid_equip_nap_ammopouch01_lod1", 0),
                new LibPart(Mesh1, Musket + "_lod1", MusketBone),
            },
            musket: true);
        WarscapeTestHelpers.Mount(fileSystem =>
        {
            var composer = new NapoleonSoldierComposer(fileSystem, null);
            var plain = composer.Compose(Unit, Faction, 2, Seed, attachWeapon: true, attachEquipment: false);
            var equipped = composer.Compose(Unit, Faction, 2, Seed, attachWeapon: true, attachEquipment: true);

            Assert.NotNull(plain.Weapon);
            Assert.Equal(plain.Picks, equipped.Picks);
            Assert.Equal(plain.Weapon, equipped.Weapon);
            Assert.Equal(plain.EmptySlots, equipped.EmptySlots);
            var count = plain.Model.SubObjects.Count;
            Assert.Equal(Signature(plain.Model.SubObjects), Signature(equipped.Model.SubObjects.Take(count)));
            Assert.True(equipped.Model.SubObjects.Count > count);
            Assert.EndsWith("#equipment", equipped.Model.Name, StringComparison.Ordinal);
            Assert.DoesNotContain("#equipment", plain.Model.Name, StringComparison.Ordinal);
            Assert.Empty(plain.EquipmentPicks);

            var none = composer.Compose(Unit, Faction, 2, Seed, attachWeapon: false, attachEquipment: false);
            Assert.Empty(none.EquipmentPicks);
            Assert.Equal(none.Picks.Count, none.Model.SubObjects.Count);
            Assert.DoesNotContain(none.Model.SubObjects, sub => sub.DisplayName.StartsWith("rigid_equip_", StringComparison.Ordinal));
        }, content);
    }

    /// <summary>
    /// The NAPOLEON unit. Its variant lists the given equipment choices (name only, no mesh) under their category, and
    /// its theme slots hold the given items. The libraries hold the given parts. The reference is a 32-bone chain, bone b
    /// translating (0, BoneStep * b, 0) from its parent, so bones 13 and 30 exist.
    /// </summary>
    private static WarscapeSyntheticContent Content(
        IReadOnlyList<(string Category, IReadOnlyList<string> Names)> equipment,
        IReadOnlyList<(string Slot, string Item)> themeItems,
        IReadOnlyList<LibPart> libraryParts,
        bool musket = false)
    {
        var content = WarscapeSyntheticContent.Standard(WarscapeTitle.Napoleon);
        var schemas = content.Schemas;
        content.AddRow(schemas.Units, ("key", Unit), ("class", "infantry_line"));
        content.AddStatsRow(Unit, "trained", "euroline", Theme);
        content.AddRow(schemas.Uniforms!, ("uniform_name", "french_fusiliers"), ("faction", Faction), ("filename", UniformFile), ("unit", Unit));

        var themeValues = new List<(string Column, object? Value)> { ("theme", Theme) };
        foreach (var slot in themeItems.Select(x => x.Slot).Distinct(StringComparer.Ordinal))
        {
            themeValues.Add((slot, "eq_key_" + slot));
        }

        content.AddRow(schemas.EquipmentThemes, themeValues.ToArray());
        foreach (var (slot, item) in themeItems)
        {
            content.AddRow(schemas.EquipmentItems, ("equipment_item", item), ("equipment_key", "eq_key_" + slot));
        }

        var categories = new List<SyntheticVrntCategory>
        {
            new("Heads", new[] { new SyntheticVrntChoice("unitmodels/parts/head_b", "unitmodels/parts/textures/head_b") }),
        };
        foreach (var (category, names) in equipment)
        {
            categories.Add(new SyntheticVrntCategory(category, names.Select(n => new SyntheticVrntChoice(n, string.Empty)).ToList()));
        }

        if (musket)
        {
            categories.Add(new SyntheticVrntCategory("equipment_primary_weapon", new[] { new SyntheticVrntChoice(Musket, string.Empty) }));
        }

        content.AddBytes(VariantPath, SyntheticVrntBuilder.Build(0, categories));
        content.AddBytes("animations/reference/tpose.anim", ChainReference());
        content.AddBytes("unitmodels/parts/head_b.variant_part_mesh", NapoleonSoldierSynthetic.HeadBytes());
        content.AddBytes("unitmodels/parts/textures/head_b_diffuse.dds", NapoleonSoldierSynthetic.Dds());
        content.AddBytes("variantmodels/equipment/texture_diffuse.dds", NapoleonSoldierSynthetic.Dds());
        content.AddBytes("variantmodels/equipment/texture2_diffuse.dds", NapoleonSoldierSynthetic.Dds());
        foreach (var library in new[] { Mesh1, Mesh2 })
        {
            var parts = libraryParts.Where(p => p.Library == library).ToList();
            if (parts.Count > 0)
            {
                content.AddBytes(library, LibraryBytes(parts));
            }
        }

        return content;
    }

    private sealed record LibPart(string Library, string Name, int Bone);

    /// <summary>A VMPF format 2 equipment library holding each part as the same triangle, in its bone's space.</summary>
    private static byte[] LibraryBytes(IReadOnlyList<LibPart> parts)
    {
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, Encoding.ASCII, leaveOpen: true))
        {
            writer.Write(Encoding.ASCII.GetBytes("VMPF"));
            writer.Write(0u);
            writer.Write(2u);
            writer.Write(0u);
            writer.Write((uint)parts.Count);
            writer.Write((uint)(parts.Count * Triangle.Length));
            writer.Write((uint)(parts.Count * 3));
            writer.Write(0u);
            writer.Write(0u);
            foreach (var part in parts)
            {
                WriteField(writer, part.Name, 80);
                writer.Write(part.Bone);
                writer.Write((uint)Triangle.Length);
                writer.Write(3u);
                foreach (var position in Triangle)
                {
                    writer.Write(position.X);
                    writer.Write(position.Y);
                    writer.Write(position.Z);
                    writer.Write(0f);
                    writer.Write(0f);
                    writer.Write(1f);
                    writer.Write(0f);
                    writer.Write(0f);
                    writer.Write(0f);
                    writer.Write(new byte[VertexTail]);
                }

                writer.Write((ushort)0);
                writer.Write((ushort)1);
                writer.Write((ushort)2);
            }
        }

        return stream.ToArray();
    }

    /// <summary>Bytes 36 to 63 of a library vertex: the part the reader does not decode.</summary>
    private const int VertexTail = 28;

    private static void WriteField(BinaryWriter writer, string text, int size)
    {
        var bytes = new byte[size];
        Encoding.Unicode.GetBytes(text).CopyTo(bytes, 0);
        writer.Write(bytes);
    }

    /// <summary>
    /// Source-space bind world of a bone. Bones 0 to 2 are the three-bone reference of <see cref="NapoleonSoldierSynthetic"/>,
    /// which the head part's joint fit requires. Bones above 2 extend the spine by <see cref="BoneStep"/> each.
    /// </summary>
    private static Vector3 BoneWorld(int bone)
    {
        return bone switch
        {
            0 => Vector3.Zero,
            1 => new Vector3(0f, 1f, 0f),
            2 => new Vector3(0f, 1.5f, 0f),
            _ => new Vector3(0f, 1.5f + BoneStep * (bone - 2), 0f),
        };
    }

    private static byte[] ChainReference()
    {
        var bones = new List<(string Name, int Parent)>();
        var frame = new List<(Vector3 Translation, Quaternion Rotation)>();
        for (var b = 0; b < ChainLength; b++)
        {
            bones.Add(("bone" + b, b - 1));
            frame.Add((b == 0 ? Vector3.Zero : BoneWorld(b) - BoneWorld(b - 1), Quaternion.Identity));
        }

        return SyntheticAnimBuilder.Build(bones, new IReadOnlyList<(Vector3 Translation, Quaternion Rotation)>[] { frame });
    }

    private static string? BaseColourPath(ImportedMesh mesh)
    {
        return mesh.Materials.Single().PbrMetallicRoughness!.BaseColorTexture!.ImageSource.VirtualPath;
    }

    /// <summary>Display name and vertex data of each sub-object, in order. Equal lists mean equal geometry and skinning.</summary>
    private static List<string> Signature(IEnumerable<ImportedSubObject> subs)
    {
        return subs.Select(sub =>
        {
            var mesh = Assert.IsType<ImportedMesh>(sub.RenderObject);
            var vertices = mesh.Vertices.Select(v => $"{v.Position}/{v.Normal}/{v.BoneIndex0}/{v.BoneWeight0}");
            return sub.DisplayName + "|" + string.Join(";", vertices);
        }).ToList();
    }

    private static void AssertNear(Vector3 expected, Vector3 actual)
    {
        Assert.True(Vector3.Distance(expected, actual) <= Tolerance, $"expected {expected}, actual {actual}");
    }
}

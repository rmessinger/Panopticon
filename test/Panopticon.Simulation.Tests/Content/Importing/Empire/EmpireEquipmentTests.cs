using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.Shogun2;
using Panopticon.Content.Importing.Warscape;
using Panopticon.Tests.Content.Importing.Shogun2;
using Panopticon.Tests.Data.Dds;
using Xunit;

namespace Panopticon.Tests.Content.Importing.Empire;

/// <summary>
/// Synthetic checks for the non-primary equipment of a composed EMPIRE soldier. The unit, theme, and records are
/// built here, so no install is needed. Each test names its number in the c13f-empire brief.
/// </summary>
public sealed class EmpireEquipmentTests
{
    private const string Unit = "eq_unit";
    private const string Theme = "eq_theme";
    private const string MusketItem = "eq_musket";
    private const string MusketRecord = "rigid_equip_eq_musket01";
    private const string EquipmentPath = "unitmodels/euro_equipment.variant_weighted_mesh";
    private const string Lod1Path = "unitmodels/euro_line_infantry_lod1.variant_weighted_mesh";
    private const string ReferencePath = "animations/reference/tpose.anim";
    private const string TextureBase = "UnitModels/Textures/Euro_line_Infantry";
    private const uint Dxt1FourCc = 0x31545844;
    private const int Seed = 1;
    private const int ChainLength = 32;
    private const uint MusketBone = 30;
    private const float BoneStep = 0.1f;
    private const float Tolerance = 1e-5f;

    private static readonly Vector3[] ItemPositions =
    [
        new Vector3(0.1f, 0f, 0f),
        new Vector3(0f, 0.2f, 0f),
        new Vector3(0f, 0f, 0.3f),
    ];

    /// <summary>Test 1. A theme item with several records: the pick is deterministic and varies with soldier and seed.</summary>
    [Fact]
    public void ThemeItemWithSeveralRecordsPicksDeterministicallyAndVariesWithSoldierAndSeed()
    {
        var records = Enumerable.Range(1, 4).Select(n => Record($"rigid_equip_eq_flask{n:D2}", 0)).ToArray();
        var content = Content(records, ("ambient", "eq_flask"));
        WarscapeTestHelpers.Mount(fileSystem =>
        {
            var composer = new EmpireSoldierComposer(fileSystem, null);
            string Pick(int soldier, int seed)
            {
                var pick = composer.Compose(Unit, soldier, seed, includeWeapon: false, includeEquipment: true).Equipment.Single();
                Assert.Equal(records.Length, pick.ChoiceCount);
                return pick.Name!;
            }

            var names = records.Select(r => r.Name).ToHashSet(StringComparer.Ordinal);
            Assert.Equal(Pick(3, Seed), Pick(3, Seed));
            Assert.Contains(Pick(0, Seed), names);
            Assert.True(Enumerable.Range(0, 8).Select(soldier => Pick(soldier, Seed)).Distinct(StringComparer.Ordinal).Count() > 1);
            Assert.True(Enumerable.Range(1, 8).Select(seed => Pick(0, seed)).Distinct(StringComparer.Ordinal).Count() > 1);
        }, content);
    }

    /// <summary>Test 2. Attachment on bone 0 and bone 13: each vertex lands at the item position through that bone's bind world, weight 1.</summary>
    [Fact]
    public void AttachmentOnBoneZeroAndBoneThirteenLandsEachVertexThroughTheBindWorldWithWeightOne()
    {
        var records = new[] { Record("rigid_equip_eq_flask01", 0), Record("rigid_equip_eq_pack01", 13) };
        var content = Content(records, ("ambient", "eq_flask"), ("ambient", "eq_pack"));
        WarscapeTestHelpers.Mount(fileSystem =>
        {
            var composed = new EmpireSoldierComposer(fileSystem, new ExternalImportDiagnostics())
                .Compose(Unit, 0, Seed, includeWeapon: false, includeEquipment: true);
            foreach (var (item, bone) in new[] { ("rigid_equip_eq_flask01", 0u), ("rigid_equip_eq_pack01", 13u) })
            {
                var sub = composed.Model.SubObjects.Single(s => s.DisplayName == item);
                var mesh = Assert.IsType<ImportedMesh>(sub.RenderObject);
                Assert.Equal(ItemPositions.Length, mesh.Vertices.Count());
                for (var i = 0; i < ItemPositions.Length; i++)
                {
                    // Source space: the bind world of bone b is a translation of (0, BoneStep * b, 0). Source to engine: (z, -x, y).
                    var source = ItemPositions[i] + BoneWorld(bone);
                    AssertNear(new Vector3(source.Z, -source.X, source.Y), mesh.Vertices[i].Position);
                    Assert.Equal(bone, mesh.Vertices[i].BoneIndex0);
                    Assert.Equal(1f, mesh.Vertices[i].BoneWeight0, Tolerance);
                }
            }
        }, content);
    }

    /// <summary>Test 3. Items on bones 1, 2, 3, 29, and 30 in non-primary slots are not attached and each gets a bone diagnostic.</summary>
    [Fact]
    public void ItemsOnUncarriedBonesAreNotAttachedAndEachGetsADiagnostic()
    {
        // Item names carry no trailing digits: the record rule is ^rigid_equip_<item>[0-9]+$, so "eq_b2" would match "eq_b29".
        (string Item, uint Bone)[] items = [("eq_alpha", 1), ("eq_bravo", 2), ("eq_charlie", 3), ("eq_delta", 29), ("eq_echo", 30)];
        var records = items.Select(x => Record("rigid_equip_" + x.Item + "01", x.Bone)).ToArray();
        var content = Content(records,
            ("secondary_weapon", "eq_alpha"),
            ("defensive", "eq_bravo"),
            ("personal", "eq_charlie"),
            ("ambient", "eq_delta"),
            ("ambient", "eq_echo"));
        WarscapeTestHelpers.Mount(fileSystem =>
        {
            var diagnostics = new ExternalImportDiagnostics();
            var composed = new EmpireSoldierComposer(fileSystem, diagnostics)
                .Compose(Unit, 0, Seed, includeWeapon: false, includeEquipment: true);

            Assert.Equal(items.Length, composed.Equipment.Count);
            foreach (var (item, bone) in items)
            {
                var pick = composed.Equipment.Single(p => p.Item == item);
                Assert.False(pick.Attached);
                Assert.Equal(WarscapeEquipmentRules.BoneNotCarriedReason, pick.Reason);
                Assert.Equal(bone, pick.Bone);
                Assert.Contains(diagnostics.Entries, e => e.Reason == WarscapeEquipmentRules.BoneNotCarriedReason
                    && (e.Slot ?? string.Empty).Contains("item '" + item + "'", StringComparison.Ordinal));
            }

            Assert.Equal(items.Length, diagnostics.Entries.Count(e => e.Reason == WarscapeEquipmentRules.BoneNotCarriedReason));
            Assert.Equal(composed.Parts.Count, composed.Model.SubObjects.Count);
            Assert.DoesNotContain(composed.Model.SubObjects, sub => sub.FullName.Contains(".equipment.", StringComparison.Ordinal));
        }, content);
    }

    /// <summary>Test 4. An item with no record gets an unresolved diagnostic and composition continues with the other items.</summary>
    [Fact]
    public void ItemWithoutRecordIsUnresolvedWithADiagnosticAndCompositionContinues()
    {
        var content = Content(new[] { Record("rigid_equip_eq_flask01", 0) }, ("ambient", "eq_flask"), ("ambient", "eq_missing"));
        WarscapeTestHelpers.Mount(fileSystem =>
        {
            var diagnostics = new ExternalImportDiagnostics();
            var composed = new EmpireSoldierComposer(fileSystem, diagnostics)
                .Compose(Unit, 0, Seed, includeWeapon: false, includeEquipment: true);

            var missing = composed.Equipment.Single(p => p.Item == "eq_missing");
            Assert.False(missing.Attached);
            Assert.Null(missing.Name);
            Assert.Null(missing.Bone);
            Assert.Equal(0, missing.ChoiceCount);
            Assert.Equal(WarscapeEquipmentRules.ItemUnresolvedReason, missing.Reason);
            Assert.Single(diagnostics.Entries, e => e.Reason == WarscapeEquipmentRules.ItemUnresolvedReason);
            Assert.Contains("eq_missing", diagnostics.Entries.Single(e => e.Reason == WarscapeEquipmentRules.ItemUnresolvedReason).Slot);

            var flask = composed.Equipment.Single(p => p.Item == "eq_flask");
            Assert.True(flask.Attached);
            Assert.Contains(composed.Model.SubObjects, sub => sub.DisplayName == "rigid_equip_eq_flask01");
        }, content);
    }

    /// <summary>Test 5. With includeEquipment true the parts, the musket, and the body plus musket vertex data equal the false output.</summary>
    [Fact]
    public void IncludingEquipmentLeavesPartsMusketAndBodyPlusMusketVertexDataUnchanged()
    {
        var content = Content(new[] { Record("rigid_equip_eq_flask01", 0), Record("rigid_equip_eq_pack01", 13) },
            ("ambient", "eq_flask"), ("ambient", "eq_pack"));
        WarscapeTestHelpers.Mount(fileSystem =>
        {
            var composer = new EmpireSoldierComposer(fileSystem, null);
            var plain = composer.Compose(Unit, 2, Seed, includeWeapon: true, includeEquipment: false);
            var equipped = composer.Compose(Unit, 2, Seed, includeWeapon: true, includeEquipment: true);

            Assert.NotNull(plain.Weapon);
            Assert.Equal(plain.Parts, equipped.Parts);
            Assert.Equal(plain.Weapon, equipped.Weapon);
            var count = plain.Model.SubObjects.Count;
            Assert.Equal(Signature(plain.Model.SubObjects), Signature(equipped.Model.SubObjects.Take(count)));
            Assert.True(equipped.Model.SubObjects.Count > count);
            Assert.EndsWith("#equipped", equipped.Model.Name, StringComparison.Ordinal);
            Assert.DoesNotContain("#equipped", plain.Model.Name, StringComparison.Ordinal);
        }, content);
    }

    /// <summary>Test 6. With includeEquipment false (the default) nothing extra is attached and no equipment is reported.</summary>
    [Fact]
    public void IncludeEquipmentFalseAttachesNothingExtra()
    {
        var content = Content(new[] { Record("rigid_equip_eq_flask01", 0), Record("rigid_equip_eq_pack01", 13) },
            ("ambient", "eq_flask"), ("ambient", "eq_pack"));
        WarscapeTestHelpers.Mount(fileSystem =>
        {
            var diagnostics = new ExternalImportDiagnostics();
            var composed = new EmpireSoldierComposer(fileSystem, diagnostics).Compose(Unit, 0, Seed, includeWeapon: false);

            Assert.Empty(composed.Equipment);
            Assert.Equal(composed.Parts.Count, composed.Model.SubObjects.Count);
            Assert.DoesNotContain(composed.Model.SubObjects, sub => sub.FullName.Contains(".equipment.", StringComparison.Ordinal));
            Assert.DoesNotContain(diagnostics.Entries, e => e.Reason == WarscapeEquipmentRules.ItemUnresolvedReason
                || e.Reason == WarscapeEquipmentRules.BoneNotCarriedReason);
            Assert.DoesNotContain("#equipped", composed.Model.Name, StringComparison.Ordinal);
        }, content);
    }

    /// <summary>
    /// Empire fix. A record with no vertices or indices is never pooled, so the item resolves to the record with geometry
    /// and the composer does not throw on the empty one.
    /// </summary>
    [Fact]
    public void EmptyRecordIsNotPooledSoTheItemResolvesToTheRecordWithGeometry()
    {
        var empty = new WarscapeWeightedEquipmentSpec
        {
            Name = "rigid_equip_eq_flask01",
            Code = 0,
            Mesh = new WarscapeRigidMeshSpec
            {
                Version = 5,
                DiffuseFlag = 1,
                Diffuse = @"RigidModels\DummyTextures\eq_diffuse",
                Vertices = [],
                Indices = [],
            },
        };
        var content = Content(new[] { empty, Record("rigid_equip_eq_flask02", 0) }, ("ambient", "eq_flask"));
        WarscapeTestHelpers.Mount(fileSystem =>
        {
            var composer = new EmpireSoldierComposer(fileSystem, null);
            for (var soldier = 0; soldier < 8; soldier++)
            {
                var pick = composer.Compose(Unit, soldier, Seed, includeWeapon: false, includeEquipment: true).Equipment.Single();
                Assert.True(pick.Attached);
                Assert.Equal("rigid_equip_eq_flask02", pick.Name);
                Assert.Equal(1, pick.ChoiceCount);
            }
        }, content);
    }

    /// <summary>
    /// The EMPIRE unit with a 32-bone chain reference (bone b translates (0, BoneStep * b, 0) from its parent), a weighted
    /// body on bones 0, 13, and 30, the equipment file with the musket record plus <paramref name="records"/>, and one
    /// theme whose slots hold the given items.
    /// </summary>
    private static WarscapeSyntheticContent Content(IReadOnlyList<WarscapeWeightedEquipmentSpec> records, params (string Slot, string Item)[] items)
    {
        var content = WarscapeSyntheticContent.Standard(WarscapeTitle.Empire);
        var schemas = content.Schemas;
        content.AddRow(schemas.Units, ("key", Unit), ("class", "infantry_line"));
        content.AddStatsRow(Unit, "trained", "euroline", Theme);

        var slotItems = new List<(string Slot, string Item)> { ("primary_weapon", MusketItem) };
        slotItems.AddRange(items);
        var themeValues = new List<(string Column, object? Value)> { ("theme", Theme) };
        foreach (var slot in slotItems.Select(x => x.Slot).Distinct(StringComparer.Ordinal))
        {
            themeValues.Add((slot, SlotKey(slot)));
        }

        content.AddRow(schemas.EquipmentThemes, themeValues.ToArray());
        foreach (var (slot, item) in slotItems)
        {
            content.AddRow(schemas.EquipmentItems, ("equipment_item", item), ("equipment_key", SlotKey(slot)));
        }

        var all = new List<WarscapeWeightedEquipmentSpec> { Record(MusketRecord, MusketBone) };
        all.AddRange(records);
        content.AddBytes(ReferencePath, ChainReference());
        content.AddBytes(Lod1Path, WarscapeWeightedBuilder.Build(new WarscapeWeightedFileSpec { Parts = [BodyPart()] }));
        content.AddBytes(EquipmentPath, WarscapeWeightedBuilder.Build(new WarscapeWeightedFileSpec { Equipment = all }));
        content.AddBytes(TextureBase + "_diffuse.dds", SyntheticDdsBuilder.Build(4, 4, Dxt1FourCc, SyntheticDdsBuilder.BuildPayload(4, 4, 8)));
        return content;
    }

    private static string SlotKey(string slot)
    {
        return "eq_key_" + slot;
    }

    private static WarscapeWeightedEquipmentSpec Record(string name, uint code)
    {
        return new WarscapeWeightedEquipmentSpec
        {
            Name = name,
            Code = code,
            Mesh = new WarscapeRigidMeshSpec
            {
                Version = 5,
                DiffuseFlag = 1,
                Diffuse = @"RigidModels\DummyTextures\eq_diffuse",
                Vertices = ItemPositions.Select(p => RigidVertexSpec.At(p, Vector3.UnitZ, Vector2.Zero)).ToArray(),
                Indices = [0u, 1u, 2u],
            },
        };
    }

    private static WarscapeWeightedPartSpec BodyPart()
    {
        return new WarscapeWeightedPartSpec
        {
            Name = "body",
            Vertices = [Blend(0, 13), Blend(13, MusketBone), Blend(MusketBone, 0)],
            Indices = [0u, 1u, 2u],
        };
    }

    /// <summary>
    /// A vertex split evenly between two joints, each local position the negated bind world, so both bind to the origin
    /// (zero spread). The importer needs two-influence vertices to fit the skeleton.
    /// </summary>
    private static WarscapeWeightedVertexSpec Blend(uint first, uint second)
    {
        return new WarscapeWeightedVertexSpec
        {
            Influences =
            [
                new WarscapeWeightedInfluenceSpec(first, -BoneWorld(first), Vector3.UnitZ, 0.5f),
                new WarscapeWeightedInfluenceSpec(second, -BoneWorld(second), Vector3.UnitZ, 0.5f),
            ],
        };
    }

    private static Vector3 BoneWorld(uint bone)
    {
        return new Vector3(0f, BoneStep * bone, 0f);
    }

    private static byte[] ChainReference()
    {
        var bones = new List<(string Name, int Parent)>();
        var frame = new List<(Vector3 Translation, Quaternion Rotation)>();
        for (var b = 0; b < ChainLength; b++)
        {
            bones.Add(("bone" + b, b - 1));
            frame.Add((b == 0 ? Vector3.Zero : new Vector3(0f, BoneStep, 0f), Quaternion.Identity));
        }

        return SyntheticAnimBuilder.Build(bones, new IReadOnlyList<(Vector3 Translation, Quaternion Rotation)>[] { frame });
    }

    /// <summary>
    /// Display name and vertex data of each sub-object, in order. The full name carries the model name, which differs by
    /// the <c>#equipped</c> suffix, so the display name stands in for it. Equal lists mean equal geometry and skinning.
    /// </summary>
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

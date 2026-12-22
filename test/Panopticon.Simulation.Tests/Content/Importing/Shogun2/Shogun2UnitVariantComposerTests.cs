using System;
using System.IO;
using System.Linq;
using System.Numerics;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.Shogun2;
using Panopticon.FileFormats.Pack;
using Panopticon.FileFormats.Shogun2;
using Panopticon.IO;
using Xunit;

namespace Panopticon.Tests.Content.Importing.Shogun2;

/// <summary>
/// Pick determinism, selection hash vectors, composition merge with cache reuse, and resolver row and mount
/// selection. Install-free: packs are <see cref="MemoryFileSystem"/> instances and DB tables come from
/// <see cref="SyntheticDbTableBuilder"/>. The resolver checks share this file (no separate resolver test file).
/// </summary>
public sealed class Shogun2UnitVariantComposerTests
{
    private const string VariantPath = "variantmodels/units/test_unit.soldier.unit_variant";
    private const string ManClip = "animations/shogun_animation/battle/men/reference/shogun2_tpose.anim";
    private const string TestStem = "variantmodels/unitparts/test/tex/texture";
    private static readonly byte[] Flat = { 128, 128, 255 };

    [Fact]
    public void SamePickIsDeterministicAndEveryChoiceAppearsWithinTolerance()
    {
        var file = Parse(2, new[] { Slot("heads", 4) });

        var first = Signature(file, 7, 1);
        Assert.Equal(first, Signature(file, 7, 1));

        var counts = new int[4];
        for (var soldier = 0; soldier < 200; soldier++)
        {
            var picks = Shogun2UnitVariantComposer.PickChoices(file, "test_unit", "soldier", soldier, 1);
            counts[picks.Single().ChoiceIndex]++;
        }

        // Uniform share is 25%; each choice must fall within 25% +/- 10 points.
        foreach (var count in counts)
        {
            Assert.InRange(count / 200.0, 0.15, 0.35);
        }
    }

    [Fact]
    public void ChangingTheSeedChangesSomeSignaturesAmongFiftySoldiers()
    {
        var file = Parse(2, new[] { Slot("heads", 4), Slot("torsos", 3) });

        var changed = Enumerable.Range(0, 50).Count(soldier => Signature(file, soldier, 1) != Signature(file, soldier, 2));

        Assert.True(changed > 0);
    }

    [Fact]
    public void SelectionHashMatchesIndependentlyComputedFnv1aVectors()
    {
        // Expected values come from a Python FNV-1a 32-bit script over the UTF-8 bytes of each string (offset
        // basis 0x811c9dc5, prime 0x01000193). The same script reproduces the standard FNV-1a vectors for ""
        // (0x811c9dc5) and "a" (0xe40c292c) before it produced the two values below.
        Assert.Equal(0x021C8509u, Shogun2UnitVariantResolver.SelectionHash(1, "a", "soldier", 0));
        Assert.Equal(0x011C8376u, Shogun2UnitVariantResolver.SelectionHash(1, "a", "soldier", 1));
        Assert.Equal(0x5B6DF1CEu, Shogun2UnitVariantResolver.SelectionHash(1, "a", "mount", 0));
    }

    [Fact]
    public void ComposerMergesTwoSlotsIntoOneSkeletonWithUniqueNamesAndCachesEachPartOnce()
    {
        var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile(ManClip, TwoBoneClip());
        fileSystem.AddFile(HeadA, SkinnedPart(0));
        fileSystem.AddFile(HeadB, SkinnedPart(1));
        fileSystem.AddFile(Torso, SkinnedPart(1));
        fileSystem.AddFile(VariantPath, SyntheticVrntBuilder.Build(2, new[]
        {
            new SyntheticVrntCategory("heads", new[]
            {
                new SyntheticVrntChoice(@"variantmodels\unitparts\test\heads\a\mesh", TestStem),
                new SyntheticVrntChoice(@"variantmodels\unitparts\test\heads\b\mesh", TestStem),
            }),
            new SyntheticVrntCategory("torsos", new[]
            {
                new SyntheticVrntChoice(@"variantmodels\unitparts\test\torsos\c\mesh", TestStem),
            }),
        }));
        var context = new AssetImportContext(fileSystem, null);
        var cache = new Shogun2PartCache();

        var soldiers = Enumerable.Range(0, 5)
            .Select(soldier => Shogun2UnitVariantComposer.Compose(VariantPath, "test_unit", "soldier", soldier, 1, context, cache))
            .ToList();

        for (var index = 0; index < soldiers.Count; index++)
        {
            var soldier = soldiers[index];
            var model = soldier.Model;
            Assert.Equal(ImportedSkeletonOrigin.Embedded, model.SkeletonOrigin);
            Assert.Equal(2, model.Skeleton.Bones.Count);
            Assert.Equal($"{VariantPath}#soldier#{index}", model.Name);
            Assert.Equal(soldier.Picks.Count, model.SubObjects.Count);
            Assert.Equal(model.SubObjects.Count, model.SubObjects.Select(s => s.FullName).Distinct(StringComparer.Ordinal).Count());
            for (var i = 0; i < soldier.Picks.Count; i++)
            {
                var pick = soldier.Picks[i];
                Assert.StartsWith($"{pick.Slot}.{pick.ChoiceIndex}.", model.SubObjects[i].FullName, StringComparison.Ordinal);
            }

            Assert.Equal(0, soldier.RigidPartCount);
        }

        var distinctParts = soldiers
            .SelectMany(s => s.Picks)
            .Select(p => p.MeshPath + "|" + p.TextureStem)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Count();
        var totalPicks = soldiers.Sum(s => s.Picks.Count);
        Assert.Equal(distinctParts, cache.Imports);
        Assert.Equal(totalPicks - distinctParts, cache.Hits);
        Assert.Equal(distinctParts, cache.Count);
    }

    [Fact]
    public void ResolverPicksTheFactionRowWhenAskedAndTheDefaultOtherwise()
    {
        var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile(@"variantmodels\units\ashigaru_inf_yari_ashigaru.soldier.unit_variant", new byte[] { 0 });
        fileSystem.AddFile(@"variantmodels\units\ikko_inf_yari_ashigaru.soldier.unit_variant", new byte[] { 0 });
        fileSystem.AddFile(@"variantmodels\units\optional_soldier.soldier.unit_variant", new byte[] { 0 });
        var resolver = CreateResolver(fileSystem, new object?[][]
        {
            new object?[] { "Default_Yari_Ashigaru", null, "Ashigaru_Inf_Yari_Ashigaru", "Inf_Spear_Yari_Ashigaru", "Samurai_Inf_Yari_Ashigaru", "Ashigaru_Inf_Yari_Ashigaru", null, null },
            new object?[] { "Ikko_Yari_Ashigaru", "ikko_ikki", "Ikko_Inf_Yari_Ashigaru", "Inf_Spear_Yari_Ashigaru", null, null, null, null },
            new object?[] { "Optional_Yari", null, "Optional_Soldier", "Inf_Optional", null, "Absent_Bearer", null, null },
        });

        var defaultSet = resolver.Resolve("Inf_Spear_Yari_Ashigaru", null);
        Assert.Equal("Default_Yari_Ashigaru", defaultSet.UniformName);
        Assert.Equal(@"variantmodels\units\ashigaru_inf_yari_ashigaru.soldier.unit_variant", defaultSet.Soldier.Path);
        Assert.True(defaultSet.Soldier.Exists);

        var ikko = resolver.Resolve("Inf_Spear_Yari_Ashigaru", "ikko_ikki");
        Assert.Equal("Ikko_Yari_Ashigaru", ikko.UniformName);
        Assert.Equal("ikko_ikki", ikko.Faction);
        Assert.Equal(@"variantmodels\units\ikko_inf_yari_ashigaru.soldier.unit_variant", ikko.Soldier.Path);

        var otherFaction = resolver.Resolve("Inf_Spear_Yari_Ashigaru", "some_other_faction");
        Assert.Equal("Default_Yari_Ashigaru", otherFaction.UniformName);

        Assert.Throws<InvalidOperationException>(() => resolver.Resolve("Missing_Unit", null));
    }

    [Fact]
    public void MissingOptionalFilenameYieldsNoPathAndMissingFileReportsReason()
    {
        var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile(@"variantmodels\units\optional_soldier.soldier.unit_variant", new byte[] { 0 });
        var resolver = CreateResolver(fileSystem, new object?[][]
        {
            new object?[] { "Optional_Yari", null, "Optional_Soldier", "Inf_Optional", null, "Absent_Bearer", null, null },
        });

        var set = resolver.Resolve("Inf_Optional", null);

        Assert.Null(set.Officer);
        Assert.Null(set.Musician);
        Assert.True(set.Soldier.Exists);
        Assert.Null(set.Soldier.MissingReason);
        Assert.NotNull(set.StandardBearer);
        Assert.Equal(@"variantmodels\units\absent_bearer.standard_bearer.unit_variant", set.StandardBearer.Path);
        Assert.False(set.StandardBearer.Exists);
        Assert.Equal(Shogun2UnitVariantResolver.MissingFromPacksReason, set.StandardBearer.MissingReason);
        Assert.Single(resolver.ResolveAllRows());
    }

    [Fact]
    public void MountPickFollowsWeightsOverManySeedsAndIsDeterministicPerSeed()
    {
        var fileSystem = new MemoryFileSystem();
        var unitStatsSchema = new DbSchema("unit_stats_land_tables", 16, new[]
        {
            new DbColumn("key", DbColumnType.StringU16),
            new DbColumn("mount_model", DbColumnType.OptionalStringU16),
        });
        var resolver = new Shogun2UnitVariantResolver(
            fileSystem,
            Table(Shogun2DbSchema.Uniforms, Array.Empty<object?[]>()),
            Table(unitStatsSchema, new object?[][]
            {
                new object?[] { "Cav_Spear_Yari_Cavalry", "shogun_horse_samurai" },
                new object?[] { "Inf_Foot", null },
            }),
            Table(Shogun2DbSchema.MountVariants, new object?[][]
            {
                new object?[] { "shogun_horse_samurai", "Horse_A", 3.0f },
                new object?[] { "shogun_horse_samurai", "Horse_B", 1.0f },
            }));

        var keys = Enumerable.Range(1, 4000)
            .Select(seed => resolver.ResolveMount("Cav_Spear_Yari_Cavalry", seed, 0)!.DisplayKey)
            .ToArray();
        var share = keys.Count(k => k == "Horse_A") / (double)keys.Length;
        Assert.InRange(share, 0.65, 0.85);

        var first = resolver.ResolveMount("Cav_Spear_Yari_Cavalry", 42, 3)!;
        var repeat = resolver.ResolveMount("Cav_Spear_Yari_Cavalry", 42, 3)!;
        Assert.Equal(first.DisplayKey, repeat.DisplayKey);
        Assert.Equal(first.File.Path, repeat.File.Path);
        Assert.Equal(@"variantmodels\units\" + first.DisplayKey.ToLowerInvariant() + ".unit_variant", first.File.Path);
        Assert.False(first.File.Exists);

        Assert.Null(resolver.ResolveMount("Inf_Foot", 1, 0));
    }

    private static Shogun2UnitVariantResolver CreateResolver(FileSystem fileSystem, object?[][] uniformRows)
    {
        return new Shogun2UnitVariantResolver(
            fileSystem,
            Table(Shogun2DbSchema.Uniforms, uniformRows),
            Table(Shogun2DbSchema.UnitStatsLand, Array.Empty<object?[]>()),
            Table(Shogun2DbSchema.MountVariants, Array.Empty<object?[]>()));
    }

    private static DbTable Table(DbSchema schema, object?[][] rows)
    {
        var bytes = SyntheticDbTableBuilder.Build(schema, rows);
        return DbTable.Read(new MemoryStream(bytes), $@"db\{schema.TableName}\synthetic", schema);
    }

    private static VrntFile Parse(uint version, SyntheticVrntCategory[] categories)
    {
        return VrntFile.Read(new MemoryStream(SyntheticVrntBuilder.Build(version, categories)), VariantPath);
    }

    private static SyntheticVrntCategory Slot(string name, int choices)
    {
        var list = Enumerable.Range(0, choices)
            .Select(i => new SyntheticVrntChoice($"variantmodels/unitparts/test/{name}/{i}/mesh", TestStem))
            .ToArray();
        return new SyntheticVrntCategory(name, list);
    }

    private static string Signature(VrntFile file, int soldier, int seed)
    {
        return Shogun2UnitVariantComposer.SignatureOf(
            Shogun2UnitVariantComposer.PickChoices(file, "test_unit", "soldier", soldier, seed));
    }

    private const string HeadA = "variantmodels/unitparts/test/heads/a/mesh.variant_part_mesh";
    private const string HeadB = "variantmodels/unitparts/test/heads/b/mesh.variant_part_mesh";
    private const string Torso = "variantmodels/unitparts/test/torsos/c/mesh.variant_part_mesh";

    /// <summary>Two-bone clip at frame 0: bone 0 at (1,0,0), bone 1 rotated 90 degrees about Z.</summary>
    private static byte[] TwoBoneClip()
    {
        return SyntheticAnimBuilder.Build(
            new[] { ("bone0", -1), ("bone1", -1) },
            new[]
            {
                new[]
                {
                    (new Vector3(1, 0, 0), Quaternion.Identity),
                    (Vector3.Zero, Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2.0f)),
                },
            });
    }

    private static byte[] SkinnedPart(byte bone)
    {
        return SyntheticVmpfBuilder.Build(new SyntheticVmpfFile
        {
            Version = 3,
            VertexFormat = 1,
            SkeletonName = "man_shogun",
            Parts = new[]
            {
                new SyntheticVmpfPart
                {
                    VertexBlock = SyntheticVmpfBuilder.SkinnedVertex(SingleInfluence(bone), 3),
                    Indices = new ushort[] { 0, 0, 0 },
                },
            },
        });
    }

    private static SkinnedVertexSpec SingleInfluence(byte bone)
    {
        return new SkinnedVertexSpec
        {
            Position0 = new Vector3(1, 0, 0),
            Normal0 = Flat,
            Normal1 = Flat,
            Bone0 = bone,
            Bone1 = 0,
            Weight0 = 255,
            Tangent0 = Flat,
            Binormal0 = Flat,
            Tangent1 = Flat,
            Binormal1 = Flat,
        };
    }
}

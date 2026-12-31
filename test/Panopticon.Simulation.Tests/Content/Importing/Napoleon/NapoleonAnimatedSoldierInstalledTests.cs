using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.Shogun2;
using Panopticon.Content.Importing.Warscape;
using Panopticon.FileFormats.Pack;
using Panopticon.FileFormats.Shogun2;
using Panopticon.IO;
using Xunit;
using Xunit.Abstractions;

namespace Panopticon.Tests.Content.Importing.Napoleon;

/// <summary>
/// Composed NAPOLEON soldier checks on the installed packs: equipment library counts, the attached musket, clip targets,
/// and the musket against the hand and muzzle through the posed model. Interactive: requires NAPOLEON_TOTAL_WAR_PATH;
/// skips at discovery when unset.
/// </summary>
[Trait("Category", "Interactive")]
public sealed class NapoleonAnimatedSoldierInstalledTests
{
    private const string UnitKey = "Inf_Line_French_Fusiliers";
    private const string Faction = "france";
    private const string LibraryPath = "variantmodels/equipment/mesh.variant_part_mesh";
    private const string SecondLibraryPath = "variantmodels/equipment/mesh2.variant_part_mesh";
    private const string MusketPart = "rigid_equip_euro_musket01_lod1";
    private const string LeftHand = "LeftHandMiddle1";
    private const string RightHand = "RightHand";
    private const int SoldierCount = 6;
    private const int Seed = 1;
    private const uint MusketBone = 1;
    private const float HandDistanceMax = 0.05f;
    private const float HandSpreadMax = 0.01f;
    private const float MuzzleZMin = 0.9f;
    private const float MuzzleXMax = 0.05f;

    private static readonly string[] MusketNames =
    {
        "rigid_equip_euro_musket01",
        "rigid_equip_euro_musket02",
        "rigid_equip_euro_musket03",
        "rigid_equip_euro_musket04",
        "rigid_equip_euro_musket05",
        "rigid_equip_euro_musket06",
    };

    private readonly ITestOutputHelper _output;

    public NapoleonAnimatedSoldierInstalledTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [NapoleonFact]
    public void BothEquipmentLibrariesReadWithMeasuredCounts()
    {
        using var fileSystem = NapoleonInstall.CreateFileSystem();

        var first = ReadLibrary(fileSystem, LibraryPath);
        Assert.Equal(150, first.Parts.Count);
        Assert.Equal(14311, first.Parts.Sum(p => p.Vertices.Count));
        Assert.Equal(41541, first.Parts.Sum(p => p.Indices.Count));
        Assert.Equal(9, first.FloatParameters.Count);
        Assert.Equal(2, first.VectorParameters.Count);
        var musket = Assert.Single(first.Parts, p => string.Equals(p.Name, MusketPart, StringComparison.Ordinal));
        Assert.Equal(1, musket.BoneIndex);
        Assert.Equal(143, musket.Vertices.Count);
        Assert.Equal(474, musket.Indices.Count);

        var second = ReadLibrary(fileSystem, SecondLibraryPath);
        Assert.Equal(34, second.Parts.Count);
        Assert.Equal(9006, second.Parts.Sum(p => p.Vertices.Count));
        Assert.Equal(29370, second.Parts.Sum(p => p.Indices.Count));
    }

    [NapoleonFact]
    public void SoldiersCarryOneMusketOnBoneOneAndTheAttachmentIsOptional()
    {
        using var fileSystem = NapoleonInstall.CreateFileSystem();
        var composer = new NapoleonSoldierComposer(fileSystem, null);
        for (var soldier = 0; soldier < SoldierCount; soldier++)
        {
            var plain = composer.Compose(UnitKey, Faction, soldier, Seed);
            var armed = composer.Compose(UnitKey, Faction, soldier, Seed, attachWeapon: true);

            Assert.Null(plain.Weapon);
            Assert.Equal(plain.Model.SubObjects.Count + 1, armed.Model.SubObjects.Count);
            var weapon = Assert.IsType<NapoleonWeaponPick>(armed.Weapon);
            Assert.Contains(weapon.Name, MusketNames);
            Assert.Equal(weapon.Name + "_lod1", weapon.PartName);
            Assert.Equal(MusketBone, weapon.Bone);
            var musket = Assert.IsType<ImportedMesh>(armed.Model.SubObjects.Single(sub => sub.DisplayName == weapon.Name).RenderObject);
            Assert.All(musket.Vertices, vertex => Assert.Equal(MusketBone, vertex.BoneIndex0));
            Assert.NotNull(musket.Materials.Single().PbrMetallicRoughness?.BaseColorTexture);

            var again = new NapoleonSoldierComposer(fileSystem, null).Compose(UnitKey, Faction, soldier, Seed, attachWeapon: true);
            Assert.Equal(armed.Weapon, again.Weapon);
            Assert.Equal(VertexData(armed.Model), VertexData(again.Model));

            var explicitlyPlain = composer.Compose(UnitKey, Faction, soldier, Seed, attachWeapon: false);
            Assert.Null(explicitlyPlain.Weapon);
            Assert.Equal(plain.Model.SubObjects.Count, explicitlyPlain.Model.SubObjects.Count);
            Assert.Equal(VertexData(plain.Model), VertexData(explicitlyPlain.Model));
        }
    }

    [NapoleonFact]
    public void EveryClipTargetIsExactlyOneModelBone()
    {
        using var fileSystem = NapoleonInstall.CreateFileSystem();
        var composed = new NapoleonSoldierComposer(fileSystem, null).Compose(UnitKey, Faction, 0, Seed, attachWeapon: true);
        var paths = new[] { composed.Binding.Idle.Variants[0].File.Path, composed.Binding.March.Variants[0].File.Path };
        _output.WriteLine($"[napoleon] idle clip: {paths[0]}");
        _output.WriteLine($"[napoleon] march clip: {paths[1]}");

        foreach (var path in paths)
        {
            var animation = ImportClip(fileSystem, path);
            var targets = animation.Channels.Select(channel => channel.Target.BoneName).Distinct(StringComparer.Ordinal).ToList();
            Assert.NotEmpty(targets);
            foreach (var target in targets)
            {
                var matches = composed.Model.Skeleton.Bones.Count(bone => string.Equals(bone.Name, target, StringComparison.Ordinal));
                Assert.True(matches == 1, $"{path}: target '{target}' matches {matches} model bones; expected exactly 1.");
            }
        }
    }

    [NapoleonFact]
    public void LeftHandStaysOnTheMusketAcrossIdleAndMarch()
    {
        using var fileSystem = NapoleonInstall.CreateFileSystem();
        var composed = new NapoleonSoldierComposer(fileSystem, null).Compose(UnitKey, Faction, 0, Seed, attachWeapon: true);
        var skeleton = composed.Model.Skeleton;
        var weapon = Assert.IsType<NapoleonWeaponPick>(composed.Weapon);
        var musket = Assert.IsType<ImportedMesh>(composed.Model.SubObjects.Single(sub => sub.DisplayName == weapon.Name).RenderObject);
        var leftHand = BoneIndex(skeleton, LeftHand);
        var rightHand = BoneIndex(skeleton, RightHand);

        foreach (var path in new[] { composed.Binding.Idle.Variants[0].File.Path, composed.Binding.March.Variants[0].File.Path })
        {
            var animation = ImportClip(fileSystem, path);
            var frames = FrameCount(animation);
            var leftDistances = new List<float>();
            var rightDistances = new List<float>();
            for (var frame = 0; frame < frames; frame++)
            {
                var worlds = PosedWorlds(animation, skeleton, frame);
                var musketPosed = PosedMusket(musket, skeleton, worlds, (int)weapon.Bone);
                leftDistances.Add(MinDistance(worlds[leftHand].Translation, musketPosed));
                rightDistances.Add(MinDistance(worlds[rightHand].Translation, musketPosed));
            }

            var max = leftDistances.Max();
            var spread = max - leftDistances.Min();
            _output.WriteLine($"[napoleon] {path}: left hand to musket {leftDistances.Min():F4}-{max:F4} m over {frames} frames");
            _output.WriteLine($"[napoleon] {path}: right hand to musket {rightDistances.Min():F4}-{rightDistances.Max():F4} m (not asserted)");
            Assert.True(max <= HandDistanceMax, $"{path}: left hand to musket {max:F4} m exceeds {HandDistanceMax} m.");
            Assert.True(spread <= HandSpreadMax, $"{path}: left hand to musket spread {spread:F4} m exceeds {HandSpreadMax} m.");
        }
    }

    [NapoleonFact]
    public void MusketPointsUpAndLeansBackOnEveryFrame()
    {
        using var fileSystem = NapoleonInstall.CreateFileSystem();
        var composed = new NapoleonSoldierComposer(fileSystem, null).Compose(UnitKey, Faction, 0, Seed, attachWeapon: true);
        var skeleton = composed.Model.Skeleton;
        var weapon = Assert.IsType<NapoleonWeaponPick>(composed.Weapon);
        var sourceWorlds = ReferenceSourceWorlds(fileSystem, composed.Binding.ReferencePose!.File.Path);

        // The item's +X axis in the bone's space, through the source bind world, then to engine space.
        var bindDirection = Shogun2AxisSystem.ToEngineDirection(
            Vector3.TransformNormal(Vector3.UnitX, sourceWorlds[(int)weapon.Bone]));

        foreach (var path in new[] { composed.Binding.Idle.Variants[0].File.Path, composed.Binding.March.Variants[0].File.Path })
        {
            var animation = ImportClip(fileSystem, path);
            for (var frame = 0; frame < FrameCount(animation); frame++)
            {
                var worlds = PosedWorlds(animation, skeleton, frame);
                var bone = (int)weapon.Bone;
                var posed = Vector3.Normalize(Vector3.TransformNormal(
                    bindDirection,
                    skeleton.Bones[bone].InverseBindMatrix * worlds[bone]));
                Assert.True(posed.Z >= MuzzleZMin, $"{path} frame {frame}: musket axis Z {posed.Z:F4} is below {MuzzleZMin}.");
                Assert.True(posed.X <= MuzzleXMax, $"{path} frame {frame}: musket axis X {posed.X:F4} exceeds {MuzzleXMax}.");
            }
        }
    }

    private static WarscapeEquipmentLibraryFile ReadLibrary(FileSystem fileSystem, string path)
    {
        var entry = fileSystem.GetFile(path) ?? throw new InvalidDataException($"'{path}' is not in the packs.");
        byte[] data;
        using (var stream = entry.Open())
        using (var buffer = new MemoryStream())
        {
            stream.CopyTo(buffer);
            data = buffer.ToArray();
        }

        return WarscapeEquipmentLibraryFile.Read(data, path);
    }

    private static Matrix4x4[] ReferenceSourceWorlds(FileSystem fileSystem, string path)
    {
        var entry = fileSystem.GetFile(path) ?? throw new InvalidDataException($"'{path}' is not in the packs.");
        AnimFile clip;
        using (var stream = entry.Open())
        {
            clip = AnimFile.Read(stream, path);
        }

        return WarscapeWeightedReferences.SourceWorlds(clip);
    }

    private static Vector3[] VertexPositions(ImportedModel model)
    {
        return model.SubObjects
            .Select(sub => sub.RenderObject)
            .OfType<ImportedMesh>()
            .SelectMany(mesh => mesh.Vertices.Select(vertex => vertex.Position))
            .ToArray();
    }

    /// <summary>Position, bone, and weight of every vertex of every sub-object, as exact values.</summary>
    private static (string, Vector3, uint, float)[] VertexData(ImportedModel model)
    {
        return model.SubObjects
            .SelectMany(sub => ((ImportedMesh)sub.RenderObject).Vertices.Select(v => (sub.FullName, v.Position, v.BoneIndex0, v.BoneWeight0)))
            .ToArray();
    }

    private static Vector3[] PosedMusket(ImportedMesh musket, ImportedSkeleton skeleton, Matrix4x4[] worlds, int bone)
    {
        var skin = skeleton.Bones[bone].InverseBindMatrix * worlds[bone];
        return musket.Vertices.Select(vertex => Vector3.Transform(vertex.Position, skin)).ToArray();
    }

    private static float MinDistance(Vector3 point, IEnumerable<Vector3> candidates)
    {
        return candidates.Min(candidate => Vector3.Distance(point, candidate));
    }

    private static int BoneIndex(ImportedSkeleton skeleton, string name)
    {
        var index = skeleton.Bones.ToList().FindIndex(bone => string.Equals(bone.Name, name, StringComparison.Ordinal));
        if (index < 0)
        {
            throw new InvalidDataException($"skeleton '{skeleton.Name}' has no bone '{name}'.");
        }

        return index;
    }

    private static int FrameCount(ImportedAnimation animation)
    {
        var counts = animation.Channels.Select(channel => channel.Keyframes.Count).Distinct().ToList();
        if (counts.Count != 1)
        {
            throw new InvalidDataException("animation channels have differing keyframe counts.");
        }

        return counts[0];
    }

    /// <summary>
    /// Absolute posed world of every bone at a frame: local = rotation * translation * bind, chained through the parents,
    /// as the importer tests compose them.
    /// </summary>
    private static Matrix4x4[] PosedWorlds(ImportedAnimation animation, ImportedSkeleton skeleton, int frame)
    {
        var worlds = new Matrix4x4[skeleton.Bones.Count];
        for (var b = 0; b < skeleton.Bones.Count; b++)
        {
            var bone = skeleton.Bones[b];
            var translation = new Vector3(
                Keyframes(animation, bone.Name, ImportedAnimationChannelType.TranslationX)[frame].FloatValue,
                Keyframes(animation, bone.Name, ImportedAnimationChannelType.TranslationY)[frame].FloatValue,
                Keyframes(animation, bone.Name, ImportedAnimationChannelType.TranslationZ)[frame].FloatValue);
            var rotation = Keyframes(animation, bone.Name, ImportedAnimationChannelType.Quaternion)[frame].QuaternionValue;
            var local = Matrix4x4.CreateFromQuaternion(rotation) * Matrix4x4.CreateTranslation(translation) * bone.BindLocalMatrix;
            worlds[b] = bone.ParentIndex < 0 ? local : local * worlds[bone.ParentIndex];
        }

        return worlds;
    }

    private static IReadOnlyList<ImportedKeyframe> Keyframes(ImportedAnimation animation, string bone, ImportedAnimationChannelType type)
    {
        return animation.Channels.Single(channel => channel.Target.BoneName == bone && channel.ChannelType == type).Keyframes;
    }

    private static ImportedAnimation ImportClip(FileSystem fileSystem, string path)
    {
        var animation = new WarscapeAnimationImporter(new ExternalImportDiagnostics())
            .ImportAnimation(path, new AssetImportContext(fileSystem, null));
        return animation ?? throw new InvalidDataException($"'{path}' is not in the packs.");
    }

    [NapoleonFact]
    public void SoldiersCarryTheThemeItemsAndReportTheUndrawnVariantKinds()
    {
        using var fileSystem = NapoleonInstall.CreateFileSystem();
        var composer = new NapoleonSoldierComposer(fileSystem, null);
        var expectedBones = new Dictionary<string, uint>(StringComparer.Ordinal)
        {
            ["nap_ammopouch"] = 0,
            ["nap_backpack_french"] = 13,
        };
        var undrawnKinds = new[] { "euro_ammobox", "euro_backpack", "euro_bag", "euro_flask" };
        for (var soldier = 0; soldier < SoldierCount; soldier++)
        {
            var plain = composer.Compose(UnitKey, Faction, soldier, Seed, attachWeapon: true, attachEquipment: false);
            var equipped = composer.Compose(UnitKey, Faction, soldier, Seed, attachWeapon: true, attachEquipment: true);

            Assert.Equal(plain.Picks, equipped.Picks);
            Assert.Equal(plain.Weapon, equipped.Weapon);
            var attached = equipped.EquipmentPicks.Where(p => p.Attached).ToList();
            Assert.Equal(expectedBones.Keys.OrderBy(k => k, StringComparer.Ordinal),
                attached.Select(p => p.Item).OrderBy(k => k, StringComparer.Ordinal));
            Assert.All(attached, pick => Assert.Equal((uint?)expectedBones[pick.Item], pick.Bone));
            Assert.Equal(undrawnKinds.OrderBy(k => k, StringComparer.Ordinal),
                equipped.EquipmentPicks.Where(p => p.Reason == WarscapeEquipmentRules.ChoiceNotInThemeReason)
                    .Select(p => p.Item).OrderBy(k => k, StringComparer.Ordinal));
            Assert.Equal(plain.Model.SubObjects.Count + expectedBones.Count, equipped.Model.SubObjects.Count);
        }

        var diagnostics = new ExternalImportDiagnostics();
        new NapoleonSoldierComposer(fileSystem, diagnostics).Compose(UnitKey, Faction, 0, Seed, attachEquipment: true);
        foreach (var kind in undrawnKinds)
        {
            Assert.Contains(diagnostics.Entries, e => e.Reason == WarscapeEquipmentRules.ChoiceNotInThemeReason
                && (e.Slot ?? string.Empty).Contains($"'{kind}'", StringComparison.Ordinal));
        }
    }
}

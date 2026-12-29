using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.Shogun2;
using Panopticon.Content.Importing.Warscape;
using Panopticon.IO;
using Xunit;
using Xunit.Abstractions;

namespace Panopticon.Tests.Content.Importing.Empire;

/// <summary>
/// Composed EMPIRE soldier checks on the installed packs: slots, weapon attachment, clip targets, and the musket against
/// the hand and muzzle through the posed model. Interactive: requires EMPIRE_TOTAL_WAR_PATH; skips at discovery when unset.
/// </summary>
[Trait("Category", "Interactive")]
public sealed class EmpireAnimatedSoldierInstalledTests
{
    private const string UnitKey = "euro_line_infantry";
    private const string IdlePath = "animations/men/musket/mus_stand_trained/mus_t_idle_1.anim";
    private const string MarchPath = "animations/men/musket/mus_trained_locomotion/mus_t_walk_100.anim";
    private const string LeftHand = "LeftHandMiddle1";
    private const string RightHand = "RightHand";
    private const string WeaponBone = "Weapon1";
    private const int SoldierCount = 6;
    private const int SlotCount = 7;
    private const uint MusketBone = 1;
    private const float HandDistanceMax = 0.05f;
    private const float HandSpreadMax = 0.01f;
    private const float MuzzleZMin = 0.9f;
    private const float MuzzleXMax = 0.05f;

    private readonly ITestOutputHelper _output;

    public EmpireAnimatedSoldierInstalledTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [EmpireFact]
    public void SoldiersHaveOnePartPerSlotAndOneMusketOnBoneOne()
    {
        using var fileSystem = EmpireInstall.CreateFileSystem();
        var composer = new EmpireSoldierComposer(fileSystem, null);
        var signatures = new HashSet<string>(StringComparer.Ordinal);
        for (var soldier = 0; soldier < SoldierCount; soldier++)
        {
            var composed = composer.Compose(UnitKey, soldier, seed: 1);
            Assert.Equal(SlotCount, composed.Parts.Count);
            Assert.Equal(SlotCount, composed.Parts.Select(part => part.Slot).Distinct(StringComparer.Ordinal).Count());

            var weapon = Assert.IsType<EmpireWeaponPick>(composed.Weapon);
            Assert.Equal(MusketBone, weapon.Bone);
            Assert.Equal(SlotCount + 1, composed.Model.SubObjects.Count);
            var musket = composed.Model.SubObjects.Single(sub => sub.DisplayName == weapon.RecordName);
            var musketMesh = Assert.IsType<ImportedMesh>(musket.RenderObject);
            Assert.All(musketMesh.Vertices, vertex => Assert.Equal(MusketBone, vertex.BoneIndex0));

            signatures.Add(string.Join("|", composed.Parts.Select(part => part.PartName)) + "#" + weapon.RecordName);
        }

        Assert.True(signatures.Count >= 3, $"only {signatures.Count} distinct pick signatures among {SoldierCount} soldiers.");

        var again = new EmpireSoldierComposer(fileSystem, null);
        for (var soldier = 0; soldier < SoldierCount; soldier++)
        {
            var first = composer.Compose(UnitKey, soldier, seed: 1);
            var second = again.Compose(UnitKey, soldier, seed: 1);
            Assert.Equal(first.Parts, second.Parts);
            Assert.Equal(first.Weapon, second.Weapon);
            Assert.Equal(VertexPositions(first.Model), VertexPositions(second.Model));
        }

        var differs = Enumerable.Range(0, SoldierCount).Any(soldier =>
        {
            var seed1 = composer.Compose(UnitKey, soldier, seed: 1);
            var seed2 = composer.Compose(UnitKey, soldier, seed: 2);
            return !seed1.Parts.SequenceEqual(seed2.Parts) || !Equals(seed1.Weapon, seed2.Weapon);
        });
        Assert.True(differs, "seed 2 gives the same picks as seed 1 for every soldier 0-5.");
    }

    [EmpireFact]
    public void EveryClipTargetIsExactlyOneModelBone()
    {
        using var fileSystem = EmpireInstall.CreateFileSystem();
        var composed = new EmpireSoldierComposer(fileSystem, null).Compose(UnitKey, 0, seed: 1);
        Assert.Equal(IdlePath, composed.Binding.Idle.Variants[0].File.Path);
        Assert.Equal(MarchPath, composed.Binding.March.Variants[0].File.Path);

        foreach (var path in new[] { IdlePath, MarchPath })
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

    [EmpireFact]
    public void LeftHandStaysOnTheMusketAcrossIdleAndMarch()
    {
        using var fileSystem = EmpireInstall.CreateFileSystem();
        var composed = new EmpireSoldierComposer(fileSystem, null).Compose(UnitKey, 0, seed: 1);
        var skeleton = composed.Model.Skeleton;
        var weapon = Assert.IsType<EmpireWeaponPick>(composed.Weapon);
        var musket = Assert.IsType<ImportedMesh>(composed.Model.SubObjects.Single(sub => sub.DisplayName == weapon.RecordName).RenderObject);
        var weaponBone = BoneIndex(skeleton, WeaponBone);
        var leftHand = BoneIndex(skeleton, LeftHand);
        var rightHand = BoneIndex(skeleton, RightHand);

        foreach (var path in new[] { IdlePath, MarchPath })
        {
            var animation = ImportClip(fileSystem, path);
            var frames = FrameCount(animation);
            var leftDistances = new List<float>();
            var rightDistances = new List<float>();
            for (var frame = 0; frame < frames; frame++)
            {
                var worlds = PosedWorlds(animation, skeleton, frame);
                var musketPosed = PosedMusket(musket, skeleton, worlds, weaponBone);
                leftDistances.Add(MinDistance(worlds[leftHand].Translation, musketPosed));
                rightDistances.Add(MinDistance(worlds[rightHand].Translation, musketPosed));
            }

            var max = leftDistances.Max();
            var spread = max - leftDistances.Min();
            _output.WriteLine($"[empire] {path}: left hand to musket min {leftDistances.Min():F4}-{max:F4} m over {frames} frames");
            _output.WriteLine($"[empire] {path}: right hand to musket min {rightDistances.Min():F4}-{rightDistances.Max():F4} m (not asserted)");
            Assert.True(max <= HandDistanceMax, $"{path}: left hand to musket {max:F4} m exceeds {HandDistanceMax} m.");
            Assert.True(spread <= HandSpreadMax, $"{path}: left hand to musket spread {spread:F4} m exceeds {HandSpreadMax} m.");
        }
    }

    [EmpireFact]
    public void MusketPointsUpAndLeansBackOnEveryFrame()
    {
        using var fileSystem = EmpireInstall.CreateFileSystem();
        var composed = new EmpireSoldierComposer(fileSystem, null).Compose(UnitKey, 0, seed: 1);
        var skeleton = composed.Model.Skeleton;
        var weapon = Assert.IsType<EmpireWeaponPick>(composed.Weapon);
        var weaponBone = BoneIndex(skeleton, WeaponBone);
        var human = WarscapeWeightedReferences.For(fileSystem).Single(reference => reference.Family == "human");

        // The item's +X axis in the bone's space, through the source bind world, then to engine space.
        var bindDirection = Shogun2AxisSystem.ToEngineDirection(
            Vector3.TransformNormal(Vector3.UnitX, human.SourceWorlds[(int)weapon.Bone]));

        foreach (var path in new[] { IdlePath, MarchPath })
        {
            var animation = ImportClip(fileSystem, path);
            for (var frame = 0; frame < FrameCount(animation); frame++)
            {
                var worlds = PosedWorlds(animation, skeleton, frame);
                var posed = Vector3.Normalize(Vector3.TransformNormal(
                    bindDirection,
                    skeleton.Bones[weaponBone].InverseBindMatrix * worlds[weaponBone]));
                Assert.True(posed.Z >= MuzzleZMin, $"{path} frame {frame}: musket axis Z {posed.Z:F4} is below {MuzzleZMin}.");
                Assert.True(posed.X <= MuzzleXMax, $"{path} frame {frame}: musket axis X {posed.X:F4} exceeds {MuzzleXMax}.");
            }
        }
    }

    private static Vector3[] VertexPositions(ImportedModel model)
    {
        return model.SubObjects
            .Select(sub => sub.RenderObject)
            .OfType<ImportedMesh>()
            .SelectMany(mesh => mesh.Vertices.Select(vertex => vertex.Position))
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

    [EmpireFact]
    public void SoldiersCarryTheFourAmbientItemsAndNoOtherNonPrimaryItem()
    {
        using var fileSystem = EmpireInstall.CreateFileSystem();
        var composer = new EmpireSoldierComposer(fileSystem, null);
        var expectedBones = new Dictionary<string, uint>(StringComparer.Ordinal)
        {
            ["euro_ammobox"] = 0,
            ["euro_backpack"] = 13,
            ["euro_bag"] = 0,
            ["euro_flask"] = 0,
        };
        for (var soldier = 0; soldier < SoldierCount; soldier++)
        {
            var plain = composer.Compose(UnitKey, soldier, seed: 1, includeEquipment: false);
            var equipped = composer.Compose(UnitKey, soldier, seed: 1, includeEquipment: true);

            Assert.Equal(plain.Parts, equipped.Parts);
            Assert.Equal(plain.Weapon, equipped.Weapon);
            Assert.Equal(expectedBones.Keys.OrderBy(k => k, StringComparer.Ordinal),
                equipped.Equipment.Select(pick => pick.Item).OrderBy(k => k, StringComparer.Ordinal));
            Assert.All(equipped.Equipment, pick =>
            {
                Assert.Equal("ambient", pick.Slot);
                Assert.True(pick.Attached);
                Assert.Equal((uint?)expectedBones[pick.Item], pick.Bone);
            });
            Assert.Equal(plain.Model.SubObjects.Count + expectedBones.Count, equipped.Model.SubObjects.Count);
        }
    }

    [EmpireFact]
    public void BritainTintReachesSoldierPartsAndLeavesEquipmentUntinted()
    {
        using var fileSystem = EmpireInstall.CreateFileSystem();
        var plain = new EmpireSoldierComposer(fileSystem, null).Compose(UnitKey, 0, seed: 1, includeWeapon: true, faction: null, includeEquipment: true);
        var diagnostics = new ExternalImportDiagnostics();
        var tinted = new EmpireSoldierComposer(fileSystem, diagnostics).Compose(UnitKey, 0, seed: 1, includeWeapon: true, faction: "britain", includeEquipment: true);

        Assert.Equal(plain.Model.SubObjects.Select(sub => sub.FullName), tinted.Model.SubObjects.Select(sub => sub.FullName));
        var attached = new HashSet<string>(StringComparer.Ordinal) { Assert.IsType<EmpireWeaponPick>(tinted.Weapon).RecordName };
        foreach (var pick in tinted.Equipment.Where(pick => pick.Attached))
        {
            attached.Add(pick.Name!);
        }

        Assert.Equal(1 + 4, attached.Count);
        var tintedParts = 0;
        for (var i = 0; i < tinted.Model.SubObjects.Count; i++)
        {
            ImportedSubObject plainSub = plain.Model.SubObjects[i];
            ImportedSubObject tintSub = tinted.Model.SubObjects[i];
            var plainSource = SourceKey(BaseColourSource(plainSub));
            var tintSource = BaseColourSource(tintSub);
            Assert.NotNull(tintSource);
            if (attached.Contains(tintSub.DisplayName))
            {
                Assert.Equal(ImportedImageSourceKind.VirtualPath, tintSource.Kind);
                Assert.Equal(plainSource, SourceKey(tintSource));
            }
            else if (plainSource != SourceKey(tintSource))
            {
                tintedParts++;
            }
        }

        _output.WriteLine($"[empire] britain: {tintedParts} of {SlotCount} soldier parts differ from the faction null base colour.");
        Assert.True(tintedParts > 0, "no soldier part has a base colour that differs from the faction null composition.");

        foreach (var entry in diagnostics.Entries)
        {
            Assert.False(entry.Reason.StartsWith("faction", StringComparison.Ordinal), $"faction diagnostic '{entry.Reason}'.");
            Assert.NotEqual("missing_texture", entry.Reason);
            Assert.NotEqual("unsupported_dds", entry.Reason);
            if (entry.Reason.Contains("gloss", StringComparison.Ordinal))
            {
                Assert.Equal("gloss_map_unmapped", entry.Reason);
            }
        }
    }

    private static ImportedImageSource? BaseColourSource(ImportedSubObject sub)
    {
        if (sub.RenderObject is not ImportedMesh mesh || mesh.Materials.Count == 0)
        {
            return null;
        }

        return mesh.Materials[0].PbrMetallicRoughness?.BaseColorTexture?.ImageSource;
    }

    private static string SourceKey(ImportedImageSource? source)
    {
        if (source is null)
        {
            return "none";
        }

        return source.Kind == ImportedImageSourceKind.VirtualPath
            ? "path:" + source.VirtualPath
            : "bytes:" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(source.EmbeddedBytes.Span));
    }
}

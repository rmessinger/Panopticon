#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.RiseOfLegends;
using Panopticon.FileFormats.BigHugeGames;
using Panopticon.IO;
using Panopticon.Mathematics;
using Panopticon.Tests.Data.WarBuilder;
using Xunit;

namespace Panopticon.Tests.Content.Importing.RiseOfLegends;

/// <summary>
/// Installed attachment tests over the operator's game root
/// (RISE_OF_LEGENDS_PATH), skipped without a valid install. The Assassin
/// seed-1 Idle and Walk clips resolve their grip0 musket attachment through
/// the ammo.xml Imp_Musk_Musket_LOD_0 row, classify as full-clip windows,
/// import the musket at bind scale 1, and retarget the root-parented source
/// grip0 onto the hand-child target grip0: the converted hand-relative pose
/// matches the pinned reference rows measured on the installed clips, and
/// the grip stays attached to the hand across every union key time. The
/// two-handed imp_musk_lod_0 readyidle clip places the musket's long axis
/// segment within a hand's reach of both posed hands only through the K
/// attach factor, the measured evidence for attachmentWorld = K *
/// nodeAbsolute. Nothing is written to the install root and no game data is
/// committed.
/// </summary>
[Trait("Category", "Interactive")]
[Collection("Rise of Legends install")]
public sealed class RiseOfLegendsAttachmentInstalledTests
{
    private const string AssassinKey = "ASSASSIN";
    private const string AssassinModelPath = "art/units/vinci/assassin_LOD_0.BH3";
    private const string MusketeerModelPath = "art/units/vinci/Imp_Musk_LOD_0.BH3";
    private const string MusketAmmoPath = "art/units/Vinci/Imp_Musk_musket_LOD_0.BH3";
    private const string MusketDiffusePath = "art/units/Vinci/Imp_Musk_musket_diffuse_128.tga";
    private const string GripNode = "grip0 $$$";
    private const string RightHand = "Bip01 R Hand";
    private const string LeftHand = "Bip01 L Hand";

    // Pinned reference (measured on the installed clips, source frame posed at t=0): the
    // grip0-in-"Bip01 R Hand" relative transform rows and translation, and the desired target
    // local R(qs) * that under the cyclic permutation R(qs) rows [0,0,1],[1,0,0],[0,1,0] with
    // R(qt) identity, so the desired rows are the reference rows permuted (2, 0, 1) and the
    // desired translation is the reference translation permuted the same way.
    private static readonly (string ClipPath, string Stance, Vector3 T0, Vector3 R0, Vector3 R1, Vector3 R2)[] References =
    {
        ("art/units/vinci/Imp_Musk_idle_1.bha", "Idle",
            new Vector3(-22.6f, -11.7f, 4.4f),
            new Vector3(0.09f, -0.98f, -0.2f),
            new Vector3(0.08f, -0.19f, 0.98f),
            new Vector3(-0.99f, -0.11f, 0.06f)),
        ("art/units/vinci/Imp_Musk_walk_1.bha", "Walk",
            new Vector3(-23.0f, -12.8f, -1.0f),
            new Vector3(0.15f, -0.99f, 0.08f),
            new Vector3(0.16f, 0.10f, 0.98f),
            new Vector3(-0.98f, -0.13f, 0.18f)),
    };

    private const int WindowEndMilliseconds = 5000;
    private const float TranslationTolerance = 0.3f;
    private const float RotationTolerance = 0.02f;

    // Measured drift of the hand-relative grip distance across every union key time: 0.097
    // (idle_1) and 0.698 (walk_1) source units with the interpolated re-derived keys.
    private const float HandDriftUnits = 0.8f;

    // Test 8 measured distances: with K the right hand sits about 5.7 and the left about 14.9
    // source units from the musket's long axis segment; without K the left hand is about 48.
    private const float WithKSegmentUnits = 16f;
    private const float WithoutKSegmentUnits = 40f;

    [WarBuilderRiseOfLegendsFact]
    public void Assassin_Grip0Musket_ResolvesImportsAndRetargetsToTheReferencePose()
    {
        var installRoot = WarBuilderRiseOfLegendsInstall.GetRoot();
        var catalog = RiseOfLegendsUnitCatalog.LoadFromInstall(installRoot);
        var ammoCatalog = RiseOfLegendsAmmoCatalog.LoadFromInstall(installRoot);
        using var fileSystem = WarBuilderRiseOfLegendsInstall.CreateBigFileSystem();
        var binding = ResolveBinding(catalog, AssassinKey);
        Assert.Equal(AssassinModelPath, binding.ModelPath);

        var target = ReadModel(AssassinModelPath, fileSystem);
        var gripIndex = BoneIndex(target, GripNode);
        var handIndex = BoneIndex(target, RightHand);
        Assert.Equal(RightHand, target.Bones[handIndex].Name);
        Assert.Equal(handIndex, target.Bones[gripIndex].ParentIndex);

        foreach (var reference in References)
        {
            var clip = ReadClip(reference.ClipPath, fileSystem);
            var choice = RiseOfLegendsStanceSelector.SelectClip(binding, reference.Stance, seed: 1);
            Assert.Equal(reference.ClipPath, choice.AnimationPath);
            var attachment = Assert.Single(choice.Attachments);
            Assert.Equal(GripNode, attachment.Node);
            Assert.Equal("musket", attachment.Ref);
            Assert.Equal(0, attachment.Start);
            Assert.Equal(WindowEndMilliseconds, attachment.End);

            // Full-clip window: start 0 and end at or past the clip's millisecond duration.
            Assert.True(RiseOfLegendsAttachmentResolver.IsFullClipWindow(attachment.Start, attachment.End, clip.Duration));

            var resolveDiagnostics = new ExternalImportDiagnostics();
            var resolved = RiseOfLegendsAttachmentResolver.ResolveAttachment(
                binding, attachment, ammoCatalog, clip.Duration, resolveDiagnostics, reference.ClipPath, AssassinKey);
            Assert.NotNull(resolved);
            Assert.Empty(resolveDiagnostics.Entries);
            Assert.Equal(MusketAmmoPath, resolved!.Ammo.ModelPath);
            var texture = Assert.Single(resolved.Ammo.Textures);
            Assert.Equal("diffusemap", texture.Role);
            Assert.Equal(MusketDiffusePath, texture.Path);

            // The musket resolves and imports at bind scale 1 from the install archives.
            var importDiagnostics = new ExternalImportDiagnostics();
            var musket = new RiseOfLegendsModelImporter(importDiagnostics).ImportAttachment(
                resolved.Ammo, new AssetImportContext(fileSystem, null));
            Assert.NotNull(musket);
            var musketRoot = Assert.Single(musket!.Skeleton.Bones);
            Assert.Equal(1f, musketRoot.BindScale);

            // The production conversion retargets the root-parented source grip0 onto the hand
            // child; its t=0 hand-relative pose must match the pinned reference. The converted
            // composition equals the Y reflection of the raw desired local: the pinned raw rows
            // permute (2, 0, 1) under R(qs) and the expectation reflects the result once.
            var animation = new RiseOfLegendsAnimationImporter().ImportStance(
                binding, reference.Stance, seed: 1, new AssetImportContext(fileSystem, null))!;
            var gripBind = BindMatrix(target.Bones[gripIndex], rootFactor: 1f);
            var gripLocal = OffsetAt(animation, gripIndex, TimeSpan.Zero) * gripBind;

            // Raw desired target local = R(qs) * reference: the rotation rows permute (2, 0, 1),
            // while the product's translation stays the reference translation (R(qs) carries
            // no translation of its own).
            var expectedRows = new[] { reference.R2, reference.R0, reference.R1 };
            var rawDesired = new Matrix4x4(
                expectedRows[0].X, expectedRows[0].Y, expectedRows[0].Z, 0f,
                expectedRows[1].X, expectedRows[1].Y, expectedRows[1].Z, 0f,
                expectedRows[2].X, expectedRows[2].Y, expectedRows[2].Z, 0f,
                reference.T0.X, reference.T0.Y, reference.T0.Z, 1f);
            var expected = RiseOfLegendsTestReflection.Reflect(rawDesired);
            var expectedRotationRows = new[]
            {
                new Vector3(expected.M11, expected.M12, expected.M13),
                new Vector3(expected.M21, expected.M22, expected.M23),
                new Vector3(expected.M31, expected.M32, expected.M33),
            };
            var expectedTranslation = new Vector3(expected.M41, expected.M42, expected.M43);
            for (var row = 0; row < 3; row++)
            {
                for (var column = 0; column < 3; column++)
                {
                    Assert.True(
                        MathF.Abs(gripLocal[row, column] - expectedRotationRows[row][column]) <= RotationTolerance,
                        $"{reference.Stance} grip rotation [{row},{column}] expected {expectedRotationRows[row][column]} but was {gripLocal[row, column]}.");
                }
            }

            var gripTranslation = new Vector3(gripLocal.M41, gripLocal.M42, gripLocal.M43);
            Assert.True(
                Vector3.Distance(gripTranslation, expectedTranslation) <= TranslationTolerance,
                $"{reference.Stance} grip translation expected {expectedTranslation} but was {gripTranslation}.");

            // The grip stays attached to the hand across the clip: the hand-relative distance
            // drifts by at most a few units from the reference distance at t=0.
            var referenceDistance = gripTranslation.Length();
            var times = ChannelTimes(animation, gripIndex, ImportedAnimationChannelType.TranslationX);
            foreach (var time in times)
            {
                var local = OffsetAt(animation, gripIndex, time) * gripBind;
                var distance = new Vector3(local.M41, local.M42, local.M43).Length();
                Assert.True(
                    MathF.Abs(distance - referenceDistance) <= HandDriftUnits,
                    $"{reference.Stance} grip drifts {MathF.Abs(distance - referenceDistance)} units from the hand at {time}.");
            }
        }
    }

    [WarBuilderRiseOfLegendsFact]
    public void ImpMusk_ReadyIdle_PlacesTheMusketInBothHandsOnlyThroughK()
    {
        using var fileSystem = WarBuilderRiseOfLegendsInstall.CreateBigFileSystem();
        var source = ReadModel(MusketeerModelPath, fileSystem);
        var clip = ReadClip("art/units/vinci/Imp_Musk_readyidle1.bha", fileSystem);
        RiseOfLegendsTopologyValidator.Validate(clip, source);

        // The node resolves on the skeleton in use with K = its stored quaternion.
        var attach = RiseOfLegendsAttachNodeResolver.Resolve(source.Bones, GripNode);
        Assert.NotNull(attach);

        // Pose the source skeleton at t=0 the way the runtime composes it, entirely in engine
        // space: offset rotations conjugate and Y-reflect, translations Y-reflect, and the binds
        // cross the boundary (BindMatrix).
        var world = new Dictionary<int, Matrix4x4>();
        for (var i = 0; i < source.Bones.Count; i++)
        {
            var key = clip.Tracks[i].Keys[0];
            var offset = Matrix4x4.CreateScale(key.Scale)
                * Matrix4x4.CreateFromQuaternion(RiseOfLegendsCoordinates.TransformRotation(Quaternion.Conjugate(NormalizeStored(key.Rotation))))
                * Matrix4x4.CreateTranslation(RiseOfLegendsCoordinates.TransformPosition(key.Translation));
            var local = offset * BindMatrix(source.Bones[i], rootFactor: 1f);
            world[i] = source.Bones[i].ParentIndex < 0 ? local : local * world[source.Bones[i].ParentIndex];
        }

        var nodeAbsolute = world[attach!.BoneIndex];
        var withK = Matrix4x4.CreateFromQuaternion(attach.Rotation) * nodeAbsolute;

        // Raw musket geometry: dominant skin entry per render vertex (unskinned here).
        var musket = ReadModel(MusketAmmoPath, fileSystem);
        var references = musket.Mesh.SkinVertexReferences.Span;
        var weights = musket.Mesh.SkinWeights.Span;
        var positions = musket.Mesh.Positions.Span;
        var raw = new Vector3[musket.Mesh.RenderVertexCount];
        var best = new float[musket.Mesh.RenderVertexCount];
        for (var entry = 0; entry < musket.Mesh.SkinEntryCount; entry++)
        {
            var renderVertex = references[entry];
            if (weights[entry] > best[renderVertex])
            {
                best[renderVertex] = weights[entry];
                raw[renderVertex] = positions[entry];
            }
        }

        // Long axis segment: raw bounding box X extremes at the mean of the other coordinates.
        var minX = float.MaxValue;
        var maxX = float.MinValue;
        var meanY = 0f;
        var meanZ = 0f;
        foreach (var position in raw)
        {
            minX = MathF.Min(minX, position.X);
            maxX = MathF.Max(maxX, position.X);
            meanY += position.Y;
            meanZ += position.Z;
        }

        meanY /= raw.Length;
        meanZ /= raw.Length;
        var axisStart = new Vector3(minX, meanY, meanZ);
        var axisEnd = new Vector3(maxX, meanY, meanZ);

        var rightHand = new Vector3(world[BoneIndex(source, RightHand)].M41, world[BoneIndex(source, RightHand)].M42, world[BoneIndex(source, RightHand)].M43);
        var leftHand = new Vector3(world[BoneIndex(source, LeftHand)].M41, world[BoneIndex(source, LeftHand)].M42, world[BoneIndex(source, LeftHand)].M43);

        var withKStart = Transform(withK, axisStart);
        var withKEnd = Transform(withK, axisEnd);
        var rightDistance = DistancePointSegment(rightHand, withKStart, withKEnd);
        var leftDistance = DistancePointSegment(leftHand, withKStart, withKEnd);
        Assert.True(rightDistance <= WithKSegmentUnits, $"right hand sits {rightDistance} units from the musket axis with K.");
        Assert.True(leftDistance <= WithKSegmentUnits, $"left hand sits {leftDistance} units from the musket axis with K.");

        // Without K the left hand loses the musket entirely: the evidence for the K factor.
        var noKStart = Transform(nodeAbsolute, axisStart);
        var noKEnd = Transform(nodeAbsolute, axisEnd);
        var leftDistanceWithoutK = DistancePointSegment(leftHand, noKStart, noKEnd);
        Assert.True(leftDistanceWithoutK > WithoutKSegmentUnits, $"left hand without K sits only {leftDistanceWithoutK} units from the musket axis.");
    }

    // ---- helpers ------------------------------------------------------------------------------

    private static RiseOfLegendsUnitBinding ResolveBinding(RiseOfLegendsUnitCatalog catalog, string unitKey)
    {
        var result = catalog.ResolveUnit(unitKey);
        Assert.NotNull(result.Binding);
        Assert.Empty(result.Diagnostics.Entries);
        return result.Binding!;
    }

    private static int BoneIndex(Bh3LegendsFile model, string name)
    {
        for (var i = 0; i < model.Bones.Count; i++)
        {
            if (string.Equals(model.Bones[i].Name, name, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        throw new InvalidOperationException($"Model '{model.FilePath}' names no bone '{name}'.");
    }

    /// <summary>
    /// The bind as the importer builds it: the stored rotation and translation cross the
    /// RiseOfLegendsCoordinates boundary.
    /// </summary>
    private static Matrix4x4 BindMatrix(Bh3LegendsBone bone, float rootFactor)
    {
        return Matrix4x4.CreateScale(bone.Scale * rootFactor)
            * Matrix4x4.CreateFromQuaternion(RiseOfLegendsCoordinates.TransformRotation(Quaternion.Inverse(bone.LocalRotation)))
            * Matrix4x4.CreateTranslation(RiseOfLegendsCoordinates.TransformPosition(bone.LocalTranslation) * rootFactor);
    }

    /// <summary>The runtime offset composed from the converted channels at the key at or before the time.</summary>
    private static Matrix4x4 OffsetAt(ImportedAnimation animation, int bone, TimeSpan time)
    {
        var rotationChannel = Channel(animation, bone, ImportedAnimationChannelType.Quaternion);
        var index = 0;
        for (var i = 0; i < rotationChannel.Keyframes.Count; i++)
        {
            if (rotationChannel.Keyframes[i].Time <= time)
            {
                index = i;
            }
            else
            {
                break;
            }
        }

        var translation = new Vector3(
            Channel(animation, bone, ImportedAnimationChannelType.TranslationX).Keyframes[index].FloatValue,
            Channel(animation, bone, ImportedAnimationChannelType.TranslationY).Keyframes[index].FloatValue,
            Channel(animation, bone, ImportedAnimationChannelType.TranslationZ).Keyframes[index].FloatValue);
        return Matrix4x4.CreateScale(Channel(animation, bone, ImportedAnimationChannelType.Scale).Keyframes[index].FloatValue)
            * Matrix4x4.CreateFromQuaternion(rotationChannel.Keyframes[index].QuaternionValue)
            * Matrix4x4.CreateTranslation(translation);
    }

    private static TimeSpan[] ChannelTimes(ImportedAnimation animation, int bone, ImportedAnimationChannelType type)
        => Channel(animation, bone, type).Keyframes.Select(keyframe => keyframe.Time).ToArray();

    private static ImportedAnimationChannel Channel(ImportedAnimation animation, int bone, ImportedAnimationChannelType type)
        => animation.Channels.Single(channel =>
            channel.Target.Kind == ImportedAnimationTargetKind.DirectIndex
            && channel.Target.DirectIndex == bone
            && channel.ChannelType == type);

    private static Quaternion NormalizeStored(Quaternion stored)
    {
        double x = stored.X, y = stored.Y, z = stored.Z, w = stored.W;
        var norm = Math.Sqrt((x * x) + (y * y) + (z * z) + (w * w));
        return new Quaternion((float)(x / norm), (float)(y / norm), (float)(z / norm), (float)(w / norm));
    }

    private static Vector3 Transform(Matrix4x4 matrix, Vector3 position)
        => Vector4.Transform(new Vector4(position, 1f), matrix).XYZ();

    private static float DistancePointSegment(Vector3 point, Vector3 start, Vector3 end)
    {
        var segment = end - start;
        var lengthSquared = Vector3.Dot(segment, segment);
        var t = Math.Clamp(Vector3.Dot(point - start, segment) / lengthSquared, 0f, 1f);
        return Vector3.Distance(point, start + (t * segment));
    }

    private static BhaLegendsFile ReadClip(string path, FileSystem fileSystem)
    {
        var entry = fileSystem.GetFile(path);
        Assert.NotNull(entry);
        using var stream = entry!.Open();
        using var buffered = new MemoryStream();
        stream.CopyTo(buffered);
        return BhaLegendsFile.Read(buffered.ToArray(), path);
    }

    private static Bh3LegendsFile ReadModel(string path, FileSystem fileSystem)
    {
        var entry = fileSystem.GetFile(path);
        Assert.NotNull(entry);
        using var stream = entry!.Open();
        using var buffered = new MemoryStream();
        stream.CopyTo(buffered);
        return Bh3LegendsFile.Read(buffered.ToArray(), path);
    }
}

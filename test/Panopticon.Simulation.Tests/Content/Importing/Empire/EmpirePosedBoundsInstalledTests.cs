using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.Warscape;
using Panopticon.Graphics;
using Panopticon.Graphics.Shaders;
using Panopticon.IO;
using Panopticon.Mathematics;
using Xunit;
using Xunit.Abstractions;

namespace Panopticon.Tests.Content.Importing.Empire;

/// <summary>
/// Installed check of the skinned culling bounds: for soldiers 0-5 composed with the musket and equipment, every frame
/// of the idle and march clips, every CPU-skinned vertex lies inside its sub-object's posed box. Interactive: requires
/// EMPIRE_TOTAL_WAR_PATH; skips at discovery when unset. Device-free.
/// </summary>
[Trait("Category", "Interactive")]
public sealed class EmpirePosedBoundsInstalledTests
{
    private const string UnitKey = "euro_line_infantry";
    private const string IdlePath = "animations/men/musket/mus_stand_trained/mus_t_idle_1.anim";
    private const string MarchPath = "animations/men/musket/mus_trained_locomotion/mus_t_walk_100.anim";
    private const int SoldierCount = 6;
    private const int Seed = 1;
    private const float Tolerance = 1e-4f;

    private readonly ITestOutputHelper _output;

    public EmpirePosedBoundsInstalledTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [EmpireFact]
    public void EveryDrawnVertex_LiesInsideItsPosedBox_ForEveryFrame()
    {
        using var fileSystem = EmpireInstall.CreateFileSystem();
        var composer = new EmpireSoldierComposer(fileSystem, null);
        var clips = new[] { IdlePath, MarchPath }.Select(path => (Path: path, Animation: ImportClip(fileSystem, path))).ToList();

        for (var soldier = 0; soldier < SoldierCount; soldier++)
        {
            var composed = composer.Compose(UnitKey, soldier, seed: Seed, includeWeapon: true, includeEquipment: true);
            var weapon = Assert.IsType<EmpireWeaponPick>(composed.Weapon);
            var expected = new HashSet<string>(StringComparer.Ordinal) { weapon.RecordName };
            foreach (var pick in composed.Equipment.Where(pick => pick.Attached))
            {
                expected.Add(pick.Name!);
            }

            var skinned = SkinnedSubObjects(composed.Model);
            var covered = skinned.Count(sub => expected.Contains(sub.Sub.DisplayName));
            Assert.Equal(expected.Count, covered);
            Assert.True(covered >= 1 + 4, $"soldier {soldier}: only {covered} musket and equipment sub-objects are covered.");

            var skeleton = composed.Model.Skeleton;
            foreach (var (path, animation) in clips)
            {
                for (var frame = 0; frame < FrameCount(animation); frame++)
                {
                    var worlds = PosedWorlds(animation, skeleton, frame);
                    var skinning = Skinning(skeleton, worlds);
                    foreach (var skin in skinned)
                    {
                        Assert.True(
                            skin.Bounds.TryGetPosedBounds(skinning, out var box),
                            $"soldier {soldier} {skin.Sub.DisplayName} {path} frame {frame}: posed bounds are not trusted.");

                        foreach (var vertex in skin.Vertices)
                        {
                            var drawn = ShaderSkinnedPosition(vertex, skinning);
                            AssertInside(box, drawn, $"soldier {soldier} {skin.Sub.DisplayName} {path} frame {frame}");
                        }

                        skin.Stats.Record(skin.Sub.RenderObject.BoundingSphere, box);
                    }
                }
            }

            if (soldier == 0)
            {
                ReportSoldierZero(skinned, weapon.RecordName, expected);
            }
        }
    }

    private void ReportSoldierZero(
        List<SkinnedSubObject> skinned,
        string musketName,
        HashSet<string> attached)
    {
        var largestBody = skinned
            .Where(skin => !attached.Contains(skin.Sub.DisplayName))
            .OrderByDescending(skin => skin.Sub.RenderObject.BoundingSphere.Radius)
            .FirstOrDefault();

        foreach (var skin in skinned)
        {
            var sub = skin.Sub;
            var stat = skin.Stats;

            var role = sub.DisplayName == musketName
                ? "musket"
                : attached.Contains(sub.DisplayName)
                    ? "equipment"
                    : ReferenceEquals(skin, largestBody) ? "largest body part" : "body";
            _output.WriteLine(
                $"[empire] soldier 0 {role} '{sub.DisplayName}': bind sphere radius {sub.RenderObject.BoundingSphere.Radius:F4} m, " +
                $"max centre distance {stat.MaxCentreDistance:F4} m, max posed half-diagonal {stat.MaxHalfDiagonal:F4} m over {stat.Frames} frames");
        }
    }

    private sealed class Stats
    {
        public float MaxCentreDistance;
        public float MaxHalfDiagonal;
        public int Frames;

        public void Record(BoundingSphere bindSphere, AxisAlignedBoundingBox posed)
        {
            MaxCentreDistance = MathF.Max(MaxCentreDistance, Vector3.Distance(bindSphere.Center, posed.GetCenter()));
            MaxHalfDiagonal = MathF.Max(MaxHalfDiagonal, Vector3.Distance(posed.Min, posed.Max) / 2f);
            Frames++;
        }
    }

    private sealed record SkinnedSubObject(ImportedSubObject Sub, MeshShaderResources.MeshVertex.Basic[] Vertices, SkinnedMeshBounds Bounds, Stats Stats);

    private static List<SkinnedSubObject> SkinnedSubObjects(ImportedModel model)
    {
        var result = new List<SkinnedSubObject>();
        foreach (var sub in model.SubObjects)
        {
            if (sub.RenderObject is ImportedMesh { IsSkinned: true } mesh)
            {
                var vertices = ModelMesh.CreateVertices(mesh.Vertices);
                result.Add(new SkinnedSubObject(sub, vertices, SkinnedMeshBounds.Create(vertices), new Stats()));
            }
        }

        return result;
    }

    // Row-vector skinning matrix per bone: inverse bind, then the posed absolute bone world (as the importer tests compose them).
    private static Matrix4x4[] Skinning(ImportedSkeleton skeleton, Matrix4x4[] worlds)
    {
        var skinning = new Matrix4x4[skeleton.Bones.Count];
        for (var b = 0; b < skinning.Length; b++)
        {
            skinning[b] = skeleton.Bones[b].InverseBindMatrix * worlds[b];
        }

        return skinning;
    }

    // The skinning shader's sum: weights are not normalised; slot 1 reads Position1.
    private static Vector3 ShaderSkinnedPosition(MeshShaderResources.MeshVertex.Basic vertex, Matrix4x4[] skinning)
    {
        return Vector3.Transform(vertex.Position0, skinning[vertex.BoneIndex0]) * vertex.BoneWeight0
            + Vector3.Transform(vertex.Position1, skinning[vertex.BoneIndex1]) * vertex.BoneWeight1
            + Vector3.Transform(vertex.Position0, skinning[vertex.BoneIndex2]) * vertex.BoneWeight2
            + Vector3.Transform(vertex.Position0, skinning[vertex.BoneIndex3]) * vertex.BoneWeight3;
    }

    private static void AssertInside(AxisAlignedBoundingBox box, Vector3 point, string context)
    {
        Assert.True(
            point.X >= box.Min.X - Tolerance && point.X <= box.Max.X + Tolerance &&
            point.Y >= box.Min.Y - Tolerance && point.Y <= box.Max.Y + Tolerance &&
            point.Z >= box.Min.Z - Tolerance && point.Z <= box.Max.Z + Tolerance,
            $"{context}: drawn {point} outside [{box.Min}, {box.Max}]");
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
    /// Absolute posed world of every bone at a frame: local = rotation * translation * bind, chained through the parents.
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
}

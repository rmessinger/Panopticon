using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.Shogun2;
using Panopticon.Content.Importing.Warscape;
using Panopticon.FileFormats.Pack;
using Panopticon.FileFormats.Shogun2;
using Panopticon.IO;
using Panopticon.Tests.Content;
using Xunit;

namespace Panopticon.Tests.Content.Importing.Empire;

/// <summary>
/// Motion of engine clips: channels reproduce the authored pose on the STAND bind, and a part poses with its own bone.
/// Install-free, on synthetic clips.
/// </summary>
public sealed class WarscapeEngineMotionTests
{
    private const string StandPath = "animations/engine/cannon/stand.anim";
    private const string FirePath = "animations/engine/cannon/fire.anim";
    private const string ModelPath = "engine/cannon/unit.animatable_rigid_model";
    private const float Tolerance = 1e-4f;

    private static readonly IReadOnlyList<(string Name, int Parent)> Bones = [("root", -1), ("arm", 0)];

    [Fact]
    public void ChannelsReproduceTheAuthoredPoseWhenComposedWithTheStandBind()
    {
        byte[] stand = Stand();
        byte[] fire = Fire();
        var fileSystem = FileSystemWith((StandPath, stand), (FirePath, fire));
        ImportedSkeleton bind = StandBind(stand);
        AnimFile authored = WarscapeAnimationImporter.ParseClip(fire, FirePath);

        ImportedAnimation animation = new WarscapeAnimationImporter(null).ImportAnimationAgainst(FirePath, Context(fileSystem), bind)!;

        for (int frame = 0; frame < authored.FrameCount; frame++)
        {
            for (int bone = 0; bone < Bones.Count; bone++)
            {
                Matrix4x4 offset = Offset(animation, bone, frame);
                Matrix4x4 composed = offset * bind.Bones[bone].BindLocalMatrix;
                Assert.True(
                    Near(Shogun2SkeletonImporter.ToLocalMatrix(Shogun2SkeletonImporter.GetEnginePose(authored, frame, bone)), composed),
                    $"frame {frame} bone {bone} does not reproduce the authored pose.");
            }
        }
    }

    [Fact]
    public void FrameZeroIsRelativeToTheStandBindNotTheClipsOwnFrameZero()
    {
        byte[] stand = Stand();
        byte[] fire = Fire();
        var fileSystem = FileSystemWith((StandPath, stand), (FirePath, fire));
        ImportedSkeleton bind = StandBind(stand);

        ImportedAnimation animation = new WarscapeAnimationImporter(null).ImportAnimationAgainst(FirePath, Context(fileSystem), bind)!;

        // The fire clip's frame 0 moves the root off the STAND pose, so its offset at frame 0 is not identity.
        Matrix4x4 rootOffset = Offset(animation, 0, 0);
        Assert.False(Near(Matrix4x4.Identity, rootOffset), "frame 0 offset is identity: the clip was bound to its own frame 0.");
        Assert.True(Near(Shogun2SkeletonImporter.ToLocalMatrix(Shogun2SkeletonImporter.GetEnginePose(WarscapeAnimationImporter.ParseClip(fire, FirePath), 0, 0)),
            rootOffset * bind.Bones[0].BindLocalMatrix));
    }

    [Fact]
    public void PartPosesWithTheBoneItIsParentedTo()
    {
        byte[] stand = Stand();
        byte[] fire = Fire();
        var fileSystem = FileSystemWith((StandPath, stand), (FirePath, fire), (ModelPath, PartOnArm()));
        ImportedSkeleton bind = StandBind(stand);
        AnimFile authored = WarscapeAnimationImporter.ParseClip(fire, FirePath);

        ImportedModel model = new WarscapeAnimatableModelImporter(null).Import(ModelPath, Context(fileSystem), bind, null)!;
        ImportedSubObject part = Assert.Single(model.SubObjects);
        Assert.Equal(1, part.ParentBoneIndex);

        ImportedMesh mesh = Assert.IsType<ImportedMesh>(part.RenderObject);
        for (int frame = 0; frame < authored.FrameCount; frame++)
        {
            Matrix4x4 armWorld = AuthoredWorld(authored, frame, 1);
            foreach (ImportedVertex vertex in mesh.Vertices)
            {
                Vector3 posed = Vector3.Transform(vertex.Position, AuthoredWorld(authored, frame, part.ParentBoneIndex));
                Vector3 expected = Vector3.Transform(vertex.Position, armWorld);
                Assert.True(Vector3.Distance(posed, expected) < Tolerance, $"frame {frame}: part posed at {posed}, expected {expected}.");
            }
        }
    }

    /// <summary>Two bones, three frames. Frame 0 is the bind the STAND clip authors.</summary>
    private static byte[] Stand()
    {
        IReadOnlyList<IReadOnlyList<(Vector3 Translation, Quaternion Rotation)>> frames =
        [
            [(new Vector3(1, 2, 3), Quaternion.Identity), (new Vector3(0, 1, 0), Quaternion.Identity)],
            [(new Vector3(1, 2, 3), Quaternion.Identity), (new Vector3(0, 1, 0), Quaternion.Identity)],
            [(new Vector3(1, 2, 3), Quaternion.Identity), (new Vector3(0, 1, 0), Quaternion.Identity)],
        ];
        return WarscapeEngineModelBuilder.BuildClip(Bones, frames);
    }

    /// <summary>The fire clip's own frame 0 differs from STAND, and its later frames rotate and move both bones.</summary>
    private static byte[] Fire()
    {
        var rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.4f);
        IReadOnlyList<IReadOnlyList<(Vector3 Translation, Quaternion Rotation)>> frames =
        [
            [(new Vector3(1, 2, 2), Quaternion.Identity), (new Vector3(0, 1, 0), Quaternion.Identity)],
            [(new Vector3(1, 2, 3.5f), rotation), (new Vector3(0, 1.2f, 0.1f), rotation)],
            [(new Vector3(0.5f, 2, 3), Quaternion.Identity), (new Vector3(0, 1, 0.5f), rotation)],
        ];
        return WarscapeEngineModelBuilder.BuildClip(Bones, frames);
    }

    /// <summary>A part of two vertices bound to the arm (bone 1) in the STAND pose.</summary>
    private static byte[] PartOnArm()
    {
        var mesh = new WarscapeRigidMeshSpec
        {
            Vertices =
            [
                RigidVertexSpec.At(new Vector3(0.5f, 0.25f, 0.0f), Vector3.UnitZ, Vector2.Zero),
                RigidVertexSpec.At(new Vector3(0.0f, 0.5f, 0.25f), Vector3.UnitZ, Vector2.Zero),
                RigidVertexSpec.At(new Vector3(0.25f, 0.0f, 0.5f), Vector3.UnitZ, Vector2.Zero),
            ],
            Indices = [0, 1, 2],
        };
        return WarscapeEngineModelBuilder.BuildAnimatable([(mesh, 1u)]);
    }

    private static ImportedSkeleton StandBind(byte[] stand)
    {
        return Shogun2SkeletonImporter.CreateSkeleton(StandPath, WarscapeAnimationImporter.ParseClip(stand, StandPath));
    }

    private static Matrix4x4 AuthoredWorld(AnimFile clip, int frame, int bone)
    {
        Matrix4x4 local = Shogun2SkeletonImporter.ToLocalMatrix(Shogun2SkeletonImporter.GetEnginePose(clip, frame, bone));
        int parent = clip.Bones[bone].ParentIndex;
        return parent < 0 ? local : local * AuthoredWorld(clip, frame, parent);
    }

    /// <summary>The offset matrix of one bone at one keyframe, rebuilt from its translation and rotation channels.</summary>
    private static Matrix4x4 Offset(ImportedAnimation animation, int bone, int frame)
    {
        string name = Bones[bone].Name;
        var target = animation.Channels.Where(channel => channel.Target.BoneName == name).ToList();
        Vector3 translation = new(
            target.Single(channel => channel.ChannelType == ImportedAnimationChannelType.TranslationX).Keyframes[frame].FloatValue,
            target.Single(channel => channel.ChannelType == ImportedAnimationChannelType.TranslationY).Keyframes[frame].FloatValue,
            target.Single(channel => channel.ChannelType == ImportedAnimationChannelType.TranslationZ).Keyframes[frame].FloatValue);
        Quaternion rotation = target.Single(channel => channel.ChannelType == ImportedAnimationChannelType.Quaternion).Keyframes[frame].QuaternionValue;
        return Matrix4x4.CreateFromQuaternion(rotation) * Matrix4x4.CreateTranslation(translation);
    }

    private static bool Near(Matrix4x4 expected, Matrix4x4 actual)
    {
        return Math.Abs(expected.M11 - actual.M11) < Tolerance && Math.Abs(expected.M12 - actual.M12) < Tolerance
            && Math.Abs(expected.M13 - actual.M13) < Tolerance && Math.Abs(expected.M14 - actual.M14) < Tolerance
            && Math.Abs(expected.M21 - actual.M21) < Tolerance && Math.Abs(expected.M22 - actual.M22) < Tolerance
            && Math.Abs(expected.M23 - actual.M23) < Tolerance && Math.Abs(expected.M24 - actual.M24) < Tolerance
            && Math.Abs(expected.M31 - actual.M31) < Tolerance && Math.Abs(expected.M32 - actual.M32) < Tolerance
            && Math.Abs(expected.M33 - actual.M33) < Tolerance && Math.Abs(expected.M34 - actual.M34) < Tolerance
            && Math.Abs(expected.M41 - actual.M41) < Tolerance && Math.Abs(expected.M42 - actual.M42) < Tolerance
            && Math.Abs(expected.M43 - actual.M43) < Tolerance && Math.Abs(expected.M44 - actual.M44) < Tolerance;
    }

    private static AssetImportContext Context(FileSystem fileSystem)
    {
        return new AssetImportContext(fileSystem, null);
    }

    private static MemoryFileSystem FileSystemWith(params (string Path, byte[] Bytes)[] files)
    {
        var fileSystem = new MemoryFileSystem();
        foreach (var (path, bytes) in files)
        {
            fileSystem.AddFile(path, bytes);
        }

        return fileSystem;
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Panopticon.FileFormats.Pack;
using Xunit;

namespace Panopticon.Tests.Content.Importing.Empire;

/// <summary>Install-free tests of the <c>.animatable_rigid_model</c> and <c>.rigid_model_animation</c> readers.</summary>
public sealed class WarscapeEngineModelReaderTests
{
    private const string ModelPath = "rigidmodels/test/unit.animatable_rigid_model";
    private const string AnimationPath = "animations/test/unit.rigid_model_animation";

    private static WarscapeRigidMeshSpec Mesh(uint version, string diffuse) => new()
    {
        Version = version,
        Diffuse = diffuse,
        Vertices =
        [
            RigidVertexSpec.At(new Vector3(1, 2, 3), new Vector3(0, 0, 1), new Vector2(0.25f, 0.75f)),
            RigidVertexSpec.At(new Vector3(4, 5, 6), new Vector3(0, 0, 1), new Vector2(0.5f, 0.5f)),
            RigidVertexSpec.At(new Vector3(7, 8, 9), new Vector3(0, 0, 1), new Vector2(1f, 0f)),
        ],
        Indices = [0, 1, 2],
    };

    private static IReadOnlyList<(WarscapeRigidMeshSpec Mesh, uint BoneIndex)> TwoParts() =>
        [(Mesh(4, "first_diffuse"), 0u), (Mesh(5, "second_diffuse"), 1u)];

    private static IReadOnlyList<(WarscapeRigidMeshSpec Mesh, uint BoneIndex)> OnePart(uint version = 4, uint boneIndex = 0) =>
        [(Mesh(version, "single_diffuse"), boneIndex)];

    // ---- 1. valid ----

    [Fact]
    public void AnimatableValidReadsTwoPartsWithVersionsAndBoneIndices()
    {
        byte[] bytes = WarscapeEngineModelBuilder.BuildAnimatable(TwoParts());

        WarscapeAnimatableModelFile file = WarscapeAnimatableModelFile.Read(bytes, ModelPath);

        Assert.Equal(ModelPath, file.Path);
        Assert.Equal(2, file.Parts.Count);
        Assert.Equal(4u, file.Parts[0].Mesh.Version);
        Assert.Equal(5u, file.Parts[1].Mesh.Version);
        Assert.Equal(0u, file.Parts[0].BoneIndex);
        Assert.Equal(1u, file.Parts[1].BoneIndex);
        Assert.Equal(new Vector3(4, 5, 6), file.Parts[0].Mesh.Vertices[1].Position);
        Assert.Equal(new WarscapeRigidTexture(false, "second_diffuse"), file.Parts[1].Mesh.Diffuse);
    }

    [Fact]
    public void RigidAnimationValidReadsTwoPartsAndExactClip()
    {
        byte[] clip = WarscapeEngineModelBuilder.BuildClip(boneCount: 2);
        byte[] bytes = WarscapeEngineModelBuilder.BuildAnimation(TwoParts(), clip);

        WarscapeRigidAnimationFile file = WarscapeRigidAnimationFile.Read(bytes, AnimationPath);

        Assert.Equal(AnimationPath, file.Path);
        Assert.Equal(2, file.Parts.Count);
        Assert.Equal(4u, file.Parts[0].Mesh.Version);
        Assert.Equal(5u, file.Parts[1].Mesh.Version);
        Assert.Equal(0u, file.Parts[0].BoneIndex);
        Assert.Equal(1u, file.Parts[1].BoneIndex);
        Assert.Equal(new Vector3(4, 5, 6), file.Parts[0].Mesh.Vertices[1].Position);
        Assert.Equal(2u, file.BoneCount);
        Assert.Equal(clip, file.ClipBytes.ToArray());
    }

    // ---- 2. truncated ----

    [Theory]
    [InlineData(2)]
    [InlineData(12)]
    [InlineData(40)]
    public void AnimatableTruncatedAtCutPointsIsInvalidData(int cut)
    {
        byte[] bytes = WarscapeEngineModelBuilder.BuildAnimatable(TwoParts());

        Assert.Throws<InvalidDataException>(() => WarscapeAnimatableModelFile.Read(bytes[..cut], ModelPath));
    }

    [Fact]
    public void AnimatableTruncatedInsideBoneIndexIsInvalidData()
    {
        byte[] bytes = WarscapeEngineModelBuilder.BuildAnimatable(OnePart());

        Assert.Throws<InvalidDataException>(() => WarscapeAnimatableModelFile.Read(bytes[..^2], ModelPath));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(12)]
    [InlineData(40)]
    public void RigidAnimationTruncatedInsidePartsIsInvalidData(int cut)
    {
        byte[] bytes = WarscapeEngineModelBuilder.BuildAnimation(TwoParts(), WarscapeEngineModelBuilder.BuildClip(2));

        Assert.Throws<InvalidDataException>(() => WarscapeRigidAnimationFile.Read(bytes[..cut], AnimationPath));
    }

    [Fact]
    public void RigidAnimationTruncatedInsideBoneIndexIsInvalidData()
    {
        byte[] clip = WarscapeEngineModelBuilder.BuildClip(1);
        byte[] bytes = WarscapeEngineModelBuilder.BuildAnimation(OnePart(), clip);
        int boneIndexStart = bytes.Length - clip.Length - 2;

        Assert.Throws<InvalidDataException>(() => WarscapeRigidAnimationFile.Read(bytes[..boneIndexStart], AnimationPath));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(20)]
    public void RigidAnimationTruncatedInsideClipIsInvalidData(int clipCut)
    {
        byte[] clip = WarscapeEngineModelBuilder.BuildClip(2);
        byte[] bytes = WarscapeEngineModelBuilder.BuildAnimation(TwoParts(), clip);

        Assert.Throws<InvalidDataException>(() => WarscapeRigidAnimationFile.Read(bytes[..^clipCut], AnimationPath));
    }

    // ---- 3. unknown version and missing signature ----

    [Theory]
    [InlineData(1u)]
    [InlineData(3u)]
    public void AnimatableUnknownVersionIsNotSupported(uint version)
    {
        byte[] bytes = WarscapeEngineModelBuilder.BuildAnimatable(OnePart(version));

        NotSupportedException exception = Assert.Throws<NotSupportedException>(() => WarscapeAnimatableModelFile.Read(bytes, ModelPath));

        Assert.Contains($"rigid_model version {version} layout is not established", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(1u)]
    [InlineData(3u)]
    public void RigidAnimationUnknownVersionIsNotSupported(uint version)
    {
        byte[] bytes = WarscapeEngineModelBuilder.BuildAnimation(OnePart(version), WarscapeEngineModelBuilder.BuildClip(1));

        NotSupportedException exception = Assert.Throws<NotSupportedException>(() => WarscapeRigidAnimationFile.Read(bytes, AnimationPath));

        Assert.Contains($"rigid_model version {version} layout is not established", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AnimatableMissingSignatureIsNotSupported()
    {
        byte[] bytes = WarscapeEngineModelBuilder.BuildAnimatable(
            [(new WarscapeRigidMeshSpec { Magic = 0 }, 0u)]);

        NotSupportedException exception = Assert.Throws<NotSupportedException>(() => WarscapeAnimatableModelFile.Read(bytes, ModelPath));

        Assert.Contains("no 0x12345678 signature", exception.Message, StringComparison.Ordinal);
        Assert.Contains(ModelPath, exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RigidAnimationMissingSignatureIsNotSupported()
    {
        byte[] bytes = WarscapeEngineModelBuilder.BuildAnimation(
            [(new WarscapeRigidMeshSpec { Magic = 0 }, 0u)],
            WarscapeEngineModelBuilder.BuildClip(1));

        NotSupportedException exception = Assert.Throws<NotSupportedException>(() => WarscapeRigidAnimationFile.Read(bytes, AnimationPath));

        Assert.Contains("no 0x12345678 signature", exception.Message, StringComparison.Ordinal);
        Assert.Contains(AnimationPath, exception.Message, StringComparison.Ordinal);
    }

    // ---- 4. bad counts and bad vertex count ----

    [Fact]
    public void AnimatableZeroCountIsInvalidData()
    {
        byte[] bytes = WarscapeEngineModelBuilder.BuildAnimatable([], countField: 0);

        InvalidDataException exception = Assert.Throws<InvalidDataException>(() => WarscapeAnimatableModelFile.Read(bytes, ModelPath));

        Assert.Contains(ModelPath, exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AnimatableCountLargerThanRecordsIsInvalidData()
    {
        byte[] bytes = WarscapeEngineModelBuilder.BuildAnimatable(OnePart(), countField: 2);

        Assert.Throws<InvalidDataException>(() => WarscapeAnimatableModelFile.Read(bytes, ModelPath));
    }

    [Fact]
    public void AnimatableMaxCountIsInvalidDataWithoutAllocating()
    {
        byte[] bytes = WarscapeEngineModelBuilder.BuildAnimatable(OnePart(), countField: uint.MaxValue);

        Assert.Throws<InvalidDataException>(() => WarscapeAnimatableModelFile.Read(bytes, ModelPath));
    }

    [Fact]
    public void RigidAnimationCountLargerThanRecordsIsInvalidData()
    {
        byte[] bytes = WarscapeEngineModelBuilder.BuildAnimation(OnePart(), WarscapeEngineModelBuilder.BuildClip(1), countField: 3);

        Assert.Throws<InvalidDataException>(() => WarscapeRigidAnimationFile.Read(bytes, AnimationPath));
    }

    [Fact]
    public void RigidAnimationMaxCountIsInvalidDataWithoutAllocating()
    {
        byte[] bytes = WarscapeEngineModelBuilder.BuildAnimation(OnePart(), WarscapeEngineModelBuilder.BuildClip(1), countField: uint.MaxValue);

        Assert.Throws<InvalidDataException>(() => WarscapeRigidAnimationFile.Read(bytes, AnimationPath));
    }

    [Fact]
    public void AnimatableBadVertexCountFieldIsInvalidData()
    {
        byte[] bytes = WarscapeEngineModelBuilder.BuildAnimatable(
            [(new WarscapeRigidMeshSpec { VertexCountField = uint.MaxValue, Vertices = [RigidVertexSpec.At(Vector3.Zero, Vector3.UnitZ, Vector2.Zero)] }, 0u)]);

        Assert.Throws<InvalidDataException>(() => WarscapeAnimatableModelFile.Read(bytes, ModelPath));
    }

    [Fact]
    public void RigidAnimationBadVertexCountFieldIsInvalidData()
    {
        byte[] bytes = WarscapeEngineModelBuilder.BuildAnimation(
            [(new WarscapeRigidMeshSpec { VertexCountField = uint.MaxValue, Vertices = [RigidVertexSpec.At(Vector3.Zero, Vector3.UnitZ, Vector2.Zero)] }, 0u)],
            WarscapeEngineModelBuilder.BuildClip(1));

        Assert.Throws<InvalidDataException>(() => WarscapeRigidAnimationFile.Read(bytes, AnimationPath));
    }

    // ---- 5. trailing bytes and bone index range ----

    [Fact]
    public void AnimatableTrailingByteIsInvalidData()
    {
        byte[] bytes = WarscapeEngineModelBuilder.BuildAnimatable(OnePart()).Concat(new byte[] { 0 }).ToArray();

        InvalidDataException exception = Assert.Throws<InvalidDataException>(() => WarscapeAnimatableModelFile.Read(bytes, ModelPath));

        Assert.Contains("trailing", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RigidAnimationBoneIndexAboveClipBoneCountIsInvalidData()
    {
        byte[] bytes = WarscapeEngineModelBuilder.BuildAnimation(OnePart(boneIndex: 2), WarscapeEngineModelBuilder.BuildClip(2));

        InvalidDataException exception = Assert.Throws<InvalidDataException>(() => WarscapeRigidAnimationFile.Read(bytes, AnimationPath));

        Assert.Contains(AnimationPath, exception.Message, StringComparison.Ordinal);
    }

    // ---- 6. rigid animation with zero parts ----

    [Fact]
    public void RigidAnimationWithZeroPartsReadsClipOnly()
    {
        byte[] clip = WarscapeEngineModelBuilder.BuildClip(boneCount: 1);
        byte[] bytes = WarscapeEngineModelBuilder.BuildAnimation([], clip, countField: 0);

        WarscapeRigidAnimationFile file = WarscapeRigidAnimationFile.Read(bytes, AnimationPath);

        Assert.Empty(file.Parts);
        Assert.Equal(1u, file.BoneCount);
        Assert.Equal(clip, file.ClipBytes.ToArray());
    }
}

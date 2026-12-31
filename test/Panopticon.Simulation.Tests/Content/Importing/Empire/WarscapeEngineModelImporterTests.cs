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
using Panopticon.Tests.Content;
using Xunit;

namespace Panopticon.Tests.Content.Importing.Empire;

/// <summary>Install-free tests of the <c>.animatable_rigid_model</c> and <c>.rigid_model_animation</c> importers.</summary>
public sealed class WarscapeEngineModelImporterTests
{
    private const string ModelPath = "rigidmodels/unit/unit.animatable_rigid_model";
    private const string AnimationPath = "rigidmodels/unit/unit.rigid_model_animation";
    private const string TextureDirectory = "EngineModels/Textures";

    private static readonly IReadOnlyList<(string Name, int Parent)> TwoBones = [("root", -1), ("arm", 0)];

    // ---- 1. valid, truncated, unknown version, bad count, through the importer ----

    [Fact]
    public void AnimatableImportParentsEachPartToItsFileBone()
    {
        var fileSystem = FileSystemWith((ModelPath, WarscapeEngineModelBuilder.BuildAnimatable(TwoParts())));

        ImportedModel model = AnimatableImporter(null).Import(ModelPath, Context(fileSystem), Skeleton(3), textureDirectory: null)!;

        Assert.Equal(new[] { 0, 2 }, model.SubObjects.Select(subObject => subObject.ParentBoneIndex));
        Assert.Equal(ImportedSkeletonOrigin.Referenced, model.SkeletonOrigin);
        Assert.Equal(Shogun2AxisSystem.ToEnginePosition(new Vector3(4, 5, 6)), FirstMesh(model.SubObjects[1]).Vertices[1].Position);
    }

    [Fact]
    public void AnimatableWithoutSkeletonUsesPlaceholderBonesAndReportsThem()
    {
        var fileSystem = FileSystemWith((ModelPath, WarscapeEngineModelBuilder.BuildAnimatable(TwoParts())));
        var diagnostics = new ExternalImportDiagnostics();

        ImportedModel model = AnimatableImporter(diagnostics).ImportModel(ModelPath, Context(fileSystem))!;

        Assert.Equal(new[] { "part_bone_0", "part_bone_1", "part_bone_2" }, model.Skeleton.Bones.Select(bone => bone.Name));
        Assert.Equal(new[] { 0, 2 }, model.SubObjects.Select(subObject => subObject.ParentBoneIndex));
        Assert.Contains(diagnostics.Entries, entry => entry.Reason == WarscapeAnimatableModelImporter.UnboundSkeletonReason);
    }

    [Fact]
    public void AnimatableBoneIndexAboveSkeletonIsInvalidData()
    {
        var fileSystem = FileSystemWith((ModelPath, WarscapeEngineModelBuilder.BuildAnimatable(TwoParts())));

        Assert.Throws<InvalidDataException>(() => AnimatableImporter(null).Import(ModelPath, Context(fileSystem), Skeleton(2), null));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(12)]
    [InlineData(40)]
    public void AnimatableTruncatedAtCutPointsIsInvalidData(int cut)
    {
        byte[] bytes = WarscapeEngineModelBuilder.BuildAnimatable(TwoParts());
        var fileSystem = FileSystemWith((ModelPath, bytes[..cut]));

        Assert.Throws<InvalidDataException>(() => AnimatableImporter(null).ImportModel(ModelPath, Context(fileSystem)));
    }

    [Fact]
    public void AnimatableTruncatedInsideBoneIndexIsInvalidData()
    {
        byte[] bytes = WarscapeEngineModelBuilder.BuildAnimatable(TwoParts());
        var fileSystem = FileSystemWith((ModelPath, bytes[..^2]));

        Assert.Throws<InvalidDataException>(() => AnimatableImporter(null).ImportModel(ModelPath, Context(fileSystem)));
    }

    [Theory]
    [InlineData(1u)]
    [InlineData(3u)]
    public void AnimatableUnknownVersionIsNotSupported(uint version)
    {
        var fileSystem = FileSystemWith((ModelPath, WarscapeEngineModelBuilder.BuildAnimatable(OnePart(version))));

        NotSupportedException exception = Assert.Throws<NotSupportedException>(() =>
            AnimatableImporter(null).ImportModel(ModelPath, Context(fileSystem)));

        Assert.Contains("layout is not established", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AnimatableMissingSignatureIsNotSupported()
    {
        var fileSystem = FileSystemWith((ModelPath, WarscapeEngineModelBuilder.BuildAnimatable([(new WarscapeRigidMeshSpec { Magic = 0 }, 0u)])));

        Assert.Throws<NotSupportedException>(() => AnimatableImporter(null).ImportModel(ModelPath, Context(fileSystem)));
    }

    [Fact]
    public void AnimatableZeroCountIsInvalidData()
    {
        var fileSystem = FileSystemWith((ModelPath, WarscapeEngineModelBuilder.BuildAnimatable([], countField: 0)));

        Assert.Throws<InvalidDataException>(() => AnimatableImporter(null).ImportModel(ModelPath, Context(fileSystem)));
    }

    [Theory]
    [InlineData(2u)]
    [InlineData(uint.MaxValue)]
    public void AnimatableCountBeyondRecordsIsInvalidDataWithoutAllocating(uint count)
    {
        var fileSystem = FileSystemWith((ModelPath, WarscapeEngineModelBuilder.BuildAnimatable(OnePart(), countField: count)));

        Assert.Throws<InvalidDataException>(() => AnimatableImporter(null).ImportModel(ModelPath, Context(fileSystem)));
    }

    [Fact]
    public void AnimatableBadVertexCountFieldIsInvalidData()
    {
        var mesh = new WarscapeRigidMeshSpec { VertexCountField = uint.MaxValue, Vertices = [RigidVertexSpec.At(Vector3.Zero, Vector3.UnitZ, Vector2.Zero)] };
        var fileSystem = FileSystemWith((ModelPath, WarscapeEngineModelBuilder.BuildAnimatable([(mesh, 0u)])));

        Assert.Throws<InvalidDataException>(() => AnimatableImporter(null).ImportModel(ModelPath, Context(fileSystem)));
    }

    [Fact]
    public void AnimatableNonFiniteReferencedPositionIsInvalidData()
    {
        var mesh = new WarscapeRigidMeshSpec
        {
            Vertices =
            [
                RigidVertexSpec.At(new Vector3(float.NaN, 0, 0), Vector3.UnitZ, Vector2.Zero),
                RigidVertexSpec.At(Vector3.UnitX, Vector3.UnitZ, Vector2.Zero),
                RigidVertexSpec.At(Vector3.UnitY, Vector3.UnitZ, Vector2.Zero),
            ],
            Indices = [0, 1, 2],
        };
        var fileSystem = FileSystemWith((ModelPath, WarscapeEngineModelBuilder.BuildAnimatable([(mesh, 0u)])));

        InvalidDataException exception = Assert.Throws<InvalidDataException>(() => AnimatableImporter(null).ImportModel(ModelPath, Context(fileSystem)));

        Assert.Contains("non-finite", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AnimatableNavalPathIsRejectedBeforeParsing()
    {
        var fileSystem = FileSystemWith(("rigidmodels/naval/ship.animatable_rigid_model", new byte[] { 1, 2, 3 }));

        NotSupportedException exception = Assert.Throws<NotSupportedException>(() =>
            AnimatableImporter(null).ImportModel("rigidmodels/naval/ship.animatable_rigid_model", Context(fileSystem)));

        Assert.Equal(WarscapeRigidModelImporter.ShipMessage, exception.Message);
    }

    // ---- 1 and 2. rigid_model_animation ----

    [Fact]
    public void RigidAnimationImportParentsPartsAndBindsSkeletonToClipFrameZero()
    {
        byte[] clip = Clip();
        IReadOnlyList<(WarscapeRigidMeshSpec Mesh, uint BoneIndex)> parts = [(Mesh(4, "first_diffuse"), 0u), (Mesh(5, "second_diffuse"), 1u)];
        var fileSystem = FileSystemWith((AnimationPath, WarscapeEngineModelBuilder.BuildAnimation(parts, clip)));

        ImportedModel model = RigidImporter(null).ImportModel(AnimationPath, Context(fileSystem))!;

        Assert.Equal(new[] { 0, 1 }, model.SubObjects.Select(subObject => subObject.ParentBoneIndex));
        Assert.Equal(ImportedSkeletonOrigin.Embedded, model.SkeletonOrigin);
        AnimFile parsed = WarscapeAnimationImporter.ParseClip(clip, AnimationPath);
        for (int bone = 0; bone < parsed.Bones.Count; bone++)
        {
            Assert.Equal(Shogun2SkeletonImporter.GetEnginePose(parsed, 0, bone).Translation, model.Skeleton.Bones[bone].BindTranslation);
        }
    }

    [Fact]
    public void RigidAnimationImportAnimationBindsTheEmbeddedClipToItsOwnFrameZero()
    {
        var fileSystem = FileSystemWith((AnimationPath, WarscapeEngineModelBuilder.BuildAnimation(OnePart(), Clip())));

        ImportedAnimation animation = RigidImporter(null).ImportAnimation(AnimationPath, Context(fileSystem))!;

        Assert.Equal(TwoBones.Count, animation.Channels.Count / 4);
        Assert.All(FrameZeroOffsets(animation), offset => AssertIdentity(offset));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(12)]
    [InlineData(40)]
    public void RigidAnimationTruncatedInsidePartsIsInvalidData(int cut)
    {
        byte[] bytes = WarscapeEngineModelBuilder.BuildAnimation(TwoParts(), Clip());
        var fileSystem = FileSystemWith((AnimationPath, bytes[..cut]));

        Assert.Throws<InvalidDataException>(() => RigidImporter(null).ImportModel(AnimationPath, Context(fileSystem)));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(20)]
    public void RigidAnimationTruncatedInsideClipIsInvalidData(int fromEnd)
    {
        byte[] bytes = WarscapeEngineModelBuilder.BuildAnimation(TwoParts(), Clip());
        var fileSystem = FileSystemWith((AnimationPath, bytes[..^fromEnd]));

        Assert.Throws<InvalidDataException>(() => RigidImporter(null).ImportModel(AnimationPath, Context(fileSystem)));
    }

    [Theory]
    [InlineData(1u)]
    [InlineData(3u)]
    public void RigidAnimationUnknownVersionIsNotSupported(uint version)
    {
        var fileSystem = FileSystemWith((AnimationPath, WarscapeEngineModelBuilder.BuildAnimation(OnePart(version), Clip())));

        NotSupportedException exception = Assert.Throws<NotSupportedException>(() =>
            RigidImporter(null).ImportModel(AnimationPath, Context(fileSystem)));

        Assert.Contains("layout is not established", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RigidAnimationMissingSignatureIsNotSupported()
    {
        var fileSystem = FileSystemWith((AnimationPath, WarscapeEngineModelBuilder.BuildAnimation([(new WarscapeRigidMeshSpec { Magic = 0 }, 0u)], Clip())));

        Assert.Throws<NotSupportedException>(() => RigidImporter(null).ImportModel(AnimationPath, Context(fileSystem)));
    }

    [Theory]
    [InlineData(3u)]
    [InlineData(uint.MaxValue)]
    public void RigidAnimationCountBeyondRecordsIsInvalidDataWithoutAllocating(uint count)
    {
        var fileSystem = FileSystemWith((AnimationPath, WarscapeEngineModelBuilder.BuildAnimation(OnePart(), Clip(), countField: count)));

        Assert.Throws<InvalidDataException>(() => RigidImporter(null).ImportModel(AnimationPath, Context(fileSystem)));
    }

    [Fact]
    public void RigidAnimationBadVertexCountFieldIsInvalidData()
    {
        var mesh = new WarscapeRigidMeshSpec { VertexCountField = uint.MaxValue, Vertices = [RigidVertexSpec.At(Vector3.Zero, Vector3.UnitZ, Vector2.Zero)] };
        var fileSystem = FileSystemWith((AnimationPath, WarscapeEngineModelBuilder.BuildAnimation([(mesh, 0u)], Clip())));

        Assert.Throws<InvalidDataException>(() => RigidImporter(null).ImportModel(AnimationPath, Context(fileSystem)));
    }

    [Fact]
    public void RigidAnimationBoneIndexAboveClipBoneCountIsInvalidData()
    {
        var fileSystem = FileSystemWith((AnimationPath, WarscapeEngineModelBuilder.BuildAnimation(OnePart(boneIndex: 2), Clip())));

        Assert.Throws<InvalidDataException>(() => RigidImporter(null).ImportModel(AnimationPath, Context(fileSystem)));
    }

    [Fact]
    public void RigidAnimationWithZeroPartsImportsAnimationButNoModel()
    {
        byte[] clip = Clip();
        var fileSystem = FileSystemWith((AnimationPath, WarscapeEngineModelBuilder.BuildAnimation([], clip, countField: 0)));
        var importer = RigidImporter(null);

        NotSupportedException exception = Assert.Throws<NotSupportedException>(() => importer.ImportModel(AnimationPath, Context(fileSystem)));
        ImportedAnimation animation = importer.ImportAnimation(AnimationPath, Context(fileSystem))!;

        Assert.Contains("no mesh with geometry", exception.Message, StringComparison.Ordinal);
        Assert.NotEmpty(animation.Channels);
    }

    [Fact]
    public void RigidAnimationNavalPathIsRejectedBeforeParsing()
    {
        const string shipPath = "rigidmodels/naval/ship.rigid_model_animation";
        var fileSystem = FileSystemWith((shipPath, new byte[] { 1, 2, 3 }));

        NotSupportedException exception = Assert.Throws<NotSupportedException>(() =>
            RigidImporter(null).ImportAnimation(shipPath, Context(fileSystem)));

        Assert.Equal(WarscapeRigidModelImporter.ShipMessage, exception.Message);
    }

    // ---- 3. texture directory preference ----

    [Fact]
    public void TextureDirectoryPicksTheGivenDirectoryWhenTwoDirectoriesHoldTheSameName()
    {
        byte[] texture = WarscapeEngineModelBuilder.Dxt1Texture();
        var mesh = new WarscapeRigidMeshSpec
        {
            Diffuse = "shared_diffuse",
            Vertices = [RigidVertexSpec.At(Vector3.Zero, Vector3.UnitZ, Vector2.Zero), RigidVertexSpec.At(Vector3.UnitX, Vector3.UnitZ, Vector2.Zero), RigidVertexSpec.At(Vector3.UnitY, Vector3.UnitZ, Vector2.Zero)],
            Indices = [0, 1, 2],
        };
        var fileSystem = FileSystemWith(
            (ModelPath, WarscapeEngineModelBuilder.BuildAnimatable([(mesh, 0u)])),
            ("EngineModels/Textures/shared_diffuse.dds", texture),
            ("EngineModels/Other/shared_diffuse.dds", texture));

        ImportedModel given = AnimatableImporter(null).Import(ModelPath, Context(fileSystem), Skeleton(1), TextureDirectory)!;
        ImportedModel other = AnimatableImporter(null).Import(ModelPath, Context(fileSystem), Skeleton(1), "EngineModels/Other")!;

        Assert.Equal("EngineModels/Textures/shared_diffuse.dds", BaseColour(given));
        Assert.Equal("EngineModels/Other/shared_diffuse.dds", BaseColour(other));
    }

    // ---- helpers ----

    private static WarscapeAnimatableModelImporter AnimatableImporter(ExternalImportDiagnostics? diagnostics)
    {
        return new WarscapeAnimatableModelImporter(diagnostics);
    }

    private static WarscapeRigidAnimationImporter RigidImporter(ExternalImportDiagnostics? diagnostics)
    {
        return new WarscapeRigidAnimationImporter(diagnostics);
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

    private static IReadOnlyList<(WarscapeRigidMeshSpec Mesh, uint BoneIndex)> TwoParts()
    {
        return [(Mesh(4, "first_diffuse"), 0u), (Mesh(5, "second_diffuse"), 2u)];
    }

    private static IReadOnlyList<(WarscapeRigidMeshSpec Mesh, uint BoneIndex)> OnePart(uint version = 4, uint boneIndex = 0)
    {
        return [(Mesh(version, "single_diffuse"), boneIndex)];
    }

    private static WarscapeRigidMeshSpec Mesh(uint version, string diffuse)
    {
        return new WarscapeRigidMeshSpec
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
    }

    /// <summary>Two bones, three frames. Frame 0 is the bind the importers take.</summary>
    private static byte[] Clip()
    {
        var rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.3f);
        IReadOnlyList<IReadOnlyList<(Vector3 Translation, Quaternion Rotation)>> frames =
        [
            [(new Vector3(1, 2, 3), Quaternion.Identity), (new Vector3(0, 1, 0), Quaternion.Identity)],
            [(new Vector3(1, 2, 4), rotation), (new Vector3(0, 1, 1), rotation)],
            [(new Vector3(1, 3, 4), Quaternion.Identity), (new Vector3(0, 2, 1), rotation)],
        ];
        return WarscapeEngineModelBuilder.BuildClip(TwoBones, frames);
    }

    private static ImportedSkeleton Skeleton(int boneCount)
    {
        var bones = Enumerable.Range(0, boneCount)
            .Select(bone => new ImportedBone($"bone_{bone}", bone == 0 ? -1 : 0, Vector3.Zero, Quaternion.Identity))
            .ToList();
        return new ImportedSkeleton("stand", bones);
    }

    private static IEnumerable<ImportedKeyframe> FrameZeroOffsets(ImportedAnimation animation)
    {
        return animation.Channels
            .Where(channel => channel.ChannelType == ImportedAnimationChannelType.Quaternion)
            .Select(channel => channel.Keyframes[0]);
    }

    private static void AssertIdentity(ImportedKeyframe keyframe)
    {
        Assert.True(Quaternion.Dot(keyframe.QuaternionValue, Quaternion.Identity) > 0.9999f);
    }

    private static ImportedMesh FirstMesh(ImportedSubObject subObject)
    {
        return Assert.IsType<ImportedMesh>(subObject.RenderObject);
    }

    private static string BaseColour(ImportedModel model)
    {
        var mesh = FirstMesh(Assert.Single(model.SubObjects));
        return mesh.Materials[0].PbrMetallicRoughness!.BaseColorTexture!.ImageSource.VirtualPath;
    }
}

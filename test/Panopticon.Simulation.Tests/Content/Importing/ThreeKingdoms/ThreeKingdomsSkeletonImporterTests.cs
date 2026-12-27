#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Numerics;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.ThreeKingdoms;
using Panopticon.FileFormats.Pack;
using Panopticon.Tests.Content;
using Xunit;

namespace Panopticon.Simulation.Tests.Content.Importing.ThreeKingdoms;

public sealed class ThreeKingdomsSkeletonImporterTests
{
    private const string SkeletonPath = "synthetic/skeleton.anim";
    private const float Tolerance = 1e-4f;

    private static readonly Vector3 Zero = Vector3.Zero;

    // Source-to-engine basis as used by Shogun2SkeletonImporter: engine = source * B, B maps (x, y, z) -> (z, -x, y).
    private static readonly Matrix4x4 SourceToEngine = new(
        0.0f, -1.0f, 0.0f, 0.0f,
        0.0f, 0.0f, 1.0f, 0.0f,
        1.0f, 0.0f, 0.0f, 0.0f,
        0.0f, 0.0f, 0.0f, 1.0f);

    [Fact]
    public void HandComputedSourcePoseConvertsWithoutInversion()
    {
        // Source X-axis 90 degrees with t(1, 2, 3). Plain conversion: t -> (3, -1, 2), rotation axis X -> +Y.
        byte[] bytes = BuildStaticSkeleton(("root", -1, new Vector3(1, 2, 3), (23170, 0, 0, 23170)));

        ImportedSkeleton skeleton = ThreeKingdomsSkeletonImporter.CreateSkeleton("test", Read(bytes));

        ImportedBone bone = Assert.Single(skeleton.Bones);
        AssertNear(new Vector3(3, -1, 2), bone.BindTranslation);
        AssertNear(Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2), bone.BindRotation);
        Assert.NotEqual(Quaternion.CreateFromAxisAngle(-Vector3.UnitY, MathF.PI / 2), bone.BindRotation);
        Assert.NotEqual(new Vector3(-3, 1, -2), bone.BindTranslation);
    }

    [Fact]
    public void ConversionMatchesShogun2BasisConjugation()
    {
        var translation = new Vector3(1.5f, -2f, 0.25f);
        var rotation = Quaternion.Normalize(new Quaternion(0.3f, -0.4f, 0.5f, 0.7f));
        Matrix4x4 sourceLocal = Matrix4x4.CreateFromQuaternion(rotation) * Matrix4x4.CreateTranslation(translation);
        Matrix4x4 engineLocal = Matrix4x4.Transpose(SourceToEngine) * sourceLocal * SourceToEngine;

        AssertNear(new Vector3(engineLocal.M41, engineLocal.M42, engineLocal.M43), ThreeKingdomsSkeletonImporter.ToEngineTranslation(translation));
        Quaternion conjugated = Quaternion.CreateFromRotationMatrix(engineLocal);
        Quaternion converted = ThreeKingdomsSkeletonImporter.ToEngineRotation(rotation);
        Assert.InRange(MathF.Abs(Quaternion.Dot(conjugated, converted)), 1 - 1e-5f, 1.0f + 1e-5f);
    }

    [Fact]
    public void MultiBoneChainBindsParentBeforeChildWithIdentityInverse()
    {
        byte[] bytes = BuildStaticSkeleton(
            ("root", -1, new Vector3(1, 2, 3), (23170, 0, 0, 23170)),
            ("spine", 0, new Vector3(0, 0, 2), (0, 0, 0, 32767)),
            ("arm", 1, new Vector3(0, 1, 0), (0, 0, 23170, 23170)),
            ("hand", 2, new Vector3(1, 0, 0), (0, 0, 0, 32767)));

        ImportedSkeleton skeleton = ThreeKingdomsSkeletonImporter.CreateSkeleton("chain", Read(bytes));

        Assert.Equal(new[] { "root", "spine", "arm", "hand" }, skeleton.Bones.Select(bone => bone.Name));
        Assert.Equal(new[] { -1, 0, 1, 2 }, skeleton.Bones.Select(bone => bone.ParentIndex));
        Vector3[] expectedTranslations =
        {
            new(3, -1, 2),
            new(2, 0, 0),
            new(0, 0, 1),
            new(0, -1, 0),
        };
        Quaternion[] expectedRotations =
        {
            Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2),
            Quaternion.Identity,
            Quaternion.CreateFromAxisAngle(-Vector3.UnitX, MathF.PI / 2),
            Quaternion.Identity,
        };
        var worlds = new Matrix4x4[skeleton.Bones.Count];
        for (int bone = 0; bone < skeleton.Bones.Count; bone++)
        {
            ImportedBone imported = skeleton.Bones[bone];
            AssertNear(expectedTranslations[bone], imported.BindTranslation);
            AssertNear(expectedRotations[bone], imported.BindRotation);
            Matrix4x4 expectedLocal = Matrix4x4.CreateFromQuaternion(expectedRotations[bone])
                * Matrix4x4.CreateTranslation(expectedTranslations[bone]);
            AssertMatrixNear(expectedLocal, imported.BindLocalMatrix);
            Assert.Equal(1.0f, imported.BindScale);

            worlds[bone] = imported.ParentIndex < 0
                ? imported.BindLocalMatrix
                : imported.BindLocalMatrix * worlds[imported.ParentIndex];
            Assert.True(Matrix4x4.Invert(worlds[bone], out Matrix4x4 expectedInverse));
            AssertMatrixNear(expectedInverse, imported.InverseBindMatrix);
            AssertMatrixNear(Matrix4x4.Identity, imported.InverseBindMatrix * worlds[bone]);
        }
    }

    [Fact]
    public void DuplicateBoneNamesDifferingOnlyByCaseFailWithPathAndIndices()
    {
        byte[] bytes = BuildStaticSkeleton(
            ("Spine", -1, Zero, (0, 0, 0, 32767)),
            ("root", 0, Zero, (0, 0, 0, 32767)),
            ("spine", 0, Zero, (0, 0, 0, 32767)));

        InvalidDataException exception = Assert.Throws<InvalidDataException>(() =>
            ThreeKingdomsSkeletonImporter.CreateSkeleton("dupes", Read(bytes)));
        Assert.Contains(SkeletonPath, exception.Message);
        Assert.Contains("bones 0 'Spine' and 2 'spine'", exception.Message);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MissingBindTrackFailsWithBoneContext(bool missingRotation)
    {
        var builder = ThreeKingdomsAnimBuilder.WithBones(("root", -1), ("spine", 0));
        builder.TranslationRemaps[0] = ThreeKingdomsAnimFile.StaticRemapBase;
        builder.RotationRemaps[0] = ThreeKingdomsAnimFile.StaticRemapBase;
        builder.StaticTranslations.Add(Zero);
        builder.StaticRotations.Add((0, 0, 0, 32767));
        builder.TranslationRemaps[1] = ThreeKingdomsAnimFile.AbsentRemap;
        builder.RotationRemaps[1] = ThreeKingdomsAnimFile.AbsentRemap;
        if (missingRotation)
        {
            builder.TranslationRemaps[1] = ThreeKingdomsAnimFile.StaticRemapBase + 1;
            builder.StaticTranslations.Add(Zero);
        }
        else
        {
            builder.RotationRemaps[1] = ThreeKingdomsAnimFile.StaticRemapBase + 1;
            builder.StaticRotations.Add((0, 0, 0, 32767));
        }

        builder.Frames.Add(new ThreeKingdomsAnimBuilder.Frame());
        builder.Frames.Add(new ThreeKingdomsAnimBuilder.Frame());
        string track = missingRotation ? "rotation" : "translation";
        InvalidDataException exception = Assert.Throws<InvalidDataException>(() =>
            ThreeKingdomsSkeletonImporter.CreateSkeleton("missing", Read(builder.Build())));
        Assert.Contains(SkeletonPath, exception.Message);
        Assert.Contains("bone 1 'spine'", exception.Message);
        Assert.Contains($"has no {track} track", exception.Message);
    }

    [Fact]
    public void AllZeroBindRotationFailsWithPath()
    {
        byte[] bytes = BuildStaticSkeleton(("root", -1, Zero, (0, 0, 0, 0)));

        InvalidDataException exception = Assert.Throws<InvalidDataException>(() =>
            ThreeKingdomsSkeletonImporter.CreateSkeleton("zero", Read(bytes)));
        Assert.Contains(SkeletonPath, exception.Message);
    }

    [Fact]
    public void BindUsesFrameZeroOfAnimatedTrack()
    {
        var builder = ThreeKingdomsAnimBuilder.WithBones(("root", -1));
        builder.TranslationRemaps[0] = 0;
        builder.RotationRemaps[0] = ThreeKingdomsAnimFile.StaticRemapBase;
        builder.StaticRotations.Add((0, 0, 0, 32767));
        builder.AnimatedTranslationCount = 1;
        var first = new ThreeKingdomsAnimBuilder.Frame();
        first.Translations.Add(new Vector3(1, 0, 0));
        var second = new ThreeKingdomsAnimBuilder.Frame();
        second.Translations.Add(new Vector3(5, 5, 5));
        builder.Frames.Add(first);
        builder.Frames.Add(second);

        ImportedBone bone = Assert.Single(ThreeKingdomsSkeletonImporter.CreateSkeleton("animated", Read(builder.Build())).Bones);

        AssertNear(new Vector3(0, -1, 0), bone.BindTranslation);
        AssertNear(Quaternion.Identity, bone.BindRotation);
    }

    [Fact]
    public void BareAndDirectSkeletonPathsResolveAndMissingReturnsNull()
    {
        using var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile(
            "animations/skeletons/male01.anim",
            BuildStaticSkeleton(("root", -1, Zero, (0, 0, 0, 32767))));
        var importer = new ThreeKingdomsModelImporter(null);
        var context = new AssetImportContext(fileSystem, null);

        ImportedSkeleton? bare = importer.ImportSkeleton("male01", context);
        ImportedSkeleton? direct = importer.ImportSkeleton("animations/skeletons/male01.anim", context);

        Assert.NotNull(bare);
        Assert.Equal("male01", bare!.Name);
        Assert.Single(bare.Bones);
        Assert.NotNull(direct);
        Assert.Null(importer.ImportSkeleton("missing", context));
        Assert.Null(importer.ImportSkeleton(string.Empty, context));
        Assert.Equal("animations/skeletons/male01.anim", ThreeKingdomsSkeletonImporter.SkeletonPath("male01"));
    }

    /// <summary>Builds a skeleton clip with static tracks and two identical empty frames.</summary>
    public static byte[] BuildStaticSkeleton(
        params (string Name, int Parent, Vector3 Translation, (short X, short Y, short Z, short W) Rotation)[] bones)
    {
        ThreeKingdomsAnimBuilder builder = ThreeKingdomsAnimBuilder.WithBones(
            bones.Select(bone => (bone.Name, bone.Parent)).ToArray());
        for (int bone = 0; bone < bones.Length; bone++)
        {
            builder.TranslationRemaps[bone] = ThreeKingdomsAnimFile.StaticRemapBase + builder.StaticTranslations.Count;
            builder.StaticTranslations.Add(bones[bone].Translation);
            builder.RotationRemaps[bone] = ThreeKingdomsAnimFile.StaticRemapBase + builder.StaticRotations.Count;
            builder.StaticRotations.Add(bones[bone].Rotation);
        }

        builder.Frames.Add(new ThreeKingdomsAnimBuilder.Frame());
        builder.Frames.Add(new ThreeKingdomsAnimBuilder.Frame());
        return builder.Build();
    }

    private static ThreeKingdomsAnimFile Read(byte[] bytes)
    {
        return ThreeKingdomsAnimFile.Read(new MemoryStream(bytes), SkeletonPath);
    }

    private static void AssertNear(Vector3 expected, Vector3 actual)
    {
        Assert.InRange(Vector3.Distance(expected, actual), 0, Tolerance);
    }

    private static void AssertNear(Quaternion expected, Quaternion actual)
    {
        Assert.InRange(1 - MathF.Abs(Quaternion.Dot(expected, actual)), 0, Tolerance);
    }

    private static void AssertMatrixNear(Matrix4x4 expected, Matrix4x4 actual)
    {
        float[] e = ToArray(expected);
        float[] a = ToArray(actual);
        for (int i = 0; i < e.Length; i++)
        {
            Assert.InRange(MathF.Abs(e[i] - a[i]), 0, Tolerance);
        }
    }

    private static float[] ToArray(Matrix4x4 m)
    {
        return new[]
        {
            m.M11, m.M12, m.M13, m.M14,
            m.M21, m.M22, m.M23, m.M24,
            m.M31, m.M32, m.M33, m.M34,
            m.M41, m.M42, m.M43, m.M44,
        };
    }
}

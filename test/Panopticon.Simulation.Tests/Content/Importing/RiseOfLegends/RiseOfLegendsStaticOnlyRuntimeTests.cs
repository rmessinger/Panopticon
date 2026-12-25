#nullable enable

using System;
using System.Numerics;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.RiseOfLegends;
using Panopticon.Content.Loaders;
using Panopticon.Graphics;
using Panopticon.Graphics.Animation;
using Panopticon.IO;
using Panopticon.Logic.Object;
using Panopticon.Mathematics;
using Xunit;

namespace Panopticon.Tests.Content.Importing.RiseOfLegends;

/// <summary>
/// Runtime guard over the static-only import (headless device): a materialized over-limit model
/// refuses <see cref="ModelAnimation.Bind(Model)"/> and
/// <see cref="ModelInstance.CreateAnimationInstance"/> with
/// <see cref="NotSupportedException"/> naming the model and the static-only reason, before any
/// cache lookup, while the blended control binds and animates. The ImportedModel flag itself is
/// asserted device-free in RiseOfLegendsModelImporterTests; the Model guard needs a materialized
/// Model, which needs the device.
/// </summary>
[Collection("GraphicsTests")]
public sealed class RiseOfLegendsStaticOnlyRuntimeTests
{
    private const string OverLimitModelPath = "synthetic/static_only.bh3-legends";
    private const string ControlModelPath = "synthetic/blended.bh3-legends";

    [Fact]
    public void StaticOnlyModel_RefusesBindAndAnimationInstance_WhileTheBlendedControlBinds()
    {
        if (!GraphicsDeviceUtility.CanCreateHeadlessDevice())
        {
            // Models materialize GPU resources; skip silently on hosts without a headless
            // backend, the same convention the W3D parity tests use.
            return;
        }

        var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile(OverLimitModelPath, OverLimitChainModel());
        fileSystem.AddFile(ControlModelPath, BlendedControlModel());
        using var graphics = new TestGraphicsContext(fileSystem);

        var imported = new RiseOfLegendsModelImporter().ImportModel(OverLimitModelPath, new AssetImportContext(fileSystem, null));
        Assert.NotNull(imported);
        Assert.Equal(RiseOfLegendsModelImporter.SkinInfluencesStaticOnlyReason, imported!.AnimationUnsupportedReason);
        var overModel = ImportedModelMaterializer.MaterializeModel(imported, graphics.Context);
        Assert.Equal(RiseOfLegendsModelImporter.SkinInfluencesStaticOnlyReason, overModel.AnimationUnsupportedReason);

        var controlImported = new RiseOfLegendsModelImporter().ImportModel(ControlModelPath, new AssetImportContext(fileSystem, null));
        Assert.NotNull(controlImported);
        Assert.Null(controlImported!.AnimationUnsupportedReason);
        var controlModel = ImportedModelMaterializer.MaterializeModel(controlImported, graphics.Context);
        Assert.Null(controlModel.AnimationUnsupportedReason);

        var animation = ImportedAnimationMaterializer.Materialize(HandBuiltClip());

        // Bind refuses before the cache: the exception names the model and the reason.
        var refused = Assert.Throws<NotSupportedException>(() => animation.Bind(overModel));
        Assert.Contains(OverLimitModelPath, refused.Message, StringComparison.Ordinal);
        Assert.Contains(RiseOfLegendsModelImporter.SkinInfluencesStaticOnlyReason, refused.Message, StringComparison.Ordinal);

        // The instance path goes through the same guard.
        using var overInstance = overModel.CreateInstance(graphics.Context);
        Assert.Throws<NotSupportedException>(() => overInstance.CreateAnimationInstance(
            animation,
            AnimationMode.Once,
            AnimationFlags.StartFrameFirst,
            gameObject: null!,
            random: new ConstantRandom()));

        // The blended control binds and starts.
        var bound = animation.Bind(controlModel);
        Assert.NotNull(bound);
        using var controlInstance = controlModel.CreateInstance(graphics.Context);
        var controlAnimation = controlInstance.CreateAnimationInstance(
            animation,
            AnimationMode.Once,
            AnimationFlags.StartFrameFirst,
            gameObject: null!,
            random: new ConstantRandom());
        Assert.NotNull(controlAnimation);
        controlAnimation.Play();
    }

    /// <summary>A one-key quaternion clip on bone 0, enough for binding and instance creation.</summary>
    private static ImportedAnimation HandBuiltClip()
        => new(
            "probe",
            TimeSpan.FromSeconds(1),
            [
                new ImportedAnimationChannel(
                    0,
                    ImportedAnimationChannelType.Quaternion,
                    [ImportedKeyframe.FromQuaternion(TimeSpan.Zero, Quaternion.Identity)]),
            ]);

    /// <summary>
    /// A five-bone chain whose five skin entries are each owned by one bone and all reference
    /// render vertex 0 with positive weights: over the four-bone blend limit.
    /// </summary>
    private static byte[] OverLimitChainModel()
    {
        var node = SyntheticBh3LegendsBuilder.BoneNode(SyntheticBh3LegendsBuilder.BoneRecord("b4", 4, 1, SyntheticIdentity(), new Vector3(0f, 0f, 1f), 1f, 0));
        for (var i = 3; i >= 0; i--)
        {
            node = SyntheticBh3LegendsBuilder.BoneNode(SyntheticBh3LegendsBuilder.BoneRecord($"b{i}", i, 1, SyntheticIdentity(), new Vector3(0f, 0f, 1f), 1f, 0), node);
        }

        return SyntheticBh3LegendsBuilder.Model(
            SyntheticBh3LegendsBuilder.MeshChunk(
                SyntheticBh3LegendsBuilder.PositionsChunk([new Vector3(0.5f, 0f, 0f), new Vector3(1.5f, 0f, 0f), new Vector3(2.5f, 0f, 0f), new Vector3(3.5f, 0f, 0f), new Vector3(4.5f, 0f, 0f)]),
                SyntheticBh3LegendsBuilder.NormalsChunk([new Vector3(0f, 0f, 1f), new Vector3(0f, 0f, 1f), new Vector3(0f, 0f, 1f), new Vector3(0f, 0f, 1f), new Vector3(0f, 0f, 1f)]),
                SyntheticBh3LegendsBuilder.UvChunk([new Vector2(0f, 0f)]),
                SyntheticBh3LegendsBuilder.IndexChunk(0, 0, 0),
                SyntheticBh3LegendsBuilder.SkinReferenceChunk([0, 0, 0, 0, 0]),
                SyntheticBh3LegendsBuilder.SkinWeightChunk([0.2f, 0.2f, 0.2f, 0.2f, 0.2f])),
            node);
    }

    /// <summary>
    /// A two-bone control under the limit: render vertex 0 blends two bones (0.75 and 0.25) and
    /// render vertex 1 is rigid on bone 0.
    /// </summary>
    private static byte[] BlendedControlModel()
    {
        var node = SyntheticBh3LegendsBuilder.BoneNode(SyntheticBh3LegendsBuilder.BoneRecord(
            "arm",
            2,
            1,
            SyntheticIdentity(),
            new Vector3(0f, 0f, 1f),
            1f,
            0));
        node = SyntheticBh3LegendsBuilder.BoneNode(SyntheticBh3LegendsBuilder.BoneRecord("root", 0, 2, SyntheticIdentity(), new Vector3(0f, 0f, 1f), 1f, 0), node);
        return SyntheticBh3LegendsBuilder.Model(
            SyntheticBh3LegendsBuilder.MeshChunk(
                SyntheticBh3LegendsBuilder.PositionsChunk([new Vector3(0.5f, 0f, 0f), new Vector3(1.5f, 0f, 0f), new Vector3(2.5f, 0f, 0f)]),
                SyntheticBh3LegendsBuilder.NormalsChunk([new Vector3(0f, 0f, 1f), new Vector3(0f, 0f, 1f), new Vector3(0f, 0f, 1f)]),
                SyntheticBh3LegendsBuilder.UvChunk([new Vector2(0f, 0f), new Vector2(1f, 0f)]),
                SyntheticBh3LegendsBuilder.IndexChunk(0, 1, 0),
                SyntheticBh3LegendsBuilder.SkinReferenceChunk([0, 0, 1]),
                SyntheticBh3LegendsBuilder.SkinWeightChunk([0.75f, 0.25f, 1f])),
            node);
    }

    private static Quaternion SyntheticIdentity() => new(0f, 0f, 0f, 1f);

    private sealed class ConstantRandom : IRandom
    {
        public uint Seed => 0;

        public void Initialize(uint seed)
        {
        }

        public int Next(int lo, int hi) => lo;

        public float NextSingle(float lo, float hi) => lo;
    }
}

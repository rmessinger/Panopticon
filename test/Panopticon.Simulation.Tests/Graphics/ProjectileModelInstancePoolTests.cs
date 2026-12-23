using System;
using System.Numerics;
using Panopticon.Content.Importing;
using Panopticon.Content.Loaders;
using Panopticon.Graphics;
using Panopticon.Graphics.Shaders;
using Panopticon.Logic.Object;
using Panopticon.Mathematics;
using Panopticon.Tests.Content.Importing;
using Panopticon.Utilities;
using Xunit;

namespace Panopticon.Tests.Graphics;

public sealed class ProjectileModelInstancePoolTests
{
    [Fact]
    public void RepeatedActivationDeactivation_ConstructsOnlyPeakInFlight()
    {
        if (!GraphicsDeviceUtility.CanCreateHeadlessDevice())
        {
            return;
        }

        using var graphics = new TestGraphicsContext();
        var model = CreateModel();
        using var pool = new ProjectileModelInstancePool();
        var before = ModelInstance.ConstructionCount;
        var initial = new ModelInstance[8];
        for (var i = 0; i < initial.Length; i++)
        {
            initial[i] = pool.Acquire(model, graphics.Context);
        }

        foreach (var instance in initial)
        {
            pool.TryRelease(instance);
        }

        for (var i = 0; i < 992; i++)
        {
            var instance = pool.Acquire(model, graphics.Context);
            pool.TryRelease(instance);
        }

        Assert.Equal(8, ModelInstance.ConstructionCount - before);
        Assert.Equal(8, pool.PeakOutstanding);
        Assert.Equal(992, pool.ReusedCount);

        var directBefore = ModelInstance.ConstructionCount;
        for (var i = 0; i < 1000; i++)
        {
            model.CreateInstance(graphics.Context).Dispose();
        }

        Assert.Equal(1000, ModelInstance.ConstructionCount - directBefore);
    }

    [Fact]
    public void ReacquiredInstance_IsResetToFreshState()
    {
        if (!GraphicsDeviceUtility.CanCreateHeadlessDevice())
        {
            return;
        }

        using var graphics = new TestGraphicsContext();
        var model = CreateModel();
        using var pool = new ProjectileModelInstancePool();
        var instance = pool.Acquire(model, graphics.Context);
        instance.ModelBoneInstances[0].AnimatedOffset.Translation = new Vector3(5, 6, 7);
        instance.ModelBoneInstances[0].Visible = false;
        instance.BoneVisibilities[0] = false;
        instance.BoneFrameVisibilities[0] = false;
        instance.HouseColor = new ColorRgba(1, 2, 3, 4);
        instance.RenderItemConstantsBufferPS.Value.Opacity = 0.25f;
        instance.RenderItemConstantsBufferPS.Value.TintColor = new Vector3(0.2f);
        instance.SetWorldMatrix(Matrix4x4.CreateTranslation(9, 8, 7));
        pool.TryRelease(instance);

        var reused = pool.Acquire(model, graphics.Context);
        using var fresh = model.CreateInstance(graphics.Context);
        Assert.Same(instance, reused);
        Assert.Equal(fresh.ModelBoneInstances[0].Matrix, reused.ModelBoneInstances[0].Matrix);
        Assert.True(reused.ModelBoneInstances[0].Visible);
        Assert.True(reused.BoneVisibilities[0]);
        Assert.True(reused.BoneFrameVisibilities[0]);
        Assert.Equal(default, reused.HouseColor);
        Assert.Equal(fresh.RenderItemConstantsBufferPS.Value, reused.RenderItemConstantsBufferPS.Value);
        Assert.Equal(Matrix4x4.Identity, reused.GetWorldMatrix());
        Assert.Equal(fresh.AbsoluteBoneTransforms, reused.AbsoluteBoneTransforms);
        pool.TryRelease(reused);
    }

    [Fact]
    public void OwnerDispose_DisposesRetainedInstances_AndLateReleaseDisposesLease()
    {
        if (!GraphicsDeviceUtility.CanCreateHeadlessDevice())
        {
            return;
        }

        using var graphics = new TestGraphicsContext();
        var model = CreateModel();
        var pool = new ProjectileModelInstancePool();
        var retained = pool.Acquire(model, graphics.Context);
        pool.TryRelease(retained);
        pool.Dispose();
        Assert.True(retained.IsDisposedForReuseTests);
        Assert.Equal(0, pool.TotalRetained);

        var latePool = new ProjectileModelInstancePool();
        var outstanding = latePool.Acquire(model, graphics.Context);
        latePool.Dispose();
        Assert.False(outstanding.IsDisposedForReuseTests);
        Assert.False(latePool.TryRelease(outstanding));
        Assert.True(outstanding.IsDisposedForReuseTests);
    }

    [Fact]
    public void Capacity_IsBoundedPerModel()
    {
        if (!GraphicsDeviceUtility.CanCreateHeadlessDevice())
        {
            return;
        }

        using var graphics = new TestGraphicsContext();
        var model = CreateModel();
        var otherModel = CreateModel();
        using var pool = new ProjectileModelInstancePool();
        for (var cycle = 0; cycle < 2; cycle++)
        {
            var instances = new ModelInstance[ProjectileModelInstancePool.MaxRetainedPerModel + 3];
            for (var i = 0; i < instances.Length; i++)
            {
                instances[i] = pool.Acquire(model, graphics.Context);
            }

            foreach (var instance in instances)
            {
                pool.TryRelease(instance);
            }

            Assert.Equal(ProjectileModelInstancePool.MaxRetainedPerModel, pool.TotalRetained);
            Assert.All(instances[^3..], instance => Assert.True(instance.IsDisposedForReuseTests));
        }

        var otherInstances = new ModelInstance[ProjectileModelInstancePool.MaxRetainedPerModel + 1];
        for (var i = 0; i < otherInstances.Length; i++)
        {
            otherInstances[i] = pool.Acquire(otherModel, graphics.Context);
        }

        foreach (var instance in otherInstances)
        {
            pool.TryRelease(instance);
        }

        Assert.Equal(ProjectileModelInstancePool.MaxRetainedPerModel * 2, pool.TotalRetained);
        Assert.True(otherInstances[^1].IsDisposedForReuseTests);
    }

    [Fact]
    public void InstanceIsNeverLeasedTwice_AndDoubleReleaseIsRejected()
    {
        if (!GraphicsDeviceUtility.CanCreateHeadlessDevice())
        {
            return;
        }

        using var graphics = new TestGraphicsContext();
        var model = CreateModel();
        using var pool = new ProjectileModelInstancePool();
        var first = pool.Acquire(model, graphics.Context);
        var second = pool.Acquire(model, graphics.Context);
        Assert.NotSame(first, second);
        pool.TryRelease(first);
        Assert.Throws<InvalidOperationException>(() => pool.TryRelease(first));
        pool.TryRelease(second);
    }

    [Fact]
    public void DisposeThenDrawableStyleRelease_DisposesWithoutThrowing()
    {
        if (!GraphicsDeviceUtility.CanCreateHeadlessDevice())
        {
            return;
        }

        using var graphics = new TestGraphicsContext();
        var pool = new ProjectileModelInstancePool();
        var instance = pool.Acquire(CreateModel(), graphics.Context);
        pool.Dispose();
        var exception = Record.Exception(() => pool.TryRelease(instance));
        Assert.Null(exception);
        Assert.True(instance.IsDisposedForReuseTests);
    }

    [Fact]
    public void Clear_DisposesRetainedInstances()
    {
        if (!GraphicsDeviceUtility.CanCreateHeadlessDevice())
        {
            return;
        }

        using var graphics = new TestGraphicsContext();
        using var pool = new ProjectileModelInstancePool();
        var instance = pool.Acquire(CreateModel(), graphics.Context);
        pool.TryRelease(instance);
        pool.Clear();
        Assert.True(instance.IsDisposedForReuseTests);
        Assert.Equal(0, pool.TotalRetained);
    }

    [Fact]
    public void MeshInstanceReuse_ResetsUvAndMorphDefaults()
    {
        if (!GraphicsDeviceUtility.CanCreateHeadlessDevice())
        {
            return;
        }

        using var graphics = new TestGraphicsContext();
        var model = ImportedModelMaterializer.MaterializeModel(CreateImportedMorphModel(), graphics.Context);
        using var pool = new ProjectileModelInstancePool();
        var instance = pool.Acquire(model, graphics.Context);
        var mesh = instance.MeshInstances[0];
        mesh.SetUvOffset(new Vector2(0.4f, 0.7f), suppressBakedTextureScroll: true);
        mesh.SetMorphWeights(new float[] { 0.8f });
        var fresh = model.CreateInstance(graphics.Context);
        var expectedVertices = (MeshShaderResources.MeshVertex.Basic[])fresh.MeshInstances[0].MorphedVertices.Clone();
        pool.TryRelease(instance);

        var reused = pool.Acquire(model, graphics.Context);
        Assert.Same(instance, reused);
        Assert.Equal(new Vector4(0, 0, 1, 0), reused.MeshInstances[0].RenderItemConstantsBufferVS.Value.UVOffset);
        Assert.Equal(new[] { 0f }, reused.MeshInstances[0].MorphWeights);
        Assert.Equal(expectedVertices, reused.MeshInstances[0].MorphedVertices);
        pool.TryRelease(reused);
        fresh.Dispose();
    }

    private static Model CreateModel()
    {
        var hierarchy = new ModelBoneHierarchy(
            new ImportedSkeleton(
                "TestSkeleton",
                new[] { new ImportedBone("Root", -1, Vector3.Zero, Quaternion.Identity) }));
        return new Model("TestModel", hierarchy, []);
    }

    private static ImportedModel CreateImportedMorphModel()
    {
        var skeleton = new ImportedSkeleton(
            "TestSkeleton",
            new[] { new ImportedBone("Root", -1, Vector3.Zero, Quaternion.Identity) });
        var material = new ImportedMaterial(
            ImportedMaterial.FixedFunctionFamily,
            ImportedCullMode.Back,
            depthWriteEnabled: true,
            depthComparison: ImportedDepthComparison.LessEqual,
            blendEnabled: false,
            sourceBlendFactor: ImportedBlendFactor.One,
            destinationColorBlendFactor: ImportedBlendFactor.Zero,
            destinationAlphaBlendFactor: ImportedBlendFactor.Zero,
            fixedFunctionShading: new ImportedFixedFunctionShading(
                ImportedDiffuseLightingType.Modulate, false, false,
                ImportedSecondaryTextureBlend.Disable, ImportedSecondaryTextureBlend.Disable,
                false, Vector3.One, Vector3.One, Vector3.Zero, Vector3.Zero, 0, 1, 0,
                CreateDefaultTextureMapping(), CreateDefaultTextureMapping()),
            properties: Array.Empty<ImportedMaterialProperty>());
        var morphSet = new ImportedMorphTargetSet(
            "TestModel.Mesh",
            new[] { "Target" },
            new[] { 0f },
            new[] { new ImportedMorphWeightRange(0, 1) },
            new[] { new ImportedMorphTarget(new[] { Vector3.UnitZ, Vector3.UnitZ, Vector3.UnitZ }) });
        var mesh = new ImportedMesh(
            new[]
            {
                new ImportedVertex(Vector3.Zero, Vector3.UnitZ),
                new ImportedVertex(Vector3.UnitX, Vector3.UnitZ),
                new ImportedVertex(Vector3.UnitY, Vector3.UnitZ)
            },
            new ushort[] { 0, 1, 2 },
            new AxisAlignedBoundingBox(-Vector3.One, Vector3.One),
            new BoundingSphere(Vector3.Zero, 1),
            hidden: false,
            cameraOriented: false,
            hasHouseColor: false,
            isSkinned: false,
            materials: new[] { material },
            meshParts: new[]
            {
                new ImportedMeshPart(
                    new[] { Vector2.Zero, Vector2.UnitX, Vector2.UnitY }, null,
                    startIndex: 0, indexCount: 3, blendEnabled: false, materialIndex: 0)
            },
            primitiveId: "TestModel.Mesh",
            morphTargetSets: new[] { morphSet });

        return new ImportedModel(
            "TestModel",
            skeleton,
            new[] { new ImportedSubObject("TestModel.Mesh", "Mesh", 0, mesh) },
            ImportedSkeletonOrigin.Embedded,
            new[] { ImportedFeatureGates.MorphTargets });
    }

    private static ImportedTextureMapping CreateDefaultTextureMapping()
        => new(
            ImportedTextureMappingType.Uv, Vector2.Zero, Vector2.One, Vector2.Zero,
            Vector2.One, Vector2.One, Vector2.Zero, Vector2.One,
            speed: 0.1f, fps: 1f, log2Width: 1, stepsPerSecond: 0f);
}

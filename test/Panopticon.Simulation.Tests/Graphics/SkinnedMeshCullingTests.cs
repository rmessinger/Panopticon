using System;
using System.Numerics;
using Panopticon.Content.Importing;
using Panopticon.Content.Loaders;
using Panopticon.Graphics;
using Panopticon.Graphics.Cameras;
using Panopticon.Graphics.Rendering;
using Panopticon.Graphics.Shaders;
using Panopticon.Mathematics;
using Panopticon.Tests.Content.Importing;
using Veldrid;
using Xunit;

namespace Panopticon.Tests.Graphics;

/// <summary>
/// Skinned meshes are culled by the box of the pose they draw, not by their bind box. The triangle used here has its
/// bind box at [-1, 1] on every axis, with the bone at the origin.
/// </summary>
[Collection("GraphicsTests")]
public sealed class SkinnedMeshCullingTests
{
    private static readonly AxisAlignedBoundingBox BindBox = new(new Vector3(-1f), new Vector3(1f));

    private static readonly Vector3 FarAway = new(100f, 0f, 0f);

    private static readonly Vector3[] TriangleCorners =
    {
        new(-1f, -1f, -1f),
        new(1f, -1f, -1f),
        new(0f, 1f, 1f),
    };

    private static readonly TimeInterval NoTime = new(TimeSpan.Zero, TimeSpan.Zero);

    [GraphicsFact]
    public void PosedMeshOutsideItsBindBox_StaysVisibleWhenTheCameraSeesOnlyThePose()
    {
        using var context = new TestGraphicsContext();
        using var instance = CreateInstance(context, CreateTriangle());
        instance.ModelBoneInstances[0].AnimatedOffset.Translation = FarAway;
        instance.Update(NoTime);

        var camera = LookingAt(FarAway + new Vector3(0f, -10f, 0f), FarAway);
        var renderList = BuildList(instance, camera);

        Assert.Equal(1, renderList.Opaque.RenderItems.Length);
        Assert.Equal(1, VisibleCount(renderList.Opaque.RenderItems, camera.BoundingFrustum));
    }

    [GraphicsFact]
    public void PosedMeshMovedOutOfView_IsCulled_WhileTheBindBoxIsInView()
    {
        using var context = new TestGraphicsContext();
        using var instance = CreateInstance(context, CreateTriangle());
        instance.Update(NoTime);

        var camera = LookingAt(new Vector3(0f, -10f, 0f), Vector3.Zero);
        Assert.Equal(1, VisibleCount(BuildList(instance, camera).Opaque.RenderItems, camera.BoundingFrustum));

        instance.ModelBoneInstances[0].AnimatedOffset.Translation = FarAway;
        instance.Update(NoTime);

        var renderList = BuildList(instance, camera);
        Assert.Equal(1, renderList.Opaque.RenderItems.Length);
        Assert.Equal(0, VisibleCount(renderList.Opaque.RenderItems, camera.BoundingFrustum));
    }

    [GraphicsFact]
    public void ShadowItem_HasTheSameBoxAsTheOpaqueItem()
    {
        using var context = new TestGraphicsContext();
        using var instance = CreateInstance(context, CreateTriangle());
        instance.ModelBoneInstances[0].AnimatedOffset.Translation = FarAway;
        instance.Update(NoTime);

        var renderList = BuildList(instance, LookingAt(FarAway + new Vector3(0f, -10f, 0f), FarAway), castsShadow: true);

        Assert.Equal(1, renderList.Shadow.RenderItems.Length);
        var opaque = renderList.Opaque.RenderItems[0].BoundingBox;
        var shadow = renderList.Shadow.RenderItems[0].BoundingBox;
        Assert.Equal(opaque.Min, shadow.Min);
        Assert.Equal(opaque.Max, shadow.Max);
        Assert.True(Vector3.Distance(opaque.Min, FarAway - Vector3.One) < 1.01f, $"box {opaque} is not at the pose");
    }

    [GraphicsFact]
    public void CascadeFrustum_KeepsShadowCasterThatTheCameraFrustumCulls()
    {
        using var context = new TestGraphicsContext();
        using var instance = CreateInstance(context, CreateTriangle());
        instance.ModelBoneInstances[0].AnimatedOffset.Translation = FarAway;
        instance.Update(NoTime);

        // The camera sees the bind location at the origin. The cascade sees the posed location.
        var camera = LookingAt(new Vector3(0f, -10f, 0f), Vector3.Zero);
        var cascade = LookingAt(FarAway + new Vector3(0f, -10f, 0f), FarAway);
        var renderList = BuildList(instance, camera, castsShadow: true);

        Assert.Equal(1, VisibleCount(renderList.Shadow.RenderItems, cascade.BoundingFrustum));
        Assert.Equal(0, VisibleCount(renderList.Opaque.RenderItems, camera.BoundingFrustum));
    }

    [GraphicsFact]
    public void ClippingPlane_KeepsAndDropsTheItemByItsPosedPosition()
    {
        using var context = new TestGraphicsContext();
        using var instance = CreateInstance(context, CreateTriangle());

        // Front of this plane is x >= 50. The bind box sits at x = 0 (back); the pose at x = 100 (front).
        var plane = new Plane(Vector3.UnitX, -50f);
        var camera = LookingAt(new Vector3(0f, -10f, 0f), Vector3.Zero);

        instance.Update(NoTime);
        var atBind = BuildList(instance, camera);
        Assert.Equal(1, VisibleCount(atBind.Opaque.RenderItems, camera.BoundingFrustum));
        Assert.Equal(0, VisibleCount(atBind.Opaque.RenderItems, camera.BoundingFrustum, plane));

        instance.ModelBoneInstances[0].AnimatedOffset.Translation = FarAway;
        instance.Update(NoTime);
        var cascade = LookingAt(FarAway + new Vector3(0f, -10f, 0f), FarAway);
        var atPose = BuildList(instance, cascade);
        Assert.Equal(1, VisibleCount(atPose.Opaque.RenderItems, cascade.BoundingFrustum, plane));
    }

    [GraphicsFact]
    public void RigidItem_BoxIsTheTransformedBindBoxExactly()
    {
        using var context = new TestGraphicsContext();
        using var instance = CreateInstance(context, CreateTriangle(skinned: false));
        instance.SetWorldMatrix(Matrix4x4.CreateTranslation(10f, 0f, 5f));
        instance.Update(NoTime);

        foreach (var visualScale in new[] { 1f, 2f })
        {
            var renderList = BuildList(instance, LookingAt(new Vector3(10f, -20f, 5f), new Vector3(10f, 0f, 5f)), visualScale: visualScale);
            var item = renderList.Opaque.RenderItems[0];

            var expected = AxisAlignedBoundingBox.Transform(BindBox, item.World);
            Assert.Equal(expected.Min, item.BoundingBox.Min);
            Assert.Equal(expected.Max, item.BoundingBox.Max);
        }
    }

    [GraphicsFact]
    public void MorphedSkinnedVertices_AreInsideTheItemBox_AndTheBoxShrinksBackOnReset()
    {
        using var context = new TestGraphicsContext();
        using var instance = CreateInstance(context, CreateTriangle(morph: true), withMorphGate: true);
        instance.Update(NoTime);
        var meshInstance = instance.MeshInstances[0];
        var camera = LookingAt(new Vector3(0f, -30f, 0f), new Vector3(2f, 0f, 0f));

        var bindItem = BuildList(instance, camera).Opaque.RenderItems[0];
        var bindMin = bindItem.BoundingBox.Min;
        var bindMax = bindItem.BoundingBox.Max;

        meshInstance.SetMorphWeights(new float[] { 1f });
        var morphed = BuildList(instance, camera).Opaque.RenderItems[0];
        Assert.True(morphed.BoundingBox.Max.X >= 4f - 1e-3f, $"morphed box {morphed.BoundingBox} does not reach x = 4");
        foreach (var vertex in meshInstance.MorphedVertices)
        {
            var drawn = Vector3.Transform(vertex.Position0, morphed.World);
            AssertInside(morphed.BoundingBox, drawn, "morphed vertex");
        }

        meshInstance.ResetMorphWeightsToDefault();
        var reset = BuildList(instance, camera).Opaque.RenderItems[0];
        Assert.True(Vector3.Distance(bindMin, reset.BoundingBox.Min) < 1e-3f, $"min {reset.BoundingBox.Min} != {bindMin}");
        Assert.True(Vector3.Distance(bindMax, reset.BoundingBox.Max) < 1e-3f, $"max {reset.BoundingBox.Max} != {bindMax}");
    }

    [GraphicsFact]
    public void BeforeFirstUpdate_ItemIsUnbounded()
    {
        using var context = new TestGraphicsContext();
        using var instance = CreateInstance(context, CreateTriangle());

        var item = BuildList(instance, LookingAt(new Vector3(0f, -10f, 0f), Vector3.Zero)).Opaque.RenderItems[0];

        Assert.Equal(SkinnedMeshBounds.Unbounded.Min, item.BoundingBox.Min);
        Assert.Equal(SkinnedMeshBounds.Unbounded.Max, item.BoundingBox.Max);
    }

    [GraphicsFact]
    public void BoneBeyondTheSkeleton_IsRejectedByMaterialization()
    {
        // The materializer refuses a vertex that names a bone outside the skeleton, so no instance can reach the
        // skinning bounds with an out-of-range bone. The out-of-range Unbounded path is covered in SkinnedMeshBoundsTests.
        using var context = new TestGraphicsContext();
        var exception = Assert.ThrowsAny<ArgumentException>(() => CreateInstance(context, CreateTriangle(boneIndex: 2)));
        Assert.Contains("outside the skeleton", exception.Message, StringComparison.Ordinal);
    }

    [GraphicsFact]
    public void NaNPose_ItemIsUnbounded()
    {
        using var context = new TestGraphicsContext();
        using var instance = CreateInstance(context, CreateTriangle());
        instance.ModelBoneInstances[0].AnimatedOffset.Translation = new Vector3(float.NaN, 0f, 0f);
        instance.Update(NoTime);

        var item = BuildList(instance, LookingAt(new Vector3(0f, -10f, 0f), Vector3.Zero)).Opaque.RenderItems[0];

        Assert.Equal(SkinnedMeshBounds.Unbounded.Min, item.BoundingBox.Min);
        Assert.Equal(SkinnedMeshBounds.Unbounded.Max, item.BoundingBox.Max);
    }

    [GraphicsFact]
    public void CameraOrientedSkinnedItem_BoxContainsVerticesThroughTheItemWorld()
    {
        using var context = new TestGraphicsContext();
        using var instance = CreateInstance(context, CreateTriangle(cameraOriented: true));
        instance.ModelBoneInstances[0].AnimatedOffset.Translation = new Vector3(3f, 0f, 0f);
        instance.Update(NoTime);

        var item = BuildList(instance, LookingAt(new Vector3(20f, -30f, 8f), Vector3.Zero)).Opaque.RenderItems[0];

        var skin = instance.SkinningMatrices[0];
        foreach (var local in TriangleCorners)
        {
            var drawn = Vector3.Transform(local, skin);
            AssertInside(item.BoundingBox, Vector3.Transform(drawn, item.World), "camera-oriented vertex");
        }
    }

    [GraphicsFact]
    public void SecondPoseUpdate_ChangesTheBox()
    {
        using var context = new TestGraphicsContext();
        using var instance = CreateInstance(context, CreateTriangle());
        var camera = LookingAt(new Vector3(0f, -30f, 0f), new Vector3(5f, 0f, 0f));

        instance.Update(NoTime);
        var first = BuildList(instance, camera).Opaque.RenderItems[0].BoundingBox;

        instance.ModelBoneInstances[0].AnimatedOffset.Translation = new Vector3(10f, 0f, 0f);
        instance.Update(NoTime);
        var second = BuildList(instance, camera).Opaque.RenderItems[0].BoundingBox;

        Assert.NotEqual(first.Min, second.Min);
        Assert.True(Vector3.Distance(second.Min, first.Min + new Vector3(10f, 0f, 0f)) < 1e-3f, $"{second} is not shifted by 10 from {first}");
    }

    [GraphicsFact]
    public void CachedPosedQuery_AllocatesNothing()
    {
        using var context = new TestGraphicsContext();
        using var instance = CreateInstance(context, CreateTriangle());
        instance.ModelBoneInstances[0].AnimatedOffset.Translation = FarAway;
        instance.Update(NoTime);
        var meshInstance = instance.MeshInstances[0];

        // Measured in windows until one is clean (see SkinnedMeshBoundsTests.Queries_AllocateNothing).
        var sink = 0f;
        long allocated = long.MaxValue;
        for (var window = 0; window < 20 && allocated != 0; window++)
        {
            var before = GC.GetAllocatedBytesForCurrentThread();
            for (var i = 0; i < 1000; i++)
            {
                meshInstance.TryGetPosedModelBounds(out var box);
                sink += box.Max.X;
            }

            allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        }

        Assert.True(meshInstance.TryGetPosedModelBounds(out _));
        Assert.Equal(0, allocated);
        Assert.True(float.IsFinite(sink));
    }

    private static Camera LookingAt(Vector3 eye, Vector3 target)
    {
        var camera = new Camera(() => new Viewport(0, 0, 1024, 768, 0, 1));
        camera.SetLookAt(eye, target, Vector3.UnitZ);
        return camera;
    }

    private static RenderList BuildList(ModelInstance instance, Camera camera, bool castsShadow = false, float visualScale = 1f)
    {
        var renderList = new RenderList();
        instance.BuildRenderList(
            renderList,
            camera,
            castsShadow,
            new MeshShaderResources.RenderItemConstantsPS { Opacity = 1f },
            visualScale: visualScale);
        renderList.Opaque.RenderItems.SortAll();
        renderList.Shadow.RenderItems.SortAll();
        return renderList;
    }

    private static int VisibleCount(RenderItemCollection items, BoundingFrustum frustum, Plane? clippingPlane = null)
    {
        items.FilterVisible(frustum, clippingPlane, null, -1);
        return items.CulledItemIndices.Count;
    }

    private static void AssertInside(AxisAlignedBoundingBox box, Vector3 point, string context)
    {
        const float tolerance = 1e-4f;
        Assert.True(
            point.X >= box.Min.X - tolerance && point.X <= box.Max.X + tolerance &&
            point.Y >= box.Min.Y - tolerance && point.Y <= box.Max.Y + tolerance &&
            point.Z >= box.Min.Z - tolerance && point.Z <= box.Max.Z + tolerance,
            $"{context} {point} outside [{box.Min}, {box.Max}]");
    }

    private static ModelInstance CreateInstance(TestGraphicsContext context, ImportedMesh mesh, bool withMorphGate = false)
    {
        var model = new ImportedModel(
            "PosedModel",
            new ImportedSkeleton(
                "Skeleton",
                new[] { new ImportedBone("Root", -1, Vector3.Zero, Quaternion.Identity) }),
            new[]
            {
                new ImportedSubObject("PosedModel.Mesh", "Mesh", parentBoneIndex: 0, renderObject: mesh),
            },
            ImportedSkeletonOrigin.Embedded,
            withMorphGate ? new[] { ImportedFeatureGates.MorphTargets } : null);

        var instance = new ModelInstance(ImportedModelMaterializer.MaterializeModel(model, context.Context), context.Context);

        // A new instance has a zero world matrix; the tests place the model at identity unless they say otherwise.
        instance.SetWorldMatrix(Matrix4x4.Identity);
        return instance;
    }

    private static ImportedMesh CreateTriangle(
        bool skinned = true,
        uint boneIndex = 0,
        bool cameraOriented = false,
        bool morph = false)
    {
        var vertices = new[]
        {
            skinned
                ? new ImportedVertex(new Vector3(-1f, -1f, -1f), Vector3.UnitZ, boneIndex0: boneIndex, boneWeight0: 1f)
                : new ImportedVertex(new Vector3(-1f, -1f, -1f), Vector3.UnitZ),
            skinned
                ? new ImportedVertex(new Vector3(1f, -1f, -1f), Vector3.UnitZ, boneIndex0: boneIndex, boneWeight0: 1f)
                : new ImportedVertex(new Vector3(1f, -1f, -1f), Vector3.UnitZ),
            skinned
                ? new ImportedVertex(new Vector3(0f, 1f, 1f), Vector3.UnitZ, boneIndex0: boneIndex, boneWeight0: 1f)
                : new ImportedVertex(new Vector3(0f, 1f, 1f), Vector3.UnitZ),
        };

        return new ImportedMesh(
            vertices,
            new ushort[] { 0, 1, 2 },
            BindBox,
            new BoundingSphere(Vector3.Zero, MathF.Sqrt(3f)),
            hidden: false,
            cameraOriented: cameraOriented,
            hasHouseColor: false,
            isSkinned: skinned,
            materials: new[] { CreateMaterial() },
            meshParts: new[]
            {
                new ImportedMeshPart(
                    new Vector2[] { new(0, 0), new(1, 0), new(0, 1) },
                    null,
                    startIndex: 0,
                    indexCount: 3,
                    blendEnabled: false,
                    materialIndex: 0),
            },
            primitiveId: morph ? "PosedModel.Mesh" : null,
            morphTargetSets: morph ? new[] { CreateMorphSet() } : null);
    }

    private static ImportedMorphTargetSet CreateMorphSet()
    {
        return new ImportedMorphTargetSet(
            "PosedModel.Mesh",
            new[] { "Shift" },
            new[] { 0f },
            new[] { new ImportedMorphWeightRange(0f, 1f) },
            new[]
            {
                new ImportedMorphTarget(new[]
                {
                    new Vector3(4f, 0f, 0f),
                    new Vector3(4f, 0f, 0f),
                    new Vector3(4f, 0f, 0f),
                }),
            });
    }

    private static ImportedMaterial CreateMaterial()
    {
        return new ImportedMaterial(
            ImportedMaterial.FixedFunctionFamily,
            ImportedCullMode.Back,
            depthWriteEnabled: true,
            depthComparison: ImportedDepthComparison.LessEqual,
            blendEnabled: false,
            sourceBlendFactor: ImportedBlendFactor.One,
            destinationColorBlendFactor: ImportedBlendFactor.Zero,
            destinationAlphaBlendFactor: ImportedBlendFactor.Zero,
            fixedFunctionShading: new ImportedFixedFunctionShading(
                ImportedDiffuseLightingType.Modulate,
                specularEnabled: false,
                texturingEnabled: false,
                secondaryTextureColorBlend: ImportedSecondaryTextureBlend.Disable,
                secondaryTextureAlphaBlend: ImportedSecondaryTextureBlend.Disable,
                alphaTest: false,
                ambient: Vector3.One,
                diffuse: Vector3.One,
                specular: Vector3.Zero,
                emissive: Vector3.Zero,
                shininess: 0.0f,
                opacity: 1.0f,
                textureStageCount: 0,
                CreateTextureMapping(),
                CreateTextureMapping()),
            properties: Array.Empty<ImportedMaterialProperty>());
    }

    private static ImportedTextureMapping CreateTextureMapping()
    {
        return new ImportedTextureMapping(
            ImportedTextureMappingType.Uv,
            Vector2.Zero,
            Vector2.One,
            Vector2.Zero,
            Vector2.One,
            Vector2.One,
            Vector2.Zero,
            Vector2.One,
            speed: 0.1f,
            fps: 1.0f,
            log2Width: 1,
            stepsPerSecond: 0.0f);
    }
}

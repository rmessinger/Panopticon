using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Panopticon.Content;
using Panopticon.Content.Importing.Maps;
using Panopticon.Graphics;
using Panopticon.Graphics.Mathematics;
using Panopticon.Graphics.Rendering;
using Panopticon.Graphics.Shaders;
using Panopticon.Mathematics;
using Panopticon.Rendering;
using Panopticon.Tests.Content.Importing;
using Veldrid;
using Veldrid.ImageSharp;
using Xunit;
using Rectangle = Panopticon.Mathematics.Rectangle;
using RenderItem = Panopticon.Graphics.Rendering.RenderItem;

namespace Panopticon.Tests.Graphics.Rendering;

[Collection("GraphicsTests")]
public sealed class GeneratedBuildingRendererTextureTests
{
    [GraphicsFact]
    public void UntexturedLayer_BindsPaletteMaterialsAndCreatesNoTextures()
    {
        using var graphics = new TestGraphicsContext();
        var game = new TestGraphicsGame(graphics);
        game.Panel.EnsureFrame(new Rectangle(0, 0, 160, 120));
        using var pipeline = new RenderPipeline(game);
        var loadContext = LoadContext(graphics);
        var layer = Layer(Chunk(0, 0, Segment(0), Segment(1)));
        var textureCreated = false;
        GeneratedBuildingRenderer.TestTextureCreated = _ => textureCreated = true;
        GeneratedBuildingRenderer renderer;
        try
        {
            renderer = new GeneratedBuildingRenderer(loadContext, layer);
        }
        finally
        {
            GeneratedBuildingRenderer.TestTextureCreated = null;
        }

        using (renderer)
        {
            renderer.Attach(pipeline);
            var frame = RenderRealFrame(pipeline, game);
            Assert.False(textureCreated);
            Assert.Equal(0, renderer.BoundTextureCount);
            Assert.All(frame.Opaque, item =>
            {
                var variant = int.Parse(item.DebugName[(item.DebugName.LastIndexOf("variant ", StringComparison.Ordinal) + 8)..]);
                Assert.Same(GeneratedBuildingRenderer.CreateForwardMaterial(loadContext, variant), item.Material);
            });
        }
    }

    [GraphicsFact]
    public void TexturedLayer_BindsBoundVariantsAndFallsBackForOthers()
    {
        using var graphics = new TestGraphicsContext();
        var game = new TestGraphicsGame(graphics);
        game.Panel.EnsureFrame(new Rectangle(0, 0, 160, 120));
        using var pipeline = new RenderPipeline(game);
        var loadContext = LoadContext(graphics);
        var layer = TexturedLayer(Chunk(0, 0, Segment(0), Segment(1)));
        var created = new List<Texture>();
        GeneratedBuildingRenderer.TestTextureCreated = created.Add;
        GeneratedBuildingRenderer renderer;
        try
        {
            renderer = new GeneratedBuildingRenderer(loadContext, layer);
        }
        finally
        {
            GeneratedBuildingRenderer.TestTextureCreated = null;
        }

        using (renderer)
        {
            renderer.Attach(pipeline);
            var items = RenderRealFrame(pipeline, game).Opaque;
            Assert.Single(created);
            Assert.Equal(1, renderer.BoundTextureCount);
            var textured = items.Single(item => item.DebugName.EndsWith("variant 0", StringComparison.Ordinal));
            var fallback = items.Single(item => item.DebugName.EndsWith("variant 1", StringComparison.Ordinal));
            Assert.NotSame(GeneratedBuildingRenderer.CreateForwardMaterial(loadContext, 0), textured.Material);
            Assert.Same(GeneratedBuildingRenderer.CreateForwardMaterial(loadContext, 1), fallback.Material);
        }
    }

    [GraphicsFact]
    public void BindingsSharingAFile_UploadOneTextureAndKeepOneMaterialPerBinding()
    {
        using var graphics = new TestGraphicsContext();
        var game = new TestGraphicsGame(graphics);
        game.Panel.EnsureFrame(new Rectangle(0, 0, 160, 120));
        using var pipeline = new RenderPipeline(game);
        var loadContext = LoadContext(graphics);
        var bindings = new[]
        {
            new BuildingTextureBinding(0, "shared.rgba", 2, 2, 2, 1.0),
            new BuildingTextureBinding(2, "shared.rgba", 2, 2, 2, 1.0),
            new BuildingTextureBinding(4, "shared.rgba", 2, 2, 2, 1.0),
            new BuildingTextureBinding(1, "other.rgba", 2, 2, 2, 1.0),
        };
        var files = new[]
        {
            TextureFile() with { Name = "shared.rgba" },
            TextureFile() with { Name = "other.rgba" },
        };
        var layer = new BuildingLayerSet([], [Chunk(0, 0, Segment(0), Segment(2), Segment(4))],
            new BuildingTextureSet(files, bindings));
        var created = new List<Texture>();
        GeneratedBuildingRenderer.TestTextureCreated = created.Add;
        GeneratedBuildingRenderer renderer;
        try
        {
            renderer = new GeneratedBuildingRenderer(loadContext, layer);
        }
        finally
        {
            GeneratedBuildingRenderer.TestTextureCreated = null;
        }

        using (renderer)
        {
            renderer.Attach(pipeline);
            var items = RenderRealFrame(pipeline, game).Opaque;
            Assert.Equal(2, renderer.BoundTextureCount);
            Assert.Equal(2, created.Count);
            Assert.Equal(3, items.Count);
            Assert.All(items, item =>
            {
                var variant = int.Parse(item.DebugName[(item.DebugName.LastIndexOf("variant ", StringComparison.Ordinal) + 8)..]);
                Assert.NotSame(GeneratedBuildingRenderer.CreateForwardMaterial(loadContext, variant), item.Material);
            });
        }
    }

    [GraphicsFact]
    public void Dispose_ReleasesTexturesMaterialsAndSegmentHandles()
    {
        using var graphics = new TestGraphicsContext();
        var game = new TestGraphicsGame(graphics);
        game.Panel.EnsureFrame(new Rectangle(0, 0, 160, 120));
        using var pipeline = new RenderPipeline(game);
        var layer = TexturedLayer(Chunk(0, 0, Segment(0)));
        var textures = new List<Texture>();
        var handles = new List<IDisposable>();
        GeneratedBuildingRenderer.TestTextureCreated = textures.Add;
        GeneratedBuildingRenderer.TestSegmentHandlesCreated = created => handles.AddRange(created);
        try
        {
            var first = new GeneratedBuildingRenderer(LoadContext(graphics), layer);
            first.Attach(pipeline);
            Assert.Single(RenderRealFrame(pipeline, game).Opaque);
            first.Dispose();
            Assert.Empty(RenderRealFrame(pipeline, game).Opaque);
            Assert.True(textures[0].IsDisposed);
            Assert.All(handles, handle => Assert.True(IsHandleDisposed(handle)));

            handles.Clear();
            var second = new GeneratedBuildingRenderer(LoadContext(graphics), layer);
            Assert.Equal(2, textures.Count);
            Assert.NotSame(textures[0], textures[1]);
            second.Dispose();
            Assert.True(textures[1].IsDisposed);
            Assert.All(handles, handle => Assert.True(IsHandleDisposed(handle)));
        }
        finally
        {
            GeneratedBuildingRenderer.TestTextureCreated = null;
            GeneratedBuildingRenderer.TestSegmentHandlesCreated = null;
        }
    }

    [GraphicsFact]
    public void ConstructorFailureWithBrokenTexture_DisposesCreatedTextures()
    {
        using var graphics = new TestGraphicsContext();
        var loadContext = LoadContext(graphics);
        var textures = new List<Texture>();
        GeneratedBuildingRenderer.TestTextureCreated = textures.Add;
        try
        {
            var missing = new BuildingTextureBinding(0, "missing.rgba", 2, 2, 2, 1.0);
            Assert.Throws<InvalidDataException>(() => new GeneratedBuildingRenderer(
                loadContext,
                new BuildingLayerSet([], [Chunk(0, 0, Segment(0))],
                    new BuildingTextureSet([TextureFile()], [missing]))));
            Assert.Empty(textures);

            var valid = new BuildingTextureBinding(0, "base.rgba", 2, 2, 2, 1.0);
            var broken = new BuildingTextureBinding(1, "missing.rgba", 2, 2, 2, 1.0);
            Assert.Throws<InvalidDataException>(() => new GeneratedBuildingRenderer(
                loadContext,
                new BuildingLayerSet([], [Chunk(0, 0, Segment(0), Segment(1))],
                    new BuildingTextureSet([TextureFile()], [valid, broken]))));
            Assert.Single(textures);
            Assert.True(textures[0].IsDisposed);
        }
        finally
        {
            GeneratedBuildingRenderer.TestTextureCreated = null;
        }
    }

    [Fact]
    public void TexturedMaterialConstants_EnableTexturingWithTheBindingAmbientFraction()
    {
        var constants = GeneratedBuildingRenderer.TexturedMaterialConstants(Binding());
        Assert.Equal(1, constants.NumTextureStages);
        Assert.True(constants.Shading.TexturingEnabled);
        Assert.Equal(FixedFunctionLighting(), constants.Shading.DiffuseLightingType);
        Assert.Equal(new Vector3(0.35f), constants.Material.Ambient);
        Assert.Equal(Vector3.One, constants.Material.Diffuse);
    }

    [Fact]
    public void TintFor_DecodesAuthoredSrgbOnlyInLinearMode()
    {
        var binding = Binding() with { TintRed = 2, TintGreen = 2, TintBlue = 2 };
        Assert.Equal(new Vector3(2), GeneratedBuildingRenderer.TintFor(binding, false));
        Assert.Equal(SrgbTransfer.ToLinear(new Vector3(2)), GeneratedBuildingRenderer.TintFor(binding, true));
    }

    private static BuildingTextureBinding Binding() => new(0, "test", 2, 2, 2, 0.35);

    private static BuildingTextureFile TextureFile() =>
        new("base.rgba", "buildings/textures/base.rgba", "rgba8", 4, 4, new byte[64]);

    private static BuildingLayerSet TexturedLayer(params BuildingMeshChunk[] chunks) =>
        new([], chunks, new BuildingTextureSet([TextureFile()], [new BuildingTextureBinding(0, "base.rgba", 2, 2, 2, 1.0)]));

    private static BuildingLayerSet Layer(params BuildingMeshChunk[] chunks) => new([], chunks);

    private static BuildingMeshChunk Chunk(int x, int y, params BuildingMeshSegment[] segments) => new(x, y, segments);

    private static BuildingMeshSegment Segment(int variant) =>
        new(variant,
            [new BuildingVertex(0, 0, 0, 0, 0, -1, 0, 0), new BuildingVertex(1, 0, 0, 0, 0, -1, 1, 0),
             new BuildingVertex(0, 1, 0, 0, 0, -1, 0, 1)],
            [0u, 1u, 2u], -1, -1, -10, 1, 1, -5);

    private static GraphicsLoadContext LoadContext(TestGraphicsContext graphics) =>
        new(graphics.Device, graphics.StandardResources, graphics.ShaderResources, graphics.ShaderSetStore);

    private static bool IsHandleDisposed(IDisposable handle) => handle switch
    {
        DeviceBuffer buffer => buffer.IsDisposed,
        ResourceSet resourceSet => resourceSet.IsDisposed,
        ConstantBuffer<MeshShaderResources.RenderItemConstantsVS> constants => constants.Buffer.IsDisposed,
        ConstantBuffer<MeshShaderResources.RenderItemConstantsPS> constants => constants.Buffer.IsDisposed,
        _ => throw new InvalidOperationException($"Unhandled handle {handle.GetType().Name}."),
    };

    private static (List<RenderItem> Opaque, List<RenderItem> Shadow) RenderRealFrame(RenderPipeline pipeline, TestGraphicsGame game)
    {
        var opaque = new List<RenderItem>();
        var shadow = new List<RenderItem>();
        void OnBuildingRenderList(object? sender, BuildingRenderListEventArgs args)
        {
            Collect(args.RenderList.Opaque.RenderItems, opaque);
            Collect(args.RenderList.Shadow.RenderItems, shadow);
        }
        pipeline.BuildingRenderList += OnBuildingRenderList;
        try
        {
            pipeline.Execute(new RenderContext
            {
                ContentManager = null,
                GraphicsDevice = game.GraphicsDevice,
                Scene3D = null,
                Scene2D = null,
                RenderTarget = game.Panel.Framebuffer,
                GameTime = TimeInterval.Zero,
            });
        }
        finally
        {
            pipeline.BuildingRenderList -= OnBuildingRenderList;
        }
        return (opaque, shadow);

        static void Collect(RenderItemCollection items, List<RenderItem> output)
        {
            for (var index = 0; index < items.Length; index++)
            {
                output.Add(items[index]);
            }
        }
    }

    private static Panopticon.Graphics.Shaders.FixedFunctionShaderResources.DiffuseLightingType FixedFunctionLighting() =>
        Panopticon.Graphics.Shaders.FixedFunctionShaderResources.DiffuseLightingType.Modulate;
}

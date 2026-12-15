using System;
using System.Collections.Generic;
using System.Linq;
using Panopticon.Content;
using Panopticon.Content.Importing.Maps;
using Panopticon.Graphics;
using Panopticon.Graphics.Rendering;
using Panopticon.Mathematics;
using Panopticon.Rendering;
using Panopticon.Tests.Content.Importing;
using Veldrid;
using Xunit;
using Rectangle = Panopticon.Mathematics.Rectangle;
using RenderItem = Panopticon.Graphics.Rendering.RenderItem;

namespace Panopticon.Tests.Graphics.Rendering;

// WP1100 visibility coverage for GeneratedBuildingRenderer: hidden section and building triangles are read back from the
// segment index buffer, and the render list keeps one opaque and one shadow item per segment throughout.
//
// Layout of the single chunk (0,0), one segment, 18 indices in triangle order 0 to 5:
//   building src/A: part A#0 holds triangles 0 to 3; section A#0/0,0/0 holds 0 to 1; section A#0/0,0/1 holds 2 to 3.
//   building src/B: part B#0 holds triangle 4 to 5; section B#0/0,0/0 holds 4 to 5 (a neighbour in the same chunk).
[Collection("GraphicsTests")]
public sealed class GeneratedBuildingRendererVisibilityTests
{
    private const int IndexCount = 18;
    private const string BuildingA = "src/A";
    private const string BuildingB = "src/B";

    [GraphicsFact]
    public void SectionHide_ZeroesOnlyThatSectionsTriangles_AndKeepsDrawItems()
    {
        using var graphics = new TestGraphicsContext();
        var game = new TestGraphicsGame(graphics);
        game.Panel.EnsureFrame(new Rectangle(0, 0, 160, 120));
        using var pipeline = new RenderPipeline(game);

        using var renderer = CreateRenderer(graphics, out var buffers);
        renderer.Attach(pipeline);
        var buffer = Assert.Single(buffers);
        Assert.Equal(Identity(), ReadIndices(graphics, buffer));

        renderer.HideSection(BuildingA, 0);
        var afterFirst = ReadIndices(graphics, buffer);
        Assert.Equal(Zeroed(6), afterFirst[..6]);
        Assert.Equal(Identity()[6..], afterFirst[6..]);

        // Hiding the same section again changes nothing.
        renderer.HideSection(BuildingA, 0);
        Assert.Equal(afterFirst, ReadIndices(graphics, buffer));

        renderer.HideSection(BuildingA, 1);
        var afterSecond = ReadIndices(graphics, buffer);
        Assert.Equal(Zeroed(12), afterSecond[..12]);
        Assert.Equal(Identity()[12..], afterSecond[12..]);

        var frame = RenderRealFrame(pipeline, game);
        var item = Assert.Single(frame.Opaque);
        Assert.Single(frame.Shadow);
        Assert.Same(buffer, item.IndexBuffer);
        Assert.Equal(IndexCount, (int)item.IndexCount);
        Assert.Same(buffer, frame.Shadow[0].IndexBuffer);
        Assert.Equal(IndexCount, (int)frame.Shadow[0].IndexCount);
    }

    [GraphicsFact]
    public void BuildingHide_ZeroesEveryTriangleOfThatBuilding_AndNoNeighbour()
    {
        using var graphics = new TestGraphicsContext();
        using var renderer = CreateRenderer(graphics, out var buffers);
        var buffer = Assert.Single(buffers);

        renderer.HideBuilding(BuildingA);

        var indices = ReadIndices(graphics, buffer);
        Assert.Equal(Zeroed(12), indices[..12]);
        Assert.Equal(Identity()[12..], indices[12..]);
    }

    [GraphicsFact]
    public void ShowAll_RestoresEverySourceIndex()
    {
        using var graphics = new TestGraphicsContext();
        using var renderer = CreateRenderer(graphics, out var buffers);
        var buffer = Assert.Single(buffers);

        renderer.HideSection(BuildingA, 1);
        renderer.HideBuilding(BuildingB);
        Assert.NotEqual(Identity(), ReadIndices(graphics, buffer));

        renderer.ShowAll();

        Assert.Equal(Identity(), ReadIndices(graphics, buffer));
    }

    [GraphicsFact]
    public void SectionHide_OutOfRangeIndex_Throws_AndUnknownIdentityIsIgnored()
    {
        using var graphics = new TestGraphicsContext();
        using var renderer = CreateRenderer(graphics, out var buffers);
        var buffer = Assert.Single(buffers);

        Assert.Throws<ArgumentOutOfRangeException>(() => renderer.HideSection(BuildingA, 2));
        Assert.Throws<ArgumentOutOfRangeException>(() => renderer.HideSection(BuildingA, -1));
        renderer.HideSection("src/missing", 0);
        renderer.HideBuilding("src/missing");

        Assert.Equal(Identity(), ReadIndices(graphics, buffer));
    }

    [GraphicsFact]
    public void Dispose_AfterHides_DisposesEveryHandleAndIgnoresLaterHides()
    {
        using var graphics = new TestGraphicsContext();
        var created = new List<IDisposable>();
        GeneratedBuildingRenderer.TestSegmentHandlesCreated = handles => created.AddRange(handles);
        GeneratedBuildingRenderer renderer;
        try
        {
            renderer = new GeneratedBuildingRenderer(LoadContext(graphics), Layer());
        }
        finally
        {
            GeneratedBuildingRenderer.TestSegmentHandlesCreated = null;
        }

        renderer.HideBuilding(BuildingA);
        renderer.Dispose();

        Assert.All(created.OfType<DeviceBuffer>(), buffer => Assert.True(buffer.IsDisposed));
        renderer.HideSection(BuildingB, 0);
        renderer.HideBuilding(BuildingA);
        renderer.ShowAll();
        renderer.Dispose();
    }

    // Creates the renderer over the layer and reports its index buffers in segment order.
    private static GeneratedBuildingRenderer CreateRenderer(TestGraphicsContext graphics, out List<DeviceBuffer> buffers)
    {
        var created = new List<IDisposable>();
        GeneratedBuildingRenderer.TestSegmentHandlesCreated = handles => created.AddRange(handles);
        try
        {
            var renderer = new GeneratedBuildingRenderer(LoadContext(graphics), Layer());
            buffers = created.OfType<DeviceBuffer>().Where(buffer => buffer.Usage.HasFlag(BufferUsage.IndexBuffer)).ToList();
            return renderer;
        }
        finally
        {
            GeneratedBuildingRenderer.TestSegmentHandlesCreated = null;
        }
    }

    private static BuildingLayerSet Layer()
    {
        var buildings = new[]
        {
            Building("src", "A", parts: [new BuildingPart("A#0", Footprint(), 0, 0, [new BuildingMeshRange(0, 0, 12)])], sections:
            [
                Section("A#0/0,0/0", 0, new BuildingMeshRange(0, 0, 6)),
                Section("A#0/0,0/1", 1, new BuildingMeshRange(0, 6, 6)),
            ]),
            Building("src", "B", parts: [new BuildingPart("B#0", Footprint(), 0, 0, [new BuildingMeshRange(0, 12, 6)])], sections:
            [
                Section("B#0/0,0/0", 0, new BuildingMeshRange(0, 12, 6)),
            ]),
        };

        return new BuildingLayerSet(buildings, [new BuildingMeshChunk(0, 0, [Segment()])]);
    }

    private static GeneratedBuilding Building(string sourceId, string featureId, IReadOnlyList<BuildingPart> parts, IReadOnlyList<BuildingSection> sections)
    {
        var structure = new BuildingStructure(2, 10d, 20d, BuildingMaterialClass.Masonry, "synthetic", sections, []);
        return new GeneratedBuilding(
            sourceId,
            featureId,
            new Dictionary<string, string>(),
            heightMeters: 3d,
            heightSource: "SourceAttribute",
            heightGameUnits: 10d,
            roofRule: "Flat",
            roofFallbackReason: null,
            materialVariant: 0,
            seatMethod: "Test",
            supportMinZ: 0d,
            supportMaxZ: 0d,
            sinkGameUnits: 0d,
            baseZ: 0d,
            eaveZ: 10d,
            parts: parts,
            structure: structure);
    }

    private static BuildingSection Section(string id, int storey, BuildingMeshRange range) =>
        new(id, BuildingSectionKind.Storey, 0, 0, storey, [range], []);

    private static VectorPolygonGeometry Footprint()
    {
        var positions = new List<VectorPosition>
        {
            new(0d, 0d, null),
            new(10d, 0d, null),
            new(10d, 10d, null),
            new(0d, 0d, null),
        };
        return new VectorPolygonGeometry(new VectorRing(positions), []);
    }

    private static BuildingMeshSegment Segment()
    {
        var vertices = new BuildingVertex[IndexCount];
        for (var i = 0; i < vertices.Length; i++)
        {
            vertices[i] = new BuildingVertex(i, i * 0.5, 0, 0, 0, -1);
        }

        var indices = Enumerable.Range(0, IndexCount).Select(i => (uint)i).ToArray();
        return new BuildingMeshSegment(0, vertices, indices, 0, 0, 0, 20, 20, 10);
    }

    private static ushort[] Identity() => Enumerable.Range(0, IndexCount).Select(i => (ushort)i).ToArray();

    private static ushort[] Zeroed(int count) => new ushort[count];

    private static ushort[] ReadIndices(TestGraphicsContext graphics, DeviceBuffer buffer)
    {
        var device = graphics.Device;
        var sizeInBytes = (uint)(IndexCount * sizeof(ushort));
        using var readback = device.ResourceFactory.CreateBuffer(new BufferDescription(sizeInBytes, BufferUsage.Staging));
        using var commands = device.ResourceFactory.CreateCommandList();
        commands.Begin();
        commands.CopyBuffer(buffer, 0, readback, 0, sizeInBytes);
        commands.End();
        device.SubmitCommands(commands);
        device.WaitForIdle();

        var view = device.Map<ushort>(readback, MapMode.Read);
        var result = new ushort[view.Count];
        for (var i = 0; i < view.Count; i++)
        {
            result[i] = view[i];
        }

        device.Unmap(readback);
        return result;
    }

    private static GraphicsLoadContext LoadContext(TestGraphicsContext graphics) =>
        new(
            graphics.Device,
            graphics.StandardResources,
            graphics.ShaderResources,
            graphics.ShaderSetStore);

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

        static void Collect(RenderItemCollection items, List<RenderItem> into)
        {
            for (var i = 0; i < items.Length; i++)
            {
                into.Add(items[i]);
            }
        }
    }
}

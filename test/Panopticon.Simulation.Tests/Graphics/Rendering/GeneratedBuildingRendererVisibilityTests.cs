using System;
using System.Collections.Generic;
using System.Linq;
using Panopticon.Content;
using Panopticon.Content.Importing.Maps;
using Panopticon.Graphics;
using Panopticon.Graphics.Rendering;
using Panopticon.Graphics.Shaders;
using Panopticon.Logic.Object;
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
    private const int Triangles = IndexCount / 3;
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

    // WP1161: vertices shared across sections (3 by A0 and A1, 8 by A1 and B0) get one copy per section group, so a damaged
    // section changes its own triangles and no shared neighbour.
    [GraphicsFact]
    public void SectionDamage_ChangesOnlyThatSectionsTriangles_AndSharedVerticesDoNotBleed()
    {
        using var graphics = new TestGraphicsContext();
        using var renderer = CreateRenderer(graphics, SharedLayer(), out var buffers, out var texCoords);
        var index = Assert.Single(buffers);

        Assert.Equal(new uint[Triangles], ReadTriangleLevels(graphics, index, texCoords));

        renderer.SetSectionDamageLevel(BuildingA, 0, GeneratedSectionDamageLevel.Weakened);
        Assert.Equal(new uint[] { 1, 1, 0, 0, 0, 0 }, ReadTriangleLevels(graphics, index, texCoords));

        renderer.SetSectionDamageLevel(BuildingA, 1, GeneratedSectionDamageLevel.NearFailure);
        Assert.Equal(new uint[] { 1, 1, 2, 2, 0, 0 }, ReadTriangleLevels(graphics, index, texCoords));

        renderer.SetSectionDamageLevel(BuildingB, 0, GeneratedSectionDamageLevel.NearFailure);
        Assert.Equal(new uint[] { 1, 1, 2, 2, 2, 2 }, ReadTriangleLevels(graphics, index, texCoords));

        renderer.SetSectionDamageLevel(BuildingA, 0, GeneratedSectionDamageLevel.Intact);
        Assert.Equal(new uint[] { 0, 0, 2, 2, 2, 2 }, ReadTriangleLevels(graphics, index, texCoords));
    }

    // WP1161: damage changes vertex data in place. The draw items and their index buffers stay as they were.
    [GraphicsFact]
    public void SectionDamage_KeepsDrawItemsUnchanged()
    {
        using var graphics = new TestGraphicsContext();
        var game = new TestGraphicsGame(graphics);
        game.Panel.EnsureFrame(new Rectangle(0, 0, 160, 120));
        using var pipeline = new RenderPipeline(game);
        using var renderer = CreateRenderer(graphics, out var buffers);
        renderer.Attach(pipeline);
        var index = Assert.Single(buffers);

        renderer.SetSectionDamageLevel(BuildingA, 1, GeneratedSectionDamageLevel.NearFailure);
        var frame = RenderRealFrame(pipeline, game);

        Assert.Single(frame.Opaque);
        Assert.Single(frame.Shadow);
        Assert.Same(index, frame.Opaque[0].IndexBuffer);
        Assert.Same(index, frame.Shadow[0].IndexBuffer);
        Assert.Equal(IndexCount, (int)frame.Opaque[0].IndexCount);
        Assert.Equal(IndexCount, (int)frame.Shadow[0].IndexCount);
    }

    [GraphicsFact]
    public void ClearDamage_ResetsEveryLevel_AndKeepsHiddenRanges()
    {
        using var graphics = new TestGraphicsContext();
        using var renderer = CreateRenderer(graphics, SharedLayer(), out var buffers, out var texCoords);
        var index = Assert.Single(buffers);

        renderer.SetSectionDamageLevel(BuildingA, 0, GeneratedSectionDamageLevel.Weakened);
        renderer.SetSectionDamageLevel(BuildingB, 0, GeneratedSectionDamageLevel.NearFailure);
        renderer.HideBuilding(BuildingB);
        var hiddenBefore = ReadIndices(graphics, index);

        renderer.ClearDamage();

        Assert.Equal(new uint[Triangles], ReadTriangleLevels(graphics, index, texCoords));
        var indices = ReadIndices(graphics, index);
        Assert.Equal(hiddenBefore, indices);
        Assert.Equal(new ushort[6], indices[12..]);
    }

    [GraphicsFact]
    public void SectionDamage_OutOfRangeSection_Throws_AndUnknownIdentityIsIgnored()
    {
        using var graphics = new TestGraphicsContext();
        using var renderer = CreateRenderer(graphics, SharedLayer(), out var buffers, out var texCoords);
        var index = Assert.Single(buffers);

        Assert.Throws<ArgumentOutOfRangeException>(() => renderer.SetSectionDamageLevel(BuildingA, 2, GeneratedSectionDamageLevel.Weakened));
        renderer.SetSectionDamageLevel("src/missing", 0, GeneratedSectionDamageLevel.Weakened);

        Assert.Equal(new uint[Triangles], ReadTriangleLevels(graphics, index, texCoords));
    }

    // WP1161 fallback: a split over the vertex limit keeps the segment's shared vertices and skips the tint, one warning per
    // segment. Hiding still works on the original index positions. The limit is lowered through the test seam.
    [GraphicsFact]
    public void OversizedSplit_FallsBackToSharedVertices_WithoutTint_AndStillHides()
    {
        using var graphics = new TestGraphicsContext();
        var warnings = new List<string>();
        var limit = GeneratedBuildingRenderer.SplitVertexLimit;
        GeneratedBuildingRenderer.SplitVertexLimit = 10; // SharedLayer needs 17 vertices once split.
        GeneratedBuildingRenderer.TestWarningRaised = warnings.Add;
        try
        {
            using var renderer = CreateRenderer(graphics, SharedLayer(), out var buffers, out var texCoords);
            var index = Assert.Single(buffers);

            Assert.Single(warnings);
            Assert.Contains("not damage-tinted", warnings[0]);
            var shared = new ushort[] { 0, 1, 2, 3, 4, 5, 3, 4, 6, 6, 7, 8, 9, 10, 11, 8, 13, 14 };
            Assert.Equal(shared, ReadIndices(graphics, index));

            renderer.SetSectionDamageLevel(BuildingA, 0, GeneratedSectionDamageLevel.NearFailure);
            Assert.Equal(new uint[Triangles], ReadTriangleLevels(graphics, index, texCoords));

            renderer.HideSection(BuildingA, 0);
            Assert.Equal(new ushort[6].Concat(shared[6..]).ToArray(), ReadIndices(graphics, index));

            renderer.HideBuilding(BuildingB);
            Assert.Equal(new ushort[6].Concat(shared[6..12]).Concat(new ushort[6]).ToArray(), ReadIndices(graphics, index));

            renderer.ShowAll();
            Assert.Equal(shared, ReadIndices(graphics, index));
        }
        finally
        {
            GeneratedBuildingRenderer.SplitVertexLimit = limit;
            GeneratedBuildingRenderer.TestWarningRaised = null;
        }
    }

    // WP1161 fallback: a section whose id names no part is skipped with a warning. The map still loads, the section changes
    // nothing, and the building's triangles still hide with its parts.
    [GraphicsFact]
    public void MalformedSectionId_IsSkippedWithWarning_AndTheBuildingStillHides()
    {
        using var graphics = new TestGraphicsContext();
        var warnings = new List<string>();
        GeneratedBuildingRenderer.TestWarningRaised = warnings.Add;
        try
        {
            var malformed = Building("src", "A", [new BuildingPart("A#0", Footprint(), 0, 0, [new BuildingMeshRange(0, 0, 12)])], [
                Section("X/0,0/0", 0, new BuildingMeshRange(0, 0, 6)),
                Section("A#0/0,0/1", 1, new BuildingMeshRange(0, 6, 6)),
            ]);
            var layer = new BuildingLayerSet([malformed, Layer().Buildings.Single(b => b.FeatureId == "B")], [new BuildingMeshChunk(0, 0, [Segment()])]);

            using var renderer = CreateRenderer(graphics, layer, out var buffers, out var texCoords);
            var index = Assert.Single(buffers);

            Assert.Single(warnings);
            Assert.Contains("X/0,0/0", warnings[0]);

            // Copies are ordered by section group, so compare against the readback taken before the calls.
            var before = ReadIndices(graphics, index);
            renderer.HideSection(BuildingA, 0);
            renderer.SetSectionDamageLevel(BuildingA, 0, GeneratedSectionDamageLevel.NearFailure);
            Assert.Equal(before, ReadIndices(graphics, index));

            renderer.SetSectionDamageLevel(BuildingA, 1, GeneratedSectionDamageLevel.NearFailure);
            Assert.Equal(new uint[] { 0, 0, 2, 2, 0, 0 }, ReadTriangleLevels(graphics, index, texCoords));

            renderer.HideBuilding(BuildingA);
            var hidden = ReadIndices(graphics, index);
            Assert.Equal(new ushort[12], hidden[..12]);
            Assert.Equal(before[12..], hidden[12..]);
        }
        finally
        {
            GeneratedBuildingRenderer.TestWarningRaised = null;
        }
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
    private static GeneratedBuildingRenderer CreateRenderer(TestGraphicsContext graphics, out List<DeviceBuffer> buffers) =>
        CreateRenderer(graphics, Layer(), out buffers, out _);

    // Also reports the segment's texture coordinate buffer. Creation order per segment: vertex, texture coordinates, index.
    private static GeneratedBuildingRenderer CreateRenderer(
        TestGraphicsContext graphics,
        BuildingLayerSet layer,
        out List<DeviceBuffer> buffers,
        out DeviceBuffer texCoords)
    {
        var created = new List<IDisposable>();
        GeneratedBuildingRenderer.TestSegmentHandlesCreated = handles => created.AddRange(handles);
        try
        {
            var renderer = new GeneratedBuildingRenderer(LoadContext(graphics), layer);
            var devices = created.OfType<DeviceBuffer>().ToList();
            buffers = devices.Where(buffer => buffer.Usage.HasFlag(BufferUsage.IndexBuffer)).ToList();
            texCoords = devices[1];
            return renderer;
        }
        finally
        {
            GeneratedBuildingRenderer.TestSegmentHandlesCreated = null;
        }
    }

    // Per-triangle level read back from the GPU: every vertex of a triangle must carry the same level.
    private static uint[] ReadTriangleLevels(TestGraphicsContext graphics, DeviceBuffer index, DeviceBuffer texCoords)
    {
        var indices = ReadBack<ushort>(graphics, index, IndexCount);
        var vertices = ReadBack<MeshShaderResources.MeshVertex.TexCoords>(graphics, texCoords, (int)(texCoords.SizeInBytes / System.Runtime.InteropServices.Marshal.SizeOf<MeshShaderResources.MeshVertex.TexCoords>()));
        var levels = new uint[Triangles];
        for (var t = 0; t < Triangles; t++)
        {
            var first = (uint)Math.Round(vertices[indices[3 * t]].UV1.X);
            for (var k = 1; k < 3; k++)
            {
                Assert.Equal(first, (uint)Math.Round(vertices[indices[(3 * t) + k]].UV1.X));
            }

            levels[t] = first;
        }

        return levels;
    }

    // Two sections of A and one of B. Vertex 3 is shared by A0 and A1, and vertex 8 by A1 and B0.
    private static BuildingLayerSet SharedLayer()
    {
        var indices = new uint[] { 0, 1, 2, 3, 4, 5, 3, 4, 6, 6, 7, 8, 9, 10, 11, 8, 13, 14 };
        var vertices = Enumerable.Range(0, 15).Select(i => new BuildingVertex(i, i * 0.5, 0, 0, 0, -1)).ToArray();
        var segment = new BuildingMeshSegment(0, vertices, indices, 0, 0, 0, 20, 20, 10);
        return new BuildingLayerSet(Layer().Buildings, [new BuildingMeshChunk(0, 0, [segment])]);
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

    private static ushort[] ReadIndices(TestGraphicsContext graphics, DeviceBuffer buffer) =>
        ReadBack<ushort>(graphics, buffer, IndexCount);

    private static T[] ReadBack<T>(TestGraphicsContext graphics, DeviceBuffer buffer, int count)
        where T : unmanaged
    {
        var device = graphics.Device;
        var sizeInBytes = (uint)(count * System.Runtime.InteropServices.Marshal.SizeOf<T>());
        using var readback = device.ResourceFactory.CreateBuffer(new BufferDescription(sizeInBytes, BufferUsage.Staging));
        using var commands = device.ResourceFactory.CreateCommandList();
        commands.Begin();
        commands.CopyBuffer(buffer, 0, readback, 0, sizeInBytes);
        commands.End();
        device.SubmitCommands(commands);
        device.WaitForIdle();

        var view = device.Map<T>(readback, MapMode.Read);
        var result = new T[view.Count];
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

using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Panopticon.Content.Loaders;
using Panopticon.Graphics.Cameras;
using Panopticon.Graphics.Shaders;
using Panopticon.Gui;
using Panopticon.Gui.DebugUI;
using Panopticon.Mathematics;
using Panopticon.Rendering;
using Panopticon.Utilities.Extensions;
using Veldrid;

namespace Panopticon.Terrain.Roads;

public sealed class Road : RenderObject
{
    private readonly GraphicsDevice _graphicsDevice;
    private readonly HeightMap _heightMap;
    private readonly RoadNetwork _network;

    private DeviceBuffer _vertexBuffer;

    private DeviceBuffer _indexBuffer;
    private uint _numIndices;

    private readonly Material _material;

    private Vector3[] _positions;
    private RectangleF[] _triangleBounds;
    private AxisAlignedBoundingBox _boundingBox;

#if DEBUG
    private List<(Vector3 start, Vector3 end)> _debugLines;
#endif

    public override string DebugName { get; }

    /// <summary>The template this network renders with; a width-scaled template for scaled generated roads.</summary>
    public RoadTemplate Template { get; }

    public override MaterialPass MaterialPass { get; }

    public override AxisAlignedBoundingBox BoundingBox => _boundingBox;

    internal int MeshBuildCount { get; private set; }

    internal IReadOnlyList<Vector3> Positions => _positions;

    /// <summary>World-XY bounds of each mesh triangle, used to register drape footprints.</summary>
    internal IReadOnlyList<RectangleF> TriangleBounds => _triangleBounds;

    internal Road(
        AssetLoadContext loadContext,
        HeightMap heightMap,
        RoadNetwork network)
    {
        Template = network.Template;
        DebugName = $"Road_{network.Template.Name}";

        _graphicsDevice = loadContext.GraphicsDevice;
        _heightMap = heightMap;
        _network = network;

        _material = loadContext.ShaderResources.Road.GetMaterial(network.Template.Texture.Value);

        MaterialPass = new MaterialPass(_material, null);

        Build();
    }

    /// <summary>
    /// Regenerates the mesh from the current heights and replaces the GPU buffers. The old buffers are
    /// retired once the device is idle.
    /// </summary>
    internal void Rebuild()
    {
        RemoveToDispose(_vertexBuffer);
        _graphicsDevice.DisposeWhenIdle(_vertexBuffer);

        RemoveToDispose(_indexBuffer);
        _graphicsDevice.DisposeWhenIdle(_indexBuffer);

        Build();
    }

    /// <summary>True when the road's world-XY footprint overlaps any of the bounds.</summary>
    internal bool Intersects(IReadOnlyList<RectangleF> bounds)
    {
        var min = BoundingBox.Min;
        var max = BoundingBox.Max;

        return bounds.Any(rect =>
            rect.Left < max.X && min.X < rect.Right && rect.Top < max.Y && min.Y < rect.Bottom);
    }

    private void Build()
    {
        var vertices = new List<RoadShaderResources.RoadVertex>();
        var indices = new List<ushort>();

        foreach (var segment in _network.Segments.OrderBy(s => s.Type))
        {
            var mesher = segment.CreateMesher(_network.Template);
            mesher.GenerateMesh(_heightMap, vertices, indices);
        }

        _positions = vertices.Select(x => x.Position).ToArray();
        _boundingBox = AxisAlignedBoundingBox.CreateFromPoints(_positions);
        _triangleBounds = CreateTriangleBounds(vertices, indices);

        _vertexBuffer = AddDisposable(_graphicsDevice.CreateStaticBuffer(
            vertices.ToArray(),
            BufferUsage.VertexBuffer));

        _numIndices = (uint)indices.Count;

        _indexBuffer = AddDisposable(_graphicsDevice.CreateStaticBuffer(
            indices.ToArray(),
            BufferUsage.IndexBuffer));

#if DEBUG
        _debugLines = new List<(Vector3 start, Vector3 end)>();
        for (int i = 0; i < _numIndices; i += 3)
        {
            var a = vertices[indices[i]].Position;
            var b = vertices[indices[i + 1]].Position;
            var c = vertices[indices[i + 2]].Position;

            _debugLines.Add((a, b));
            _debugLines.Add((b, c));
            _debugLines.Add((c, a));
        }

#endif

        MeshBuildCount++;
    }

    private static RectangleF[] CreateTriangleBounds(List<RoadShaderResources.RoadVertex> vertices, List<ushort> indices)
    {
        var bounds = new RectangleF[indices.Count / 3];
        for (var triangle = 0; triangle < bounds.Length; triangle++)
        {
            var a = vertices[indices[triangle * 3]].Position;
            var b = vertices[indices[(triangle * 3) + 1]].Position;
            var c = vertices[indices[(triangle * 3) + 2]].Position;

            var minX = MathF.Min(a.X, MathF.Min(b.X, c.X));
            var minY = MathF.Min(a.Y, MathF.Min(b.Y, c.Y));
            var maxX = MathF.Max(a.X, MathF.Max(b.X, c.X));
            var maxY = MathF.Max(a.Y, MathF.Max(b.Y, c.Y));
            bounds[triangle] = new RectangleF(minX, minY, maxX - minX, maxY - minY);
        }

        return bounds;
    }

    public override void Render(CommandList commandList)
    {
        commandList.SetVertexBuffer(0, _vertexBuffer);

        commandList.SetIndexBuffer(_indexBuffer, IndexFormat.UInt16);

        commandList.DrawIndexed(_numIndices, 1, 0, 0, 0);
    }

    internal void DebugDraw(DrawingContext2D context, Camera camera)
    {
#if DEBUG
        var strokeColor = new ColorRgbaF(180, 176, 165, 255);

        foreach (var line in _debugLines)
        {
            DebugDrawingUtils.DrawLine(context, camera, line.start, line.end, strokeColor);
        }

#endif
    }
}

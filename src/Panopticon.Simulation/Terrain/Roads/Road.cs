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
    private readonly DeviceBuffer _vertexBuffer;

    private readonly DeviceBuffer _indexBuffer;
    private readonly uint _numIndices;

    private readonly Material _material;

#if DEBUG
    private readonly List<(Vector3 start, Vector3 end)> _debugLines;
#endif

    public override string DebugName { get; }

    /// <summary>The template this network renders with; a width-scaled template for scaled generated roads.</summary>
    public RoadTemplate Template { get; }

    public override MaterialPass MaterialPass { get; }

    public override AxisAlignedBoundingBox BoundingBox { get; }

    internal Road(
        AssetLoadContext loadContext,
        HeightMap heightMap,
        RoadNetwork network)
    {
        Template = network.Template;
        DebugName = $"Road_{network.Template.Name}";

        var vertices = new List<RoadShaderResources.RoadVertex>();
        var indices = new List<ushort>();

        foreach (var segment in network.Segments.OrderBy(s => s.Type))
        {
            var mesher = segment.CreateMesher(network.Template);
            mesher.GenerateMesh(heightMap, vertices, indices);
        }

        BoundingBox = AxisAlignedBoundingBox.CreateFromPoints(vertices.Select(x => x.Position));

        _vertexBuffer = AddDisposable(loadContext.GraphicsDevice.CreateStaticBuffer(
            vertices.ToArray(),
            BufferUsage.VertexBuffer));

        _numIndices = (uint)indices.Count;

        _indexBuffer = AddDisposable(loadContext.GraphicsDevice.CreateStaticBuffer(
            indices.ToArray(),
            BufferUsage.IndexBuffer));

        _material = loadContext.ShaderResources.Road.GetMaterial(network.Template.Texture.Value);

        MaterialPass = new MaterialPass(_material, null);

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

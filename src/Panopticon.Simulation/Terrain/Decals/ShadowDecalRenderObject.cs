using System.Linq;
using Panopticon.Content.Loaders;
using Panopticon.Graphics;
using Panopticon.Graphics.Shaders;
using Panopticon.Mathematics;
using Panopticon.Rendering;
using Panopticon.Utilities.Extensions;
using Veldrid;

namespace Panopticon.Terrain.Decals;

internal sealed class ShadowDecalRenderObject : RenderObject
{
    private readonly DeviceBuffer _vertices;
    private readonly DeviceBuffer _indices;
    private readonly uint _indexCount;
    private readonly Material _material;

    public override string DebugName => "ShadowDecals";
    public override MaterialPass MaterialPass { get; }
    public override AxisAlignedBoundingBox BoundingBox { get; }

    internal ShadowDecalRenderObject(AssetLoadContext context, TerrainDecalMesh mesh, string textureName)
    {
        BoundingBox = AxisAlignedBoundingBox.CreateFromPoints(mesh.Vertices.Select(vertex => vertex.Position));
        _vertices = AddDisposable(context.GraphicsDevice.CreateStaticBuffer(mesh.Vertices, BufferUsage.VertexBuffer));
        _indices = AddDisposable(context.GraphicsDevice.CreateStaticBuffer(mesh.Indices, BufferUsage.IndexBuffer));
        _indexCount = (uint)mesh.Indices.Length;
        var shader = context.ShaderResources.ShadowDecal;
        var texture = context.AssetStore.Textures.GetByName(textureName);
        var set = AddDisposable(shader.CreateMaterialResourceSet(texture, context.StandardGraphicsResources.WorldAnisoSampler));
        _material = AddDisposable(new Material(shader, shader.Pipeline, set, SurfaceType.Transparent));
        MaterialPass = new MaterialPass(_material, null);
    }

    public override void Render(CommandList commandList)
    {
        commandList.SetVertexBuffer(0, _vertices);
        commandList.SetIndexBuffer(_indices, IndexFormat.UInt32);
        commandList.DrawIndexed(_indexCount, 1, 0, 0, 0);
    }
}

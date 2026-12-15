using System.Linq;
using Panopticon.Content.Loaders;
using Panopticon.Graphics;
using Panopticon.Graphics.Shaders;
using Panopticon.Mathematics;
using Panopticon.Rendering;
using Panopticon.Utilities.Extensions;
using Veldrid;

namespace Panopticon.Terrain.Overlays;

internal sealed class TerrainOverlayRenderObject : RenderObject
{
    private readonly AssetLoadContext _context;
    private readonly DeviceBuffer _vertices;
    private readonly DeviceBuffer _indices;
    private readonly uint _indexCount;
    private readonly Texture _textureArray;
    private readonly Texture _macroTexture;
    private readonly ConstantBuffer<TerrainOverlayShaderResources.TerrainOverlayConstants> _constants;
    private readonly Material _material;

    public override string DebugName => "TerrainOverlays";
    public override MaterialPass MaterialPass { get; }
    public override AxisAlignedBoundingBox BoundingBox { get; }

    internal TerrainOverlayRenderObject(
        AssetLoadContext context,
        TerrainOverlayMesh mesh,
        Texture textureArray,
        Texture macroTexture,
        TerrainOverlayShaderResources.TerrainOverlayConstants constants)
    {
        _context = context;
        _textureArray = textureArray;
        _macroTexture = macroTexture;
        BoundingBox = AxisAlignedBoundingBox.CreateFromPoints(mesh.Vertices.Select(vertex => vertex.Position));
        _vertices = AddDisposable(context.GraphicsDevice.CreateStaticBuffer(mesh.Vertices, BufferUsage.VertexBuffer));
        _indices = AddDisposable(context.GraphicsDevice.CreateStaticBuffer(mesh.Indices, BufferUsage.IndexBuffer));
        _indexCount = (uint)mesh.Indices.Length;

        _constants = AddDisposable(new ConstantBuffer<TerrainOverlayShaderResources.TerrainOverlayConstants>(context.GraphicsDevice, "TerrainOverlayConstants"));
        _constants.Value = constants;
        _constants.Update(context.GraphicsDevice);

        var shaders = context.ShaderResources.TerrainOverlay;
        var set = AddDisposable(shaders.CreateMaterialResourceSet(
            textureArray, macroTexture, context.StandardGraphicsResources.WorldAnisoSampler, _constants.Buffer));
        _material = AddDisposable(new Material(shaders, shaders.Pipeline, set, SurfaceType.Opaque));
        MaterialPass = new MaterialPass(_material, null);
    }

    internal void ApplyWorldSampler(Sampler sampler)
    {
        var oldSet = _material.MaterialResourceSet;
        _material.UpdateMaterialResourceSet(AddDisposable(_context.ShaderResources.TerrainOverlay.CreateMaterialResourceSet(
            _textureArray, _macroTexture, sampler, _constants.Buffer)));
        RemoveAndDispose(ref oldSet);
    }

    public override void Render(CommandList commandList)
    {
        commandList.SetVertexBuffer(0, _vertices);
        commandList.SetIndexBuffer(_indices, IndexFormat.UInt32);
        commandList.DrawIndexed(_indexCount, 1, 0, 0, 0);
    }
}

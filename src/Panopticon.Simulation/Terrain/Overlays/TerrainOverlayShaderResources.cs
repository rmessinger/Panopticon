using System.Numerics;
using System.Runtime.InteropServices;
using Panopticon.Graphics.Shaders;
using Panopticon.Rendering;
using Veldrid;

namespace Panopticon.Terrain.Overlays;

internal sealed class TerrainOverlayShaderResources : ShaderSetBase
{
    public readonly Pipeline Pipeline;

    public TerrainOverlayShaderResources(ShaderSetStore store)
        : base(store, "TerrainOverlay", "TerrainOverlay", RoadShaderResources.RoadVertex.VertexDescriptor)
    {
        Pipeline = AddDisposable(store.GraphicsDevice.ResourceFactory.CreateGraphicsPipeline(
            new GraphicsPipelineDescription(
                BlendStateDescription.SingleDisabled,
                DepthStencilStateDescription.DepthOnlyLessEqual,
                RasterizerStateDescriptionUtility.CullNoneSolid,
                PrimitiveTopology.TriangleList,
                Description,
                ResourceLayouts,
                store.OutputDescription)));
    }

    internal ResourceSet CreateMaterialResourceSet(Texture textureArray, Texture macroTexture, Sampler sampler, DeviceBuffer constants) =>
        GraphicsDevice.ResourceFactory.CreateResourceSet(new ResourceSetDescription(MaterialResourceLayout, textureArray, macroTexture, sampler, constants));

    [StructLayout(LayoutKind.Sequential, Size = 32)]
    internal struct TerrainOverlayConstants
    {
        public Vector2 MapBorderWidth;
        public Vector2 MapSize;
        public int TextureIndex;
        public int CellSize;
        public int IsMacroTextureStretched;
        public int Padding0;
    }
}

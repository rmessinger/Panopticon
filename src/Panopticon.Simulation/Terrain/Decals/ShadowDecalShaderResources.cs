using Panopticon.Graphics.Shaders;
using Panopticon.Rendering;
using Veldrid;

namespace Panopticon.Terrain.Decals;

internal sealed class ShadowDecalShaderResources : ShaderSetBase
{
    internal Pipeline Pipeline { get; }

    internal ShadowDecalShaderResources(ShaderSetStore store)
        : base(store, "Road", "ShadowDecal", RoadShaderResources.RoadVertex.VertexDescriptor)
    {
        Pipeline = AddDisposable(store.GraphicsDevice.ResourceFactory.CreateGraphicsPipeline(
            new GraphicsPipelineDescription(
                BlendStateDescription.SingleAlphaBlend,
                DepthStencilStateDescription.DepthOnlyLessEqualRead,
                RasterizerStateDescriptionUtility.CullNoneSolid,
                PrimitiveTopology.TriangleList,
                Description,
                ResourceLayouts,
                store.OutputDescription)));
    }

    internal ResourceSet CreateMaterialResourceSet(Texture texture, Sampler sampler) =>
        GraphicsDevice.ResourceFactory.CreateResourceSet(new ResourceSetDescription(MaterialResourceLayout, texture, sampler));
}

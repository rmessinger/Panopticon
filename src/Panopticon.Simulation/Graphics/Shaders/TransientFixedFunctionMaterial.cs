using Panopticon.Rendering;
using Veldrid;

namespace Panopticon.Graphics.Shaders;

internal sealed class TransientFixedFunctionMaterial : DisposableBase
{
    public Material Material { get; }
    public ResourceSet MaterialResourceSet { get; }

    public TransientFixedFunctionMaterial(
        ShaderSet shaderSet, Pipeline pipeline, Pipeline? singleSamplePipeline,
        ResourceLayout materialResourceLayout, DeviceBuffer materialConstantsBuffer,
        Texture texture0, Texture texture1, Sampler sampler, bool blendEnabled)
    {
        MaterialResourceSet = AddDisposable(shaderSet.GraphicsDevice.ResourceFactory.CreateResourceSet(
            new ResourceSetDescription(materialResourceLayout, materialConstantsBuffer, texture0, texture1, sampler)));
        Material = AddDisposable(new Material(shaderSet, pipeline, singleSamplePipeline, MaterialResourceSet,
            blendEnabled ? SurfaceType.Transparent : SurfaceType.Opaque));
    }
}

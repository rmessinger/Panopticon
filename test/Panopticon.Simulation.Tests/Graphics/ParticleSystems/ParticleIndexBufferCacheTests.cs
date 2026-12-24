using Panopticon.Graphics;
using Panopticon.Graphics.Shaders;
using Panopticon.Rendering;
using Veldrid;
using Xunit;

namespace Panopticon.Tests.Graphics.ParticleSystems;

[Collection("GraphicsTests")]
public sealed class ParticleIndexBufferCacheTests
{
    [Fact]
    public void BuildIndicesForOneParticleProducesSingleQuad()
    {
        var indices = ParticleShaderResources.BuildIndices(1);

        Assert.Equal(new ushort[] { 0, 2, 1, 1, 2, 3 }, indices);
    }

    [Fact]
    public void BuildIndicesForThreeParticlesOffsetsEachQuadByFour()
    {
        var indices = ParticleShaderResources.BuildIndices(3);

        Assert.Equal(
            new ushort[]
            {
                0, 2, 1, 1, 2, 3,
                4, 6, 5, 5, 6, 7,
                8, 10, 9, 9, 10, 11,
            },
            indices);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(64)]
    public void BuildIndicesLengthIsSixPerParticle(int maxParticles)
    {
        var indices = ParticleShaderResources.BuildIndices(maxParticles);

        Assert.Equal(maxParticles * 6, indices.Length);
    }

    [GraphicsFact]
    public void SameCapacityReturnsSameBufferAndDifferentCapacityDiffers()
    {
        using var device = GraphicsDeviceUtility.CreateGraphicsDevice(null, null);
        var factory = device.ResourceFactory;
        using var target = factory.CreateTexture(TextureDescription.Texture2D(
            8, 8, 1, 1, PixelFormat.R32_G32_B32_A32_Float, TextureUsage.RenderTarget));
        using var framebuffer = factory.CreateFramebuffer(new FramebufferDescription(null, target));
        using var store = new ShaderSetStore(device, framebuffer.OutputDescription);
        using var shader = new ParticleShaderResources(store);

        var first = shader.GetSharedIndexBuffer(3, out var firstIndices);
        var second = shader.GetSharedIndexBuffer(3, out var secondIndices);
        var other = shader.GetSharedIndexBuffer(5, out var otherIndices);

        Assert.Same(first, second);
        Assert.Equal(18u, firstIndices);
        Assert.Equal(firstIndices, secondIndices);
        Assert.NotSame(first, other);
        Assert.Equal(30u, otherIndices);
    }
}

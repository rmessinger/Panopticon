using System;
using System.Collections.Generic;
using System.Numerics;
using Panopticon.Graphics.Mathematics;
using Panopticon.Graphics.ParticleSystems;
using Panopticon.Rendering;
using Panopticon.Utilities.Extensions;
using Veldrid;

namespace Panopticon.Graphics.Shaders;

internal sealed class ParticleShaderResources : ShaderSetBase
{
    private readonly Pipeline _alphaPipeline;
    private readonly Pipeline _additivePipeline;
    private readonly Pipeline _sourceColorAdditivePipeline;

    private readonly ConstantBuffer<ParticleConstantsVS> _particleConstantsBufferIsGroundAlignedFalse;
    private readonly ConstantBuffer<ParticleConstantsVS> _particleConstantsBufferIsGroundAlignedTrue;

    private readonly Dictionary<ParticleMaterialKey, Material> _cachedMaterials = new();
    private readonly Dictionary<int, (DeviceBuffer Buffer, uint NumIndices)> _sharedIndexBuffers = new();

    public ParticleShaderResources(ShaderSetStore store)
        : base(store, "Particle", ParticleVertex.VertexDescriptor)
    {
        Pipeline CreatePipeline(in BlendStateDescription blendStateDescription)
        {
            return AddDisposable(
                store.GraphicsDevice.ResourceFactory.CreateGraphicsPipeline(
                    new GraphicsPipelineDescription(
                        blendStateDescription,
                        DepthStencilStateDescription.DepthOnlyLessEqualRead,
                        RasterizerStateDescriptionUtility.DefaultFrontIsCounterClockwise,
                        PrimitiveTopology.TriangleList,
                        Description,
                        ResourceLayouts,
                        store.OutputDescription)));
        }

        _alphaPipeline = CreatePipeline(BlendStateDescription.SingleAlphaBlend);
        _additivePipeline = CreatePipeline(BlendStateDescriptionUtility.SingleAdditiveBlendNoAlpha);
        _sourceColorAdditivePipeline = CreatePipeline(BlendStateDescriptionUtility.SingleSourceColorAdditiveBlend);

        ConstantBuffer<ParticleConstantsVS> CreateParticleConstantsBuffer(bool isGroundAligned)
        {
            var particleConstantsBufferVS = AddDisposable(new ConstantBuffer<ParticleConstantsVS>(store.GraphicsDevice));
            particleConstantsBufferVS.Value.IsGroundAligned = isGroundAligned;
            particleConstantsBufferVS.Update(store.GraphicsDevice);
            return particleConstantsBufferVS;
        }

        _particleConstantsBufferIsGroundAlignedFalse = CreateParticleConstantsBuffer(false);
        _particleConstantsBufferIsGroundAlignedTrue = CreateParticleConstantsBuffer(true);
    }

    public Material GetMaterial(FXParticleSystemTemplate template)
    {
        var key = new ParticleMaterialKey(
            template.Shader,
            template.IsGroundAligned,
            template.ParticleTexture.Value.Texture);

        if (!_cachedMaterials.TryGetValue(key, out var result))
        {
            var particleConstantsBuffer = template.IsGroundAligned
                ? _particleConstantsBufferIsGroundAlignedTrue
                : _particleConstantsBufferIsGroundAlignedFalse;

            var materialResourceSet = AddDisposable(
                GraphicsDevice.ResourceFactory.CreateResourceSet(
                    new ResourceSetDescription(
                        ResourceLayouts[2],
                        particleConstantsBuffer.Buffer,
                        template.ParticleTexture.Value.Texture,
                        GraphicsDevice.LinearSampler)));

            var pipeline = template.Shader switch
            {
                ParticleSystemShader.Alpha => _alphaPipeline,
                ParticleSystemShader.AlphaTest => _alphaPipeline, // TODO: Proper implementation
                ParticleSystemShader.Additive => _additivePipeline,
                ParticleSystemShader.SourceColorAdditive => _sourceColorAdditivePipeline,
                _ => throw new ArgumentOutOfRangeException(nameof(template)),
            };

            result = AddDisposable(
                new Material(
                    this,
                    pipeline,
                    materialResourceSet,
                    SurfaceType.Transparent));

            _cachedMaterials.Add(key, result);
        }

        return result;
    }

    /// <summary>
    /// Returns an index buffer shared by every particle system with the same particle capacity.
    /// The buffer is owned by this shader set and must not be disposed by callers.
    /// </summary>
    internal DeviceBuffer GetSharedIndexBuffer(int maxParticles, out uint numIndices)
    {
        if (!_sharedIndexBuffers.TryGetValue(maxParticles, out var entry))
        {
            var indices = BuildIndices(maxParticles);
            var buffer = AddDisposable(GraphicsDevice.CreateStaticBuffer(indices, BufferUsage.IndexBuffer));
            entry = (buffer, (uint)indices.Length);
            _sharedIndexBuffers.Add(maxParticles, entry);
        }

        numIndices = entry.NumIndices;
        return entry.Buffer;
    }

    internal static ushort[] BuildIndices(int maxParticles)
    {
        var numIndices = (uint)maxParticles * 2 * 3; // Two triangles per particle.
        var indices = new ushort[numIndices];
        var indexCounter = 0;
        for (ushort i = 0; i < maxParticles * 4; i += 4)
        {
            indices[indexCounter++] = (ushort)(i + 0);
            indices[indexCounter++] = (ushort)(i + 2);
            indices[indexCounter++] = (ushort)(i + 1);

            indices[indexCounter++] = (ushort)(i + 1);
            indices[indexCounter++] = (ushort)(i + 2);
            indices[indexCounter++] = (ushort)(i + 3);
        }

        return indices;
    }

    private readonly record struct ParticleMaterialKey(
        ParticleSystemShader Shader,
        bool IsGroundAligned,
        Texture Texture);

    internal struct ParticleVertex
    {
        public Vector3 Position;
        public float Size;
        public Vector3 Color;
        public float Alpha;
        public float AngleZ;

        public static readonly VertexLayoutDescription VertexDescriptor = new VertexLayoutDescription(
            new VertexElementDescription("POSITION", VertexElementSemantic.TextureCoordinate, VertexElementFormat.Float3),
            new VertexElementDescription("TEXCOORD", VertexElementSemantic.TextureCoordinate, VertexElementFormat.Float1),
            new VertexElementDescription("TEXCOORD", VertexElementSemantic.TextureCoordinate, VertexElementFormat.Float3),
            new VertexElementDescription("TEXCOORD", VertexElementSemantic.TextureCoordinate, VertexElementFormat.Float1),
            new VertexElementDescription("TEXCOORD", VertexElementSemantic.TextureCoordinate, VertexElementFormat.Float1));
    }

    private struct ParticleConstantsVS
    {
#pragma warning disable IDE1006, CS0169
        private readonly Vector3 _padding;
#pragma warning restore IDE1006, CS0169
        public Bool32 IsGroundAligned;
    }
}

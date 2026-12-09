using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Panopticon.Graphics.Mathematics;
using Panopticon.Rendering;
using Panopticon.Utilities.Extensions;
using Veldrid;
using Veldrid.ImageSharp;

namespace Panopticon.Graphics.Shaders;

internal sealed class FixedFunctionShaderResources : ShaderSetBase
{
    private readonly Dictionary<PipelineKey, Pipeline> _pipelineCache = new();
    private readonly Dictionary<PipelineKey, Pipeline> _singleSamplePipelineCache = new();
    private readonly Dictionary<PipelineKey, Pipeline> _instancedPipelineCache = new();
    private readonly Dictionary<MaterialKey, Material> _materialCache = new();
    private readonly Dictionary<MaterialConstantsType, DeviceBuffer> _materialConstantsBufferCache = new();
    private readonly Dictionary<MaterialConstantsKey, ResourceSet> _materialConstantsCache = new();

    private Sampler _worldSampler;

    /// <summary>Instanced shader set (B5-2); shares this family's material (set 2) layout.</summary>
    public readonly StandaloneShaderSet InstancedSet;

    public FixedFunctionShaderResources(
        ShaderSetStore store,
        Sampler worldSampler)
        : base(store, "FixedFunction", MeshShaderResources.MeshVertex.VertexDescriptors)
    {
        _worldSampler = worldSampler;

        InstancedSet = AddDisposable(new StandaloneShaderSet(
            store,
            "FixedFunctionInstanced",
            MeshShaderResources.MeshVertex.VertexDescriptors));
    }

    public Material GetCachedMaterial(
        FaceCullMode cullMode,
        bool depthWriteEnabled,
        ComparisonKind depthComparison,
        bool blendEnabled,
        BlendFactor sourceFactor,
        BlendFactor destinationColorFactor,
        BlendFactor destinationAlphaFactor,
        in MaterialConstantsType materialConstants,
        Texture texture0,
        Texture texture1,
        bool alphaTestCoverage = false)
    {
        var constants = materialConstants;

        if (alphaTestCoverage)
        {
            constants.Shading.AlphaTestCoverage = true;
        }

        DecodeAuthoredColours(ref constants);

        var pipelineKey = new PipelineKey(
            cullMode,
            depthWriteEnabled,
            depthComparison,
            blendEnabled,
            sourceFactor,
            destinationColorFactor,
            destinationAlphaFactor,
            alphaTestCoverage);

        var materialConstantsKey = new MaterialConstantsKey(
            constants,
            texture0,
            texture1);

        var materialKey = new MaterialKey(
            pipelineKey,
            materialConstantsKey);

        if (!_materialCache.TryGetValue(materialKey, out var result))
        {
            var pipeline = GetCachedPipeline(pipelineKey, _pipelineCache, Store.OutputDescription);

            var singleSamplePipeline = Store.OutputDescription.SampleCount == TextureSampleCount.Count1
                ? pipeline
                : GetCachedPipeline(pipelineKey, _singleSamplePipelineCache, Store.SingleSampleOutputDescription);

            var materialResourceSet = GetCachedMaterialResourceSet(materialConstantsKey);

            // B5-2: opaque materials get an instanced pipeline variant; blended materials
            // render order-dependent and stay per-item.
            var instancedPipeline = blendEnabled
                ? null
                : GetCachedInstancedPipeline(pipelineKey);

            result = AddDisposable(
                new Material(
                    this,
                    pipeline,
                    singleSamplePipeline,
                    materialResourceSet,
                    blendEnabled ? SurfaceType.Transparent : SurfaceType.Opaque,
                    instancedPipeline,
                    instancedPipeline is null ? null : InstancedSet.ResourceLayouts[3]));

            _materialCache.Add(materialKey, result);
        }

        return result;
    }

    private void DecodeAuthoredColours(ref MaterialConstantsType constants)
    {
        if (Store.LinearColourSpace)
        {
            // Authored colours are sRGB-encoded; decode once at this upload boundary (WI-G6-02).
            constants.Material.Ambient = SrgbTransfer.ToLinear(constants.Material.Ambient);
            constants.Material.Diffuse = SrgbTransfer.ToLinear(constants.Material.Diffuse);
            constants.Material.Specular = SrgbTransfer.ToLinear(constants.Material.Specular);
            constants.Material.Emissive = SrgbTransfer.ToLinear(constants.Material.Emissive);
        }
    }

    /// <summary>Per-map textures must not enter game-lifetime caches, whose keys retain texture instances and whose sampler rebuild rebinds every cached set.</summary>
    internal TransientFixedFunctionMaterial CreateTransientMaterial(
        FaceCullMode cullMode, bool depthWriteEnabled, ComparisonKind depthComparison, bool blendEnabled,
        BlendFactor sourceFactor, BlendFactor destinationColorFactor, BlendFactor destinationAlphaFactor,
        in MaterialConstantsType materialConstants, Texture texture0, Texture texture1)
    {
        var constants = materialConstants;
        DecodeAuthoredColours(ref constants);
        var key = new PipelineKey(cullMode, depthWriteEnabled, depthComparison, blendEnabled,
            sourceFactor, destinationColorFactor, destinationAlphaFactor, false);
        var pipeline = GetCachedPipeline(key, _pipelineCache, Store.OutputDescription);
        var singleSamplePipeline = Store.OutputDescription.SampleCount == TextureSampleCount.Count1
            ? pipeline
            : GetCachedPipeline(key, _singleSamplePipelineCache, Store.SingleSampleOutputDescription);
        return new TransientFixedFunctionMaterial(this, pipeline, singleSamplePipeline, MaterialResourceLayout,
            GetCachedMaterialConstantsBuffer(constants), texture0, texture1, _worldSampler, blendEnabled);
    }

    private Pipeline GetCachedInstancedPipeline(in PipelineKey pipelineKey)
    {
        if (!_instancedPipelineCache.TryGetValue(pipelineKey, out var result))
        {
            var blendState = CreateBlendState(pipelineKey);
            var depthState = CreateDepthState(pipelineKey);
            var rasterizerState = CreateRasterizerState(pipelineKey);

            _instancedPipelineCache.Add(pipelineKey, result = AddDisposable(GraphicsDevice.ResourceFactory.CreateGraphicsPipeline(
                new GraphicsPipelineDescription(
                    blendState,
                    depthState,
                    rasterizerState,
                    PrimitiveTopology.TriangleList,
                    InstancedSet.Description,
                    InstancedSet.ResourceLayouts,
                    Store.OutputDescription))));
        }

        return result;
    }

    private Pipeline GetCachedPipeline(
        in PipelineKey pipelineKey,
        Dictionary<PipelineKey, Pipeline> cache,
        OutputDescription outputs)
    {
        if (!cache.TryGetValue(pipelineKey, out var result))
        {
            cache.Add(pipelineKey, result = AddDisposable(GraphicsDevice.ResourceFactory.CreateGraphicsPipeline(
                new GraphicsPipelineDescription(
                    CreateBlendState(pipelineKey),
                    CreateDepthState(pipelineKey),
                    CreateRasterizerState(pipelineKey),
                    PrimitiveTopology.TriangleList,
                    Description,
                    ResourceLayouts,
                    outputs))));
        }

        return result;
    }

    private static BlendStateDescription CreateBlendState(in PipelineKey pipelineKey)
    {
        return new BlendStateDescription(
            RgbaFloat.White,
            pipelineKey.AlphaToCoverage,
            new BlendAttachmentDescription(
                pipelineKey.BlendEnabled,
                pipelineKey.SourceFactor,
                pipelineKey.DestinationColorFactor,
                BlendFunction.Add,
                pipelineKey.SourceFactor,
                pipelineKey.DestinationAlphaFactor,
                BlendFunction.Add));
    }

    private static DepthStencilStateDescription CreateDepthState(in PipelineKey pipelineKey)
    {
        var depthState = DepthStencilStateDescription.DepthOnlyLessEqual;
        depthState.DepthWriteEnabled = pipelineKey.DepthWriteEnabled;
        depthState.DepthComparison = pipelineKey.DepthComparison;
        return depthState;
    }

    private static RasterizerStateDescription CreateRasterizerState(in PipelineKey pipelineKey)
    {
        var rasterizerState = RasterizerStateDescriptionUtility.DefaultFrontIsCounterClockwise;
        rasterizerState.CullMode = pipelineKey.CullMode;
        return rasterizerState;
    }

    private ResourceSet GetCachedMaterialResourceSet(in MaterialConstantsKey key)
    {
        if (!_materialConstantsCache.TryGetValue(key, out var result))
        {
            var materialConstantsBuffer = GetCachedMaterialConstantsBuffer(key.MaterialConstants);

            result = AddDisposable(
                GraphicsDevice.ResourceFactory.CreateResourceSet(
                    new ResourceSetDescription(
                        MaterialResourceLayout,
                        materialConstantsBuffer,
                        key.Texture0,
                        key.Texture1,
                        _worldSampler)));

            _materialConstantsCache.Add(key, result);
        }

        return result;
    }

    /// <summary>
    /// Rebinds every cached material set to <paramref name="worldSampler"/> after a live
    /// anisotropy or mip bias change (WI-G7-02). Materials keep their identity; only the
    /// bound resource set is replaced.
    /// </summary>
    internal void RebuildWorldSamplerSets(Sampler worldSampler)
    {
        _worldSampler = worldSampler;

        foreach (var key in _materialConstantsCache.Keys.ToArray())
        {
            var oldSet = _materialConstantsCache[key];
            var newSet = AddDisposable(
                GraphicsDevice.ResourceFactory.CreateResourceSet(
                    new ResourceSetDescription(
                        MaterialResourceLayout,
                        GetCachedMaterialConstantsBuffer(key.MaterialConstants),
                        key.Texture0,
                        key.Texture1,
                        worldSampler)));
            _materialConstantsCache[key] = newSet;
            RemoveAndDispose(ref oldSet);
        }

        foreach (var (materialKey, material) in _materialCache)
        {
            material.UpdateMaterialResourceSet(_materialConstantsCache[materialKey.MaterialConstantsKey]);
        }
    }

    private DeviceBuffer GetCachedMaterialConstantsBuffer(in MaterialConstantsType key)
    {
        if (!_materialConstantsBufferCache.TryGetValue(key, out var result))
        {
            result = AddDisposable(GraphicsDevice.CreateStaticBuffer(key, BufferUsage.UniformBuffer));

            _materialConstantsBufferCache.Add(key, result);
        }

        return result;
    }

    private readonly record struct MaterialKey(
        PipelineKey PipelineKey,
        MaterialConstantsKey MaterialConstantsKey);

    private readonly record struct PipelineKey(
        FaceCullMode CullMode,
        bool DepthWriteEnabled,
        ComparisonKind DepthComparison,
        bool BlendEnabled,
        BlendFactor SourceFactor,
        BlendFactor DestinationColorFactor,
        BlendFactor DestinationAlphaFactor,
        bool AlphaToCoverage);

    private readonly record struct MaterialConstantsKey(
        MaterialConstantsType MaterialConstants,
        Texture Texture0,
        Texture Texture1);

    public enum TextureMappingType
    {
        Uv = 0,
        Environment = 1,
        LinearOffset = 2,
        Rotate = 3,
        SineLinearOffset = 4,
        StepLinearOffset = 5,
        Screen = 6,
        Scale = 7,
        Grid = 8,
        Random = 9,
        BumpEnv = 10,
        WsEnvironment = 11,
    }

    public struct TextureMapping : IEquatable<TextureMapping>
    {
        public TextureMappingType MappingType;

        public float Speed;
        public float Fps;
        public int Log2Width;

        public Vector2 UVPerSec;
        public Vector2 UVScale;
        public Vector2 UVCenter;
        public Vector2 UVAmplitude;
        public Vector2 UVFrequency;
        public Vector2 UVPhase;

        public Vector2 UVStep;
        public float StepsPerSecond;

#pragma warning disable IDE1006, CS0169
        private readonly float _Padding;
#pragma warning restore IDE1006, CS0169

        public override bool Equals(object obj)
        {
            return obj is TextureMapping mapping && Equals(mapping);
        }

        public bool Equals(TextureMapping other)
        {
            return
                MappingType == other.MappingType &&
                Speed == other.Speed &&
                Fps == other.Fps &&
                Log2Width == other.Log2Width &&
                UVPerSec.Equals(other.UVPerSec) &&
                UVScale.Equals(other.UVScale) &&
                UVCenter.Equals(other.UVCenter) &&
                UVAmplitude.Equals(other.UVAmplitude) &&
                UVFrequency.Equals(other.UVFrequency) &&
                UVPhase.Equals(other.UVPhase) &&
                UVStep.Equals(other.UVStep) &&
                StepsPerSecond == other.StepsPerSecond;
        }

        public override int GetHashCode()
        {
            var hash = new HashCode();
            hash.Add(MappingType);
            hash.Add(Speed);
            hash.Add(Fps);
            hash.Add(Log2Width);
            hash.Add(UVPerSec);
            hash.Add(UVScale);
            hash.Add(UVCenter);
            hash.Add(UVAmplitude);
            hash.Add(UVFrequency);
            hash.Add(UVPhase);
            hash.Add(UVStep);
            hash.Add(StepsPerSecond);
            return hash.ToHashCode();
        }
    }

    public struct VertexMaterial : IEquatable<VertexMaterial>
    {
        public Vector3 Ambient;

#pragma warning disable CS0169
        private readonly float _padding1;
#pragma warning restore CS0169

        public Vector3 Diffuse;

#pragma warning disable CS0169
        private readonly float _padding2;
#pragma warning restore CS0169

        public Vector3 Specular;
        public float Shininess;
        public Vector3 Emissive;
        public float Opacity;

        public TextureMapping TextureMappingStage0;
        public TextureMapping TextureMappingStage1;

        public override bool Equals(object obj)
        {
            return obj is VertexMaterial material && Equals(material);
        }

        public bool Equals(VertexMaterial other)
        {
            return
                Ambient.Equals(other.Ambient) &&
                Diffuse.Equals(other.Diffuse) &&
                Specular.Equals(other.Specular) &&
                Shininess == other.Shininess &&
                Emissive.Equals(other.Emissive) &&
                Opacity == other.Opacity &&
                TextureMappingStage0.Equals(other.TextureMappingStage0) &&
                TextureMappingStage1.Equals(other.TextureMappingStage1);
        }

        public override int GetHashCode()
        {
            return HashCode.Combine(
                Ambient,
                Diffuse,
                Specular,
                Shininess,
                Emissive,
                Opacity,
                TextureMappingStage0,
                TextureMappingStage1);
        }
    }

    public enum DiffuseLightingType
    {
        Disable = 0,
        Modulate = 1,
        Add = 2,
        BumpEnvMap = 3,
    }

    public enum SecondaryTextureBlend
    {
        Disable = 0,
        Detail = 1,
        Scale = 2,
        InvScale = 3,
        DetailBlend = 4,
        Add = 5
    }

    public struct ShadingConfiguration : IEquatable<ShadingConfiguration>
    {
        public DiffuseLightingType DiffuseLightingType;
        public Bool32 SpecularEnabled;
        public Bool32 TexturingEnabled;
        public SecondaryTextureBlend SecondaryTextureColorBlend;
        public SecondaryTextureBlend SecondaryTextureAlphaBlend;
        public Bool32 AlphaTest;
        public Bool32 AlphaTestCoverage;

#pragma warning disable CS0169
        private readonly Vector2 _padding;
#pragma warning restore CS0169

        public override bool Equals(object obj)
        {
            return obj is ShadingConfiguration configuration && Equals(configuration);
        }

        public bool Equals(ShadingConfiguration other)
        {
            return
                DiffuseLightingType == other.DiffuseLightingType &&
                SpecularEnabled.Equals(other.SpecularEnabled) &&
                TexturingEnabled.Equals(other.TexturingEnabled) &&
                SecondaryTextureColorBlend == other.SecondaryTextureColorBlend &&
                SecondaryTextureAlphaBlend == other.SecondaryTextureAlphaBlend &&
                AlphaTest.Equals(other.AlphaTest) &&
                AlphaTestCoverage.Equals(other.AlphaTestCoverage);
        }

        public override int GetHashCode()
        {
            return HashCode.Combine(
                DiffuseLightingType,
                SpecularEnabled,
                TexturingEnabled,
                SecondaryTextureColorBlend,
                SecondaryTextureAlphaBlend,
                AlphaTest,
                AlphaTestCoverage);
        }
    }

    public struct MaterialConstantsType : IEquatable<MaterialConstantsType>
    {
#pragma warning disable CS0169
        private readonly Vector3 _padding;
#pragma warning restore CS0169

        public int NumTextureStages;

        public VertexMaterial Material;
        public ShadingConfiguration Shading;

        public override bool Equals(object obj)
        {
            return obj is MaterialConstantsType type && Equals(type);
        }

        public bool Equals(MaterialConstantsType other)
        {
            return
                NumTextureStages == other.NumTextureStages &&
                Material.Equals(other.Material) &&
                Shading.Equals(other.Shading);
        }

        public override int GetHashCode()
        {
            return HashCode.Combine(
                NumTextureStages,
                Material,
                Shading);
        }
    }
}

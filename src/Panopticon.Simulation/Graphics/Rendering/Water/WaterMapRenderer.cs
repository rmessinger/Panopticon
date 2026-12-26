using System;
using System.Collections.Generic;
using System.Numerics;
using Panopticon.Content;
using Panopticon.Data.Map;
using Panopticon.Graphics.Shaders;
using Panopticon.Mathematics;
using Panopticon.Terrain;
using Veldrid;

namespace Panopticon.Graphics.Rendering.Water;

internal sealed class WaterMapRenderer : DisposableBase
{
    private ResourceSet _resourceSet;
    private WaterData _waterData;
    private WaterAreaCollection _waterAreas;

    internal float TransparentWaterDepth => _transparentWaterDepth;

    public Texture ReflectionMap => _waterData?.ReflectionMap;
    public Texture ReflectionDepthMap => _waterData?.ReflectionDepthMap;
    public Framebuffer ReflectionFramebuffer => _waterData?.ReflectionMapFramebuffer;

    public Texture RefractionMap => _waterData?.RefractionMap;
    public Texture RefractionDepthMap => _waterData?.RefractionDepthMap;
    public Framebuffer RefractionFramebuffer => _waterData?.RefractionMapFramebuffer;

    public ResourceSet ResourceSetForRendering => _resourceSet;

    private Dictionary<TimeOfDay, Texture> _waterTextureSet;
    private Dictionary<TimeOfDay, Vector2> _waterUvScrollSet;
    private Dictionary<TimeOfDay, ColorRgba> _waterDiffuseColorSet;
    private Dictionary<TimeOfDay, ColorRgba> _waterTransparentDiffuseColorSet;
    private readonly Texture _bumpTexture;

    private ConstantBuffer<GlobalShaderResources.WaterConstantsPS> _waterConstantsPSBuffer;
    private GlobalShaderResources.WaterConstantsPS _waterConstantsPS;

    private readonly WaterShaderResources _waterShaderResources;

    private Vector2 _uvOffset;

    private DeltaTimer _deltaTimer;

    private float _farPlaneDistance;
    private float _nearPlaneDistance;

    private bool _isRenderReflection;
    private bool _isRenderRefraction;

    private float _transparentWaterDepth;
    private float _transparentWaterMinOpacity;
    private readonly PixelFormat _colourFormat;

    private Sampler _worldSampler;

    private Texture _currentWaterTexture;

    public WaterMapRenderer(
        AssetStore assetStore,
        GraphicsLoadContext graphicsLoadContext,
        GraphicsDevice graphicsDevice,
        GlobalShaderResources globalShaderResources)
    {
        _waterShaderResources = graphicsLoadContext.ShaderResources.Water;

        _colourFormat = graphicsLoadContext.ShaderSetStore.OutputDescription.ColorAttachments[0].Format;

        _worldSampler = graphicsLoadContext.StandardGraphicsResources.WorldAnisoSampler;

        BuildWaterSets(assetStore.WaterSets);

        _bumpTexture = graphicsLoadContext.StandardGraphicsResources.SolidWhiteTexture;

        _waterConstantsPSBuffer = AddDisposable(new ConstantBuffer<GlobalShaderResources.WaterConstantsPS>(
            graphicsDevice,
            "WaterConstantsPS"));

        _uvOffset = Vector2.Zero;

        _transparentWaterDepth = assetStore.WaterTransparency.Current.TransparentWaterDepth;
        _transparentWaterMinOpacity = assetStore.WaterTransparency.Current.TransparentWaterMinOpacity;
    }

    private void BuildWaterSets(IEnumerable<WaterSet> sets)
    {
        _waterTextureSet = new Dictionary<TimeOfDay, Texture>();
        _waterUvScrollSet = new Dictionary<TimeOfDay, Vector2>();
        _waterDiffuseColorSet = new Dictionary<TimeOfDay, ColorRgba>();
        _waterTransparentDiffuseColorSet = new Dictionary<TimeOfDay, ColorRgba>();

        foreach (var waterSet in sets)
        {
            _waterTextureSet.Add(waterSet.TimeOfDay, waterSet.WaterTexture.Value.Texture);
            _waterUvScrollSet.Add(waterSet.TimeOfDay, new Vector2(waterSet.UScrollPerMS, waterSet.VScrollPerMS));
            _waterDiffuseColorSet.Add(waterSet.TimeOfDay, waterSet.DiffuseColor);
            _waterTransparentDiffuseColorSet.Add(waterSet.TimeOfDay, waterSet.TransparentDiffuseColor);
        }
    }

    private void UpdateTimer()
    {
        if (_deltaTimer == null)
        {
            _deltaTimer = new DeltaTimer();
            _deltaTimer.Start();
        }
        else
        {
            _deltaTimer.Update();
        }
    }

    private void CalculateUVOffset(TimeOfDay timeOfDay)
    {
        // UVScroll specifies the amount of pixels the texture moves per millisecond
        var deltaTime = (float)_deltaTimer.CurrentGameTime.DeltaTime.Milliseconds;
        var tex = _waterTextureSet[timeOfDay];
        var texSize = new Vector2(tex.Width, tex.Height);
        var uvScroll = _waterUvScrollSet[timeOfDay] * deltaTime / texSize;
        _uvOffset += uvScroll;

        if (_uvOffset.X >= 1)
        {
            _uvOffset.X %= 1;
        }

        if (_uvOffset.Y >= 1)
        {
            _uvOffset.Y %= 1;
        }
    }

    private void UpdateVariableBuffers(TimeOfDay timeOfDay)
    {
        _waterConstantsPS.UVOffset = _uvOffset;
        _waterConstantsPS.FarPlaneDistance = _farPlaneDistance;
        _waterConstantsPS.NearPlaneDistance = _nearPlaneDistance;
        _waterConstantsPS.IsRenderReflection = _isRenderReflection ? 1u : 0;
        _waterConstantsPS.IsRenderRefraction = _isRenderRefraction ? 1u : 0;
        _waterConstantsPS.TransparentWaterDepth = _transparentWaterDepth;
        _waterConstantsPS.TransparentWaterMinOpacity = _transparentWaterMinOpacity;
        _waterConstantsPS.DiffuseColor = _waterDiffuseColorSet[timeOfDay].ToColorRgbaF();
        _waterConstantsPS.TransparentDiffuseColor = _waterTransparentDiffuseColorSet[timeOfDay].ToColorRgbaF();
        _waterConstantsPSBuffer.Value = _waterConstantsPS;
    }

    public void RenderWaterShaders(
        IScene3D scene,
        GraphicsDevice graphicsDevice,
        CommandList commandList,
        Action<Framebuffer, Framebuffer> drawSceneCallback)
    {
        // The scene's water appearance: a host-resident map carries the host's sets, an independent map its own.
        if (!ReferenceEquals(_waterAreas, scene.WaterAreas) && scene.WaterAreas.WaterSets.Count > 0)
        {
            _waterAreas = scene.WaterAreas;

            BuildWaterSets(scene.WaterAreas.WaterSets);

            var transparency = scene.WaterAreas.WaterTransparency;
            _transparentWaterDepth = transparency?.TransparentWaterDepth ?? 0f;
            _transparentWaterMinOpacity = transparency?.TransparentWaterMinOpacity ?? 0f;

            if (_waterData != null)
            {
                RemoveAndDispose(ref _resourceSet);
                _currentWaterTexture = _waterTextureSet[scene.Lighting.TimeOfDay];
                _resourceSet = AddDisposable(CreateResourceSet(_currentWaterTexture));
            }
        }

        // TODO: Get bump texture from water area somehow
        //_bumpTexture = assetStore.Textures.GetByName(bumpTexName);

        var reflectionMapSize = scene.Waters.ReflectionMapSize;
        var refractionMapSize = scene.Waters.RefractionMapSize;

        _farPlaneDistance = scene.Camera.FarPlaneDistance;
        _nearPlaneDistance = scene.Camera.NearPlaneDistance;

        _isRenderReflection = scene.Waters.IsRenderReflection;
        _isRenderRefraction = scene.Waters.IsRenderRefraction;

        UpdateTimer();
        CalculateUVOffset(scene.Lighting.TimeOfDay);
        UpdateVariableBuffers(scene.Lighting.TimeOfDay);

        _waterConstantsPSBuffer.Update(commandList);

        if (_waterData != null && _waterData.ReflectionMap != null && _waterData.RefractionMap != null
            && (_waterData.ReflectionMapSize != reflectionMapSize
            || _waterData.RefractionMapSize != refractionMapSize))
        {
            RemoveAndDispose(ref _waterData);
            RemoveAndDispose(ref _resourceSet);
            _deltaTimer.Reset();
        }

        if (_waterData == null)
        {
            _waterData = AddDisposable(new WaterData(
                reflectionMapSize,
                refractionMapSize,
                _colourFormat,
                graphicsDevice));

            _currentWaterTexture = _waterTextureSet[scene.Lighting.TimeOfDay];

            _resourceSet = AddDisposable(CreateResourceSet(_currentWaterTexture));

        }

        // TODO: Fix soft edge water rendering when refraction is turned off
        if (!_isRenderReflection && !_isRenderRefraction)
        {
            drawSceneCallback(null, null);
        }
        else if (!_isRenderReflection)
        {
            drawSceneCallback(null, RefractionFramebuffer);
        }
        else if (!_isRenderRefraction)
        {
            drawSceneCallback(ReflectionFramebuffer, null);
        }
        else
        {
            drawSceneCallback(ReflectionFramebuffer, RefractionFramebuffer);
        }
    }

    /// <summary>
    /// Rebinds the water resource set to a new world sampler (WI-G7-02). No-op until the
    /// water maps exist; the next size change recreates the set anyway.
    /// </summary>
    public void ApplyWorldSampler(Sampler worldSampler)
    {
        _worldSampler = worldSampler;

        if (_waterData == null || _resourceSet == null)
        {
            return;
        }

        RemoveAndDispose(ref _resourceSet);
        _resourceSet = AddDisposable(CreateResourceSet(_currentWaterTexture));
    }

    private ResourceSet CreateResourceSet(Texture texture) => _waterShaderResources.GraphicsDevice.ResourceFactory.CreateResourceSet(
        new ResourceSetDescription(
            _waterShaderResources.WaterResourceLayout,
            _waterConstantsPSBuffer.Buffer,
            texture,
            _bumpTexture,
            _worldSampler,
            _waterData.ReflectionMap,
            _waterShaderResources.GraphicsDevice.LinearSampler,
            _waterData.RefractionMap,
            _waterShaderResources.GraphicsDevice.LinearSampler,
            _waterData.RefractionDepthMap));
}

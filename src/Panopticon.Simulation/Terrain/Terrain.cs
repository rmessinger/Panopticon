using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;
using Panopticon.Content;
using Panopticon.Content.Importing.MapSources;
using Panopticon.Content.Loaders;
using Panopticon.Data.Map;
using Panopticon.Data.Tga;
using Panopticon.Graphics;
using Panopticon.Graphics.Cameras;
using Panopticon.Graphics.Rendering.Water;
using Panopticon.Graphics.Shaders;
using Panopticon.IO;
using Panopticon.Logic.Object;
using Panopticon.Mathematics;
using Panopticon.Rendering;
using Panopticon.Terrain.Cdlod;
using Panopticon.Terrain.Decals;
using Panopticon.Terrain.Overlays;
using Panopticon.Utilities;
using Panopticon.Utilities.Extensions;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;
using SixLabors.ImageSharp.Processing.Processors.Transforms;
using Veldrid;
using Veldrid.ImageSharp;
using Rectangle = Panopticon.Mathematics.Rectangle;
using RectangleF = Panopticon.Mathematics.RectangleF;

namespace Panopticon.Terrain;

public sealed class Terrain : DisposableBase
{
    private static readonly NLog.Logger Logger = NLog.LogManager.GetCurrentClassLogger();

    public int PrefilteredTextureCount { get; private set; }
    public int MissingPrefilteredTextureCount { get; private set; }

    private readonly AssetLoadContext _loadContext;
    private readonly GraphicsDevice _graphicsDevice;

    private readonly TerrainDeformationLayer _deformation;

    private readonly Texture _exposureMask;

    private readonly ConstantBuffer<TerrainShaderResources.TerrainMaterialConstants> _materialConstantsBuffer;

    /// <summary>Inputs captured from material-set creation, for world-sampler rebuilds.</summary>
    private readonly record struct TerrainMaterialSetSources(
        DeviceBuffer MaterialConstantsBuffer,
        Texture TileDataTexture,
        DeviceBuffer CliffDetailsBuffer,
        DeviceBuffer TextureDetailsBuffer,
        Texture TextureArray,
        Texture MacroTexture,
        Texture CausticsTextures,
        Texture ExposureMask);

    private readonly TerrainMaterialSetSources? _materialSetSources;

    private readonly Material _material;
    private readonly TerrainPatchIndexBufferCache _indexBufferCache;

    private readonly RenderBucket _renderBucket;

    private readonly List<TerrainPatch> _patches = new();
    private int _patchColumns;

    internal const int PatchSize = 17;

    private const int StreamingPatchThreshold = 1024;
    private const int StreamingNodeCapacity = 4096;
    private const float StreamingErrorThresholdPixels = 2f;

    private readonly bool _streaming;
    private readonly CachedHeightRangeProvider _heightRangeProvider;
    private readonly CdlodQuadtree _quadtree;
    private readonly TerrainPatchStreamer _streamer;
    private readonly Dictionary<CdlodNode, int> _streamedBands = new();
    private CdlodSelection _streamedSelection;

    public readonly MapFile Map;

    public HeightMap HeightMap { get; }

    private const int MaxPendingRoadBounds = 64;

    private const string FallbackDirtTextureName = "DirtType1";

    private readonly TerrainDirtyRegionQueue _dirtyRegions;
    private readonly List<RectangleF> _pendingRoadBounds = new();

    internal int DirtyRegionCount => _dirtyRegions.Count;

    internal int PatchRebuildCount { get; private set; }

    internal int ExposureUploadCount { get; private set; }

    internal IReadOnlyList<TerrainPatch> Patches => _patches;

    internal int StreamedPatchesCreated => _streaming ? _streamer.CreatedTotal : 0;

    internal int ShadowDecalMeshBuildCount => _shadowDecalRenderer.MeshBuildCount;

    /// <summary>
    /// Raised from <see cref="Update"/> with the world bounds of patches whose heights changed since the
    /// last drain, so roads and other height-derived meshes rebuild outside the logic tick.
    /// </summary>
    internal event Action<IReadOnlyList<RectangleF>> RoadBoundsRefresh;

    internal bool[,] ImpassabilityOverride { get; set; }

    public TerrainDecalStore Decals { get; } = new();
    private readonly TerrainDecalRenderer _decalRenderer;
    private readonly TerrainOverlayRenderer _overlayRenderer;
    public ShadowDecalStore ShadowDecals { get; } = new();
    private readonly ShadowDecalRenderer _shadowDecalRenderer;
    private readonly HashSet<uint> _seenShadowDecals = new();
    internal int DecalMeshBuildCount => _decalRenderer.MeshBuildCount;
    internal int TerrainOverlayCount => _overlayRenderer?.OverlayCount ?? 0;
    internal int RenderedTerrainOverlayCount => _overlayRenderer?.RenderedOverlayCount ?? 0;
    internal int TerrainOverlayMeshBuildCount => _overlayRenderer?.MeshBuildCount ?? 0;

    private float _causticsIndex;

    private readonly bool _hasCaustics;

    private const uint NumOfCausticsAnimation = 32;

    internal readonly Texture CloudTexture;

    internal RadiusCursorDecals RadiusCursorDecals => _loadContext.ShaderResources.Global.RadiusCursorDecals;

    internal Terrain(MapFile mapFile, TerrainLogic terrainLogic, AssetLoadContext loadContext, RenderScene scene, ResolvedMapContent mapContent)
    {
        Map = mapFile;
        AddDisposeAction(Decals.Clear);
        AddDisposeAction(() => ShadowDecals.Clear());

        HeightMap = terrainLogic.HeightMap;
        _dirtyRegions = CreateDirtyRegionQueue(HeightMap);
        terrainLogic.HeightsChanged += OnHeightsChanged;
        AddDisposeAction(() => terrainLogic.HeightsChanged -= OnHeightsChanged);
        terrainLogic.ExposureChanged += OnExposureChanged;
        AddDisposeAction(() => terrainLogic.ExposureChanged -= OnExposureChanged);
        _deformation = terrainLogic.Deformation;

        _renderBucket = scene.CreateRenderBucket("Terrain", 0);

        _loadContext = loadContext;
        _graphicsDevice = loadContext.GraphicsDevice;

        _exposureMask = AddDisposable(CreateExposureMask(loadContext.GraphicsDevice, _deformation));
        loadContext.ShaderResources.Road.SetExposureMask(_exposureMask, ExposureMaskTransform(HeightMap, _deformation));

        _indexBufferCache = AddDisposable(new TerrainPatchIndexBufferCache(loadContext.GraphicsDevice));

        var tileDataTexture = AddDisposable(CreateTileDataTexture(
            loadContext.GraphicsDevice,
            mapFile,
            HeightMap));

        var cliffDetailsBuffer = AddDisposable(CreateCliffDetails(
            loadContext.GraphicsDevice,
            mapFile));

        CreateTextures(
            loadContext,
            mapFile.BlendTileData,
            mapContent,
            out var textureArray,
            out var textureDetails,
            out var dirtTextureIndex);

        var textureDetailsBuffer = AddDisposable(loadContext.GraphicsDevice.CreateStaticStructuredBuffer(textureDetails));

        _materialConstantsBuffer = AddDisposable(
            new ConstantBuffer<TerrainShaderResources.TerrainMaterialConstants>(
                loadContext.GraphicsDevice, "TerrainMaterialConstants"));
        _materialConstantsBuffer.Value = new TerrainShaderResources.TerrainMaterialConstants
        {
            MapBorderWidth = new Vector2(mapFile.HeightMapData.BorderWidth, mapFile.HeightMapData.BorderWidth) * HeightMap.HorizontalScale,
            MapSize = new Vector2(mapFile.HeightMapData.Width, mapFile.HeightMapData.Height) * HeightMap.HorizontalScale,
            IsMacroTextureStretched = mapFile.EnvironmentData?.IsMacroTextureStretched ?? false,
            MaskSize = new Vector2(_deformation.ExposureWidth, _deformation.ExposureHeight),
            DirtTextureIndex = (uint)dirtTextureIndex,
            DirtCellSize = textureDetails[dirtTextureIndex].CellSize
        };
        _materialConstantsBuffer.Update(loadContext.GraphicsDevice);

        var macroTexture = mapContent.MacroTexture?.Texture ?? loadContext.StandardGraphicsResources.SolidWhiteTexture;

        var causticsTextures = mapContent.Caustics is { } caustics ? BuildCausticsTextureArray(caustics) : CreateEmptyCausticsArray();
        _hasCaustics = mapContent.Caustics is not null;

        var cliffDetailsSetBuffer = cliffDetailsBuffer
            ?? loadContext.StandardGraphicsResources.GetNullStructuredBuffer(TerrainShaderResources.CliffInfo.Size);

        var materialResourceSet = AddDisposable(loadContext.ShaderResources.Terrain.CreateMaterialResourceSet(
            _materialConstantsBuffer.Buffer,
            tileDataTexture,
            cliffDetailsSetBuffer,
            textureDetailsBuffer,
            textureArray,
            macroTexture,
            causticsTextures,
            loadContext.StandardGraphicsResources.WorldAnisoSampler,
            _exposureMask));

        _materialSetSources = new TerrainMaterialSetSources(
            _materialConstantsBuffer.Buffer,
            tileDataTexture,
            cliffDetailsSetBuffer,
            textureDetailsBuffer,
            textureArray,
            macroTexture,
            causticsTextures,
            _exposureMask);

        _material = AddDisposable(
            new Material(
                loadContext.ShaderResources.Terrain,
                loadContext.ShaderResources.Terrain.Pipeline,
                materialResourceSet,
                SurfaceType.Opaque));

        CloudTexture = mapContent.CloudTexture?.Texture ?? loadContext.StandardGraphicsResources.SolidWhiteTexture;

        _decalRenderer = AddDisposable(new TerrainDecalRenderer(loadContext, HeightMap, Decals, scene));
        _overlayRenderer = AddDisposable(new TerrainOverlayRenderer(
            loadContext,
            HeightMap,
            textureArray,
            textureDetails,
            macroTexture,
            mapFile.BlendTileData,
            mapFile.EnvironmentData?.IsMacroTextureStretched ?? false,
            mapFile.TerrainOverlays?.Overlays,
            scene));
        _shadowDecalRenderer = AddDisposable(new ShadowDecalRenderer(loadContext, HeightMap, ShadowDecals, scene));

        _streaming = RequiresStreaming(HeightMap);
        if (_streaming)
        {
            _heightRangeProvider = new CachedHeightRangeProvider(HeightMap);
            _quadtree = new CdlodQuadtree(
                HeightMap.Width,
                HeightMap.Height,
                _heightRangeProvider,
                StreamingNodeCapacity,
                StreamingErrorThresholdPixels);
            _streamer = AddDisposable(new TerrainPatchStreamer(CreateStreamedPatch, ReleaseStreamedPatch));
        }

        SetDrapeFootprints(Array.Empty<RectangleF>());
        OnHeightMapChanged();
    }

    /// <summary>
    /// Registers world-XY footprints that drape on the lattice (roads, water). Overlay footprints are
    /// always included. Nodes under a footprint refine to full resolution in the CDLOD selection.
    /// Each call replaces the previous footprint set. No-op when streaming is disabled.
    /// </summary>
    internal void SetDrapeFootprints(IEnumerable<RectangleF> worldBounds)
    {
        ArgumentNullException.ThrowIfNull(worldBounds);
        if (!_streaming)
        {
            return;
        }

        var latticeFootprints = worldBounds
            .Concat(_overlayRenderer.Footprints)
            .Select(ToLatticeFootprint)
            .ToList();

        _heightRangeProvider.SetDrapeCoverage(CdlodDrapeCoverage.Create(HeightMap.Width, HeightMap.Height, latticeFootprints));
        _hasStreamedSelectionCamera = false;
    }

    private RectangleF ToLatticeFootprint(RectangleF worldBounds)
    {
        var scale = HeightMap.HorizontalScale;
        var border = HeightMap.BorderWidth;

        return new RectangleF(
            (worldBounds.X / scale) + border,
            (worldBounds.Y / scale) + border,
            worldBounds.Width / scale,
            worldBounds.Height / scale);
    }

    public bool StreamingEnabled => _streaming;

    public int StreamedPatchCount => _streaming ? _streamer.ResidentCount : 0;

    public long StreamedVertexBytes => _streaming ? _streamer.ResidentVertexBytes : 0;

    private static bool RequiresStreaming(HeightMap heightMap)
    {
        const int tilesPerPatch = PatchSize - 1;
        var patchesX = ((long)heightMap.Width - 1 + tilesPerPatch - 1) / tilesPerPatch;
        var patchesY = ((long)heightMap.Height - 1 + tilesPerPatch - 1) / tilesPerPatch;
        return patchesX * patchesY > StreamingPatchThreshold;
    }

    /// <summary>
    /// Rebinds the terrain material to a new world sampler without recreating the terrain
    /// (WI-G7-02). The material identity stays stable for render lists.
    /// </summary>
    public void ApplyWorldSampler(Sampler worldSampler)
    {
        _decalRenderer.ApplyWorldSampler(worldSampler);
        _overlayRenderer.ApplyWorldSampler(worldSampler);
        if (_materialSetSources == null)
        {
            return;
        }

        var sources = _materialSetSources.Value;
        var oldSet = _material.MaterialResourceSet;

        _material.UpdateMaterialResourceSet(
            AddDisposable(_loadContext.ShaderResources.Terrain.CreateMaterialResourceSet(
                sources.MaterialConstantsBuffer,
                sources.TileDataTexture,
                sources.CliffDetailsBuffer,
                sources.TextureDetailsBuffer,
                sources.TextureArray,
                sources.MacroTexture,
                sources.CausticsTextures,
                worldSampler,
                sources.ExposureMask)));

        RemoveAndDispose(ref oldSet);
    }

    private int GetCausticsTextureIndex(in TimeInterval time)
    {
        var deltaTime = (float)time.DeltaTime.TotalSeconds;
        _causticsIndex += 10f * deltaTime;
        if (_causticsIndex >= NumOfCausticsAnimation)
        {
            _causticsIndex = 0;
        }

        return (int)_causticsIndex;
    }

    private Texture BuildCausticsTextureArray(IReadOnlyList<TextureAsset> textures)
    {
        var texture0 = textures[0].Texture;

        var result = AddDisposable(_graphicsDevice.ResourceFactory.CreateTexture(
            TextureDescription.Texture2D(
                texture0.Width,
                texture0.Height,
                texture0.MipLevels,
                (uint)textures.Count,
                texture0.Format,
                TextureUsage.Sampled)));

        var commandList = _graphicsDevice.ResourceFactory.CreateCommandList();
        commandList.Begin();

        for (var i = 0; i < textures.Count; i++)
        {
            for (var mipLevel = 0u; mipLevel < texture0.MipLevels; mipLevel++)
            {
                var mipSize = TextureMipMapData.CalculateMipSize(mipLevel, texture0.Width);

                commandList.CopyTexture(
                    textures[i].Texture,
                    0, 0, 0,
                    mipLevel,
                    0,
                    result,
                    0, 0, 0,
                    mipLevel,
                    (uint)i,
                    mipSize,
                    mipSize,
                    1,
                    1);
            }
        }

        commandList.End();

        _graphicsDevice.SubmitCommands(commandList);
        _graphicsDevice.DisposeWhenIdle(commandList);
        _graphicsDevice.WaitForIdle();

        return result;
    }

    // Bound when a map has no caustics; the shader never samples it because CausticTextureIndex stays -1.
    private Texture CreateEmptyCausticsArray()
    {
        var result = AddDisposable(_graphicsDevice.ResourceFactory.CreateTexture(
            TextureDescription.Texture2D(1, 1, 1, 1, PixelFormat.R8_G8_B8_A8_UNorm, TextureUsage.Sampled)));
        result.Name = "No caustics";
        return result;
    }

    public bool ImpassableAt(Vector3 worldPosition)
    {
        var mapCoords = HeightMap.GetTilePosition(worldPosition);
        if (!mapCoords.HasValue)
        {
            // we're outside of the map, so definitely impassable
            return true;
        }

        var (x, y) = mapCoords.Value;
        return (ImpassabilityOverride ?? Map.BlendTileData.Impassability)[x, y];
    }

    /// <summary>
    /// Adjusts the terrain height within the specified collider. Does not consider z-axis.
    /// </summary>
    internal void SetMaxHeight(in Collider collider, in float newHeight)
    {
        // set terrain underneath geometry
        var aaBounds = collider.AxisAlignedBoundingArea;
        var changed = false;
        var minX = int.MaxValue;
        var minY = int.MaxValue;
        var maxX = int.MinValue;
        var maxY = int.MinValue;

        // this seems like the easiest (read: laziest) way to pick up all the coordinates within the bounds?
        for (var x = (int)aaBounds.Left; x < aaBounds.Right; x++)
            for (var y = (int)aaBounds.Top; y < aaBounds.Bottom; y++) // top to bottom is correct
            {
                var testCoords = new Vector2(x, y);
                if (!collider.Contains(testCoords))
                {
                    continue;
                }

                // get current tile coords
                var tilePosition = HeightMap.GetTilePosition(testCoords); // z doesn't matter
                if (tilePosition == null)
                {
                    continue; // area is outside map bounds
                }

                var (tileX, tileY) = tilePosition.Value;
                var ceiling = Math.Max(0, (int)(newHeight / HeightMap.VerticalScale));
                if (HeightMap.GetElevation(tileX, tileY) <= ceiling)
                {
                    continue;
                }

                HeightMap.SetElevation(tileX, tileY, ceiling);
                changed = true;
                minX = Math.Min(minX, tileX);
                minY = Math.Min(minY, tileY);
                maxX = Math.Max(maxX, tileX);
                maxY = Math.Max(maxY, tileY);
            }

        if (!changed)
        {
            return;
        }

        HeightMap.RefreshNormalsInBoundedArea(minX, minY, maxX, maxY);
        OnHeightsChanged(new Rectangle(minX, minY, maxX - minX + 1, maxY - minY + 1));
    }

    /// <summary>
    /// Rebuilds terrain patches, decals, and streaming data within the bounding area
    /// after heights change outside gameplay (bridge clearance cuts). Internal so
    /// Scene3D can notify after the generated-bridge load-time cut.
    /// </summary>
    internal void OnHeightMapChanged(in RectangleF bounds)
    {
        InvalidateAndEnqueue(bounds, ToLatticeBounds(bounds));
    }

    internal void OnHeightsChanged(Rectangle latticeBounds)
    {
        var worldBounds = ToWorldBounds(latticeBounds);
        InvalidateAndEnqueue(worldBounds, latticeBounds);
        AddPendingRoadBounds(worldBounds);
    }

    /// <summary>
    /// Keeps the exact changed bounds for road refresh. Past <see cref="MaxPendingRoadBounds"/> entries the
    /// list collapses to one union, so headless hosts that never drain stay bounded.
    /// </summary>
    private void AddPendingRoadBounds(RectangleF worldBounds)
    {
        if (_pendingRoadBounds.Count >= MaxPendingRoadBounds)
        {
            var union = _pendingRoadBounds[0];
            foreach (var pending in _pendingRoadBounds)
            {
                union = Union(union, pending);
            }

            _pendingRoadBounds.Clear();
            _pendingRoadBounds.Add(union);
        }

        _pendingRoadBounds.Add(worldBounds);
    }

    private static RectangleF Union(RectangleF a, RectangleF b)
    {
        var left = MathF.Min(a.Left, b.Left);
        var top = MathF.Min(a.Top, b.Top);
        var right = MathF.Max(a.Right, b.Right);
        var bottom = MathF.Max(a.Bottom, b.Bottom);

        return new RectangleF(left, top, right - left, bottom - top);
    }

    private void InvalidateAndEnqueue(in RectangleF worldBounds, Rectangle latticeBounds)
    {
        _decalRenderer.Invalidate(worldBounds);
        _overlayRenderer?.Invalidate(worldBounds);
        _shadowDecalRenderer.Invalidate(worldBounds);
        if (_streaming)
        {
            _heightRangeProvider.Invalidate(latticeBounds);
        }

        _dirtyRegions.Enqueue(latticeBounds);
    }

    /// <summary>
    /// Rebuilds the queued patches without a budget. Load-time writers call this so the first frame
    /// shows the final heights; tests call it to observe rebuilt patches.
    /// </summary>
    internal void FlushDirtyRegions()
    {
        DrainDirtyRegions(Vector3.Zero, int.MaxValue);
        RefreshRoadBounds();
    }

    internal void OnHeightMapChanged()
    {
        _decalRenderer?.Invalidate();
        _overlayRenderer?.Invalidate();
        _shadowDecalRenderer.Invalidate();
        _dirtyRegions.Clear();
        _pendingRoadBounds.Clear();
        if (_streaming)
        {
            _heightRangeProvider.Clear();
            _streamer.Update(new CdlodSelection(Array.Empty<CdlodSelectedNode>()));
            _streamedSelection = null;
            return;
        }

        foreach (var patch in _patches)
        {
            patch.Dispose();
            RemoveToDispose(patch);

            _renderBucket.RemoveObject(patch);
        }

        _patches.Clear();

        CreatePatches();
    }

    private void CreatePatches()
    {
        const int numTilesPerPatch = PatchSize - 1;

        var heightMapWidthMinusOne = HeightMap.Width - 1;
        var numPatchesX = heightMapWidthMinusOne / numTilesPerPatch;
        if (heightMapWidthMinusOne % numTilesPerPatch != 0)
        {
            numPatchesX += 1;
        }

        var heightMapHeightMinusOne = HeightMap.Height - 1;
        var numPatchesY = heightMapHeightMinusOne / numTilesPerPatch;
        if (heightMapHeightMinusOne % numTilesPerPatch != 0)
        {
            numPatchesY += 1;
        }

        _patchColumns = numPatchesX;

        for (var y = 0; y < numPatchesY; y++)
        {
            for (var x = 0; x < numPatchesX; x++)
            {
                var patchX = x * numTilesPerPatch;
                var patchY = y * numTilesPerPatch;

                var patchBounds = new Rectangle(
                    patchX,
                    patchY,
                    Math.Min(PatchSize, HeightMap.Width - patchX),
                    Math.Min(PatchSize, HeightMap.Height - patchY));

                var patch = AddDisposable(
                    new TerrainPatch(
                        HeightMap,
                        patchBounds,
                        _graphicsDevice,
                        _indexBufferCache,
                        _material));

                _renderBucket.AddObject(patch);

                _patches.Add(patch);
            }
        }
    }

    private static TerrainDirtyRegionQueue CreateDirtyRegionQueue(HeightMap heightMap) =>
        new(heightMap.Width, heightMap.Height, HeightMap.HorizontalScale, heightMap.BorderWidth);

    private Rectangle ToLatticeBounds(in RectangleF worldBounds)
    {
        var border = (int)Map.HeightMapData.BorderWidth;
        var scale = HeightMap.HorizontalScale;

        var left = Math.Max(0, (int)MathF.Floor(worldBounds.Left / scale) + border - 1);
        var top = Math.Max(0, (int)MathF.Floor(worldBounds.Top / scale) + border - 1);
        var right = Math.Min(HeightMap.Width - 1, (int)MathF.Ceiling(worldBounds.Right / scale) + border + 1);
        var bottom = Math.Min(HeightMap.Height - 1, (int)MathF.Ceiling(worldBounds.Bottom / scale) + border + 1);

        return new Rectangle(left, top, Math.Max(0, right - left), Math.Max(0, bottom - top));
    }

    private RectangleF ToWorldBounds(Rectangle latticeBounds)
    {
        var scale = HeightMap.HorizontalScale;
        var border = HeightMap.BorderWidth;

        return new RectangleF(
            (latticeBounds.X - border) * scale,
            (latticeBounds.Y - border) * scale,
            latticeBounds.Width * scale,
            latticeBounds.Height * scale);
    }

    private void DrainDirtyRegions(Vector3 cameraPosition, int budget)
    {
        foreach (var coordinate in _dirtyRegions.Drain(cameraPosition, budget))
        {
            RebuildDirtyPatch(coordinate);
        }
    }

    private void RebuildDirtyPatch(TerrainPatchCoordinate coordinate)
    {
        if (_streaming)
        {
            _streamer.MarkStaleIntersecting(_dirtyRegions.LatticeBounds(coordinate), HeightMap.Width, HeightMap.Height);
            return;
        }

        RebuildResidentPatch(coordinate);
    }

    private void RebuildResidentPatch(TerrainPatchCoordinate coordinate)
    {
        var index = (coordinate.Y * _patchColumns) + coordinate.X;
        var patch = _patches[index];

        var replacement = AddDisposable(new TerrainPatch(HeightMap, patch.Bounds, _graphicsDevice,
            _indexBufferCache, patch.MaterialPass.ForwardPass));
        PatchRebuildCount++;

        _renderBucket.RemoveObject(patch);
        _renderBucket.AddObject(replacement);
        _patches[index] = replacement;

        RemoveToDispose(patch);
        _graphicsDevice.DisposeWhenIdle(patch);
    }

    private void RefreshRoadBounds()
    {
        if (_pendingRoadBounds.Count == 0)
        {
            return;
        }

        var changed = _pendingRoadBounds.ToArray();
        _pendingRoadBounds.Clear();
        RoadBoundsRefresh?.Invoke(changed);
    }

    private void UpdateStreamedPatches(Camera camera)
    {
        var border = (float)Map.HeightMapData.BorderWidth * HeightMap.HorizontalScale;

        var cdlodCamera = new CdlodCamera(
            camera.Position + new Vector3(border, border, 0),
            new BoundingFrustum(Matrix4x4.CreateTranslation(-border, -border, 0) * camera.BoundingFrustum.Matrix),
            0.5f * camera.ScreenSize.Y * camera.Projection.M22);

        var selection = _quadtree.Select(cdlodCamera, _streamedSelection);
        _streamedSelection = selection;

        _streamedBands.Clear();
        foreach (var item in selection.Nodes)
        {
            _streamedBands[item.Node] = TerrainPatchStreamer.QuantizeMorphBand(item.MorphFactor);
        }

        _streamer.Update(selection);
        _lastStreamedSelectionView = camera.View;
        _lastStreamedSelectionPosition = camera.Position;
        _hasStreamedSelectionCamera = true;
    }

    private Matrix4x4 _lastStreamedSelectionView;
    private Vector3 _lastStreamedSelectionPosition;
    private bool _hasStreamedSelectionCamera;

    internal void RefreshStreamedPatches(Camera camera)
    {
        if (!_streaming)
        {
            return;
        }

        if (_hasStreamedSelectionCamera
            && _lastStreamedSelectionView == camera.View
            && _lastStreamedSelectionPosition == camera.Position)
        {
            return;
        }

        UpdateStreamedPatches(camera);
    }

    private TerrainPatch CreateStreamedPatch(CdlodSelectedNode selected, int band)
    {
        var geometry = TerrainPatchGeometry.Build(
            HeightMap,
            selected.Node,
            TerrainPatchStreamer.QuantizeMorph(band),
            selected.CoarserEdges,
            edge => _streamedBands.TryGetValue(TerrainPatchGeometry.GetCoarseNeighbour(selected.Node, edge), out var neighbourBand)
                ? TerrainPatchStreamer.QuantizeMorph(neighbourBand)
                : (float?)null,
            HeightMap);

        var patch = new TerrainPatch(
            geometry,
            selected.Node.ClippedExtent(HeightMap.Width, HeightMap.Height),
            _graphicsDevice,
            _material);

        _renderBucket.AddObject(patch);
        _patches.Add(patch);

        return patch;
    }

    private void ReleaseStreamedPatch(TerrainPatch patch)
    {
        _renderBucket.RemoveObject(patch);
        _patches.Remove(patch);
        patch.Dispose();
    }

    private static Texture CreateTileDataTexture(
        GraphicsDevice graphicsDevice,
        MapFile mapFile,
        HeightMap heightMap)
    {
        var tileData = new uint[heightMap.Width * heightMap.Height * 4];

        var tileDataIndex = 0;
        for (var y = 0; y < heightMap.Height; y++)
        {
            for (var x = 0; x < heightMap.Width; x++)
            {
                var baseTextureIndex = (byte)mapFile.BlendTileData.TextureIndices[mapFile.BlendTileData.Tiles[x, y]].TextureIndex;

                var blendData1 = GetBlendData(mapFile, mapFile.BlendTileData.Blends[x, y], baseTextureIndex);
                var blendData2 = GetBlendData(mapFile, mapFile.BlendTileData.ThreeWayBlends[x, y], baseTextureIndex);

                uint packedTextureIndices = 0;
                packedTextureIndices |= baseTextureIndex;
                packedTextureIndices |= (uint)(blendData1.TextureIndex << 8);
                packedTextureIndices |= (uint)(blendData2.TextureIndex << 16);

                tileData[tileDataIndex++] = packedTextureIndices;

                var packedBlendInfo = 0u;
                packedBlendInfo |= blendData1.BlendDirection;
                packedBlendInfo |= (uint)(blendData1.Flags << 8);
                packedBlendInfo |= (uint)(blendData2.BlendDirection << 16);
                packedBlendInfo |= (uint)(blendData2.Flags << 24);

                tileData[tileDataIndex++] = packedBlendInfo;

                tileData[tileDataIndex++] = mapFile.BlendTileData.CliffTextures[x, y];

                tileData[tileDataIndex++] = 0;
            }
        }

        var textureIDsByteArray = new byte[tileData.Length * sizeof(float)];
        Buffer.BlockCopy(tileData, 0, textureIDsByteArray, 0, tileData.Length * sizeof(float));

        var rowPitch = (uint)heightMap.Width * sizeof(float) * 4;

        return graphicsDevice.CreateStaticTexture2D(
            (uint)heightMap.Width,
            (uint)heightMap.Height,
            1u,
            new TextureMipMapData(
                textureIDsByteArray,
                rowPitch,
                rowPitch * (uint)heightMap.Height,
                (uint)heightMap.Width,
                (uint)heightMap.Height),
            PixelFormat.R32_G32_B32_A32_UInt);
    }

    private static BlendData GetBlendData(
        MapFile mapFile,
        uint blendIndex,
        byte baseTextureIndex)
    {
        if (blendIndex > 0)
        {
            var blendDescription = mapFile.BlendTileData.BlendDescriptions[blendIndex - 1];
            var flipped = blendDescription.Flags.HasFlag(BlendFlags.Flipped);
            var flags = (byte)(flipped ? 1 : 0);
            if (blendDescription.TwoSided)
            {
                flags |= 2;
            }

            return new BlendData
            {
                TextureIndex = (byte)mapFile.BlendTileData.TextureIndices[(int)blendDescription.SecondaryTextureTile].TextureIndex,
                BlendDirection = (byte)blendDescription.BlendDirection,
                Flags = flags
            };
        }
        else
        {
            return new BlendData
            {
                TextureIndex = baseTextureIndex
            };
        }
    }

    private struct BlendData
    {
        public byte TextureIndex;
        public byte BlendDirection;
        public byte Flags;
    }

    private static DeviceBuffer CreateCliffDetails(
        GraphicsDevice graphicsDevice,
        MapFile mapFile)
    {
        var cliffDetails = new TerrainShaderResources.CliffInfo[mapFile.BlendTileData.CliffTextureMappings.Length];

        const int cliffScalingFactor = 64;
        for (var i = 0; i < cliffDetails.Length; i++)
        {
            var cliffMapping = mapFile.BlendTileData.CliffTextureMappings[i];
            cliffDetails[i] = new TerrainShaderResources.CliffInfo
            {
                BottomLeftUV = cliffMapping.BottomLeftCoords * cliffScalingFactor,
                BottomRightUV = cliffMapping.BottomRightCoords * cliffScalingFactor,
                TopLeftUV = cliffMapping.TopLeftCoords * cliffScalingFactor,
                TopRightUV = cliffMapping.TopRightCoords * cliffScalingFactor
            };
        }

        return cliffDetails.Length > 0
            ? graphicsDevice.CreateStaticStructuredBuffer(cliffDetails)
            : null;
    }

    /// <summary>Creates the whole-map dirt exposure mask; it stays resident for the map lifetime and is not streamed (B4a cost).</summary>
    private static Texture CreateExposureMask(GraphicsDevice graphicsDevice, TerrainDeformationLayer deformation)
    {
        var width = (uint)deformation.ExposureWidth;
        var height = (uint)deformation.ExposureHeight;

        var texture = graphicsDevice.ResourceFactory.CreateTexture(
            TextureDescription.Texture2D(
                width,
                height,
                1,
                1,
                PixelFormat.R8_UNorm,
                TextureUsage.Sampled));
        texture.Name = "TerrainExposureMask";

        graphicsDevice.UpdateTexture(texture, new byte[width * height], 0, 0, 0, width, height, 1, 0, 0);

        return texture;
    }

    private void OnExposureChanged(Rectangle texelBounds)
    {
        var data = new byte[texelBounds.Width * texelBounds.Height];
        _deformation.CopyExposure(texelBounds, data);
        _graphicsDevice.UpdateTexture(_exposureMask, data, (uint)texelBounds.X, (uint)texelBounds.Y, 0, (uint)texelBounds.Width, (uint)texelBounds.Height, 1, 0, 0);
        ExposureUploadCount++;
    }

    private static Vector4 ExposureMaskTransform(HeightMap heightMap, TerrainDeformationLayer deformation) =>
        new(
            4f / (HeightMap.HorizontalScale * deformation.ExposureWidth),
            4f / (HeightMap.HorizontalScale * deformation.ExposureHeight),
            (heightMap.BorderWidth * TerrainDeltaTile.ExposureTexelsPerCell) / (float)deformation.ExposureWidth,
            (heightMap.BorderWidth * TerrainDeltaTile.ExposureTexelsPerCell) / (float)deformation.ExposureHeight);

    private void CreateTextures(
        AssetLoadContext loadContext,
        BlendTileData blendTileData,
        ResolvedMapContent mapContent,
        out Texture textureArray,
        out TerrainShaderResources.TextureInfo[] textureDetails,
        out int dirtTextureIndex)
    {
        var graphicsDevice = loadContext.GraphicsDevice;
        var linearColourSpace = loadContext.ShaderResources.LinearColourSpace;

        dirtTextureIndex = Array.FindIndex(blendTileData.Textures, texture => texture.Name.Contains("dirt", StringComparison.OrdinalIgnoreCase));

        var combinedTextures = new List<(string Name, uint CellSize)>();
        foreach (var mapTexture in blendTileData.Textures)
        {
            combinedTextures.Add((mapTexture.Name, mapTexture.CellSize));
        }

        if (dirtTextureIndex >= 0)
        {
            Logger.Info($"Terrain dirt: map texture {blendTileData.Textures[dirtTextureIndex].Name}.");
        }
        else if (blendTileData.Textures.Length > 0)
        {
            var fallback = mapContent.FindTerrainTexture(FallbackDirtTextureName);
            if (fallback is not null)
            {
                dirtTextureIndex = combinedTextures.Count;
                combinedTextures.Add((FallbackDirtTextureName, blendTileData.Textures[0].CellSize));
                Logger.Info($"Terrain dirt: fallback {FallbackDirtTextureName} ({fallback.Definition.Texture}).");
            }
            else
            {
                dirtTextureIndex = 0;
                Logger.Warn("Terrain dirt: no dirt texture available; craters show no dirt.");
            }
        }
        else
        {
            dirtTextureIndex = 0;
        }

        var numTextures = (uint)combinedTextures.Count;

        var textureInfo = new (uint size, FileSystemEntry entry)[numTextures];
        var largestTextureSize = uint.MinValue;

        textureDetails = new TerrainShaderResources.TextureInfo[numTextures];

        for (var i = 0; i < numTextures; i++)
        {
            var resolved = mapContent.FindTerrainTexture(combinedTextures[i].Name);
            FileSystemEntry entry;
            if (resolved is not null)
            {
                var bytes = resolved.TgaBytes;
                entry = new FileSystemEntry(
                    loadContext.FileSystem,
                    Path.Combine("Art", "Terrain", resolved.Definition.Texture),
                    (uint)bytes.Length,
                    () => new MemoryStream(bytes, writable: false));
            }
            else
            {
                var terrainType = loadContext.AssetStore.TerrainTextures.GetByName(combinedTextures[i].Name);
                var texturePath = Path.Combine("Art", "Terrain", terrainType.Texture);
                entry = loadContext.FileSystem.GetFile(texturePath);
            }

            var size = (uint)TgaFile.GetSquareTextureSize(entry);

            textureInfo[i] = (size, entry);

            if (size > largestTextureSize)
            {
                largestTextureSize = size;
            }

            textureDetails[i] = new TerrainShaderResources.TextureInfo
            {
                TextureIndex = (uint)i,
                CellSize = combinedTextures[i].CellSize * 2
            };
        }

        textureArray = AddDisposable(graphicsDevice.ResourceFactory.CreateTexture(
            TextureDescription.Texture2D(
                largestTextureSize,
                largestTextureSize,
                TextureMipMapData.CalculateMipMapCount(largestTextureSize, largestTextureSize),
                numTextures,
                linearColourSpace ? PixelFormat.R8_G8_B8_A8_UNorm_SRgb : PixelFormat.R8_G8_B8_A8_UNorm,
                TextureUsage.Sampled)));

        var commandList = graphicsDevice.ResourceFactory.CreateCommandList();
        commandList.Begin();

        var texturesToDispose = new List<Texture>();
        var pack = new TerrainTexturePack(TerrainTexturePack.DefaultRoot);

        for (var i = 0u; i < numTextures; i++)
        {
            var imageSharpTexture = LoadTerrainTexture(loadContext, textureInfo[i].entry, (int)largestTextureSize, pack);
            try
            {
                var sourceTexture = CreateTextureViaStaging(
                    imageSharpTexture,
                    graphicsDevice,
                    graphicsDevice.ResourceFactory);

                texturesToDispose.Add(sourceTexture);

                for (var mipLevel = 0u; mipLevel < imageSharpTexture.MipLevels; mipLevel++)
                {
                    commandList.CopyTexture(
                        sourceTexture,
                        0, 0, 0,
                        mipLevel,
                        0,
                        textureArray,
                        0, 0, 0,
                        mipLevel,
                        i,
                        (uint)imageSharpTexture.Images[mipLevel].Width,
                        (uint)imageSharpTexture.Images[mipLevel].Height,
                        1,
                        1);
                }
            }
            finally
            {
                foreach (var image in imageSharpTexture.Images)
                {
                    image.Dispose();
                }
            }
        }

        commandList.End();

        graphicsDevice.SubmitCommands(commandList);

        foreach (var texture in texturesToDispose)
        {
            graphicsDevice.DisposeWhenIdle(texture);
        }

        graphicsDevice.DisposeWhenIdle(commandList);

        graphicsDevice.WaitForIdle();
        if (linearColourSpace && loadContext.StandardGraphicsResources.Settings.PrefilteredTerrainTextures)
        {
            Logger.Info($"Terrain mip data: {PrefilteredTextureCount} offline-prefiltered textures, {MissingPrefilteredTextureCount} generated fallbacks.");
        }
    }

    private ImageSharpTexture LoadTerrainTexture(AssetLoadContext loadContext, FileSystemEntry entry, int size, TerrainTexturePack pack)
    {
        var linear = loadContext.ShaderResources.LinearColourSpace;
        if (linear && loadContext.StandardGraphicsResources.Settings.PrefilteredTerrainTextures)
        {
            if (pack.TryLoad(entry, size, out var texture, out var reason))
            {
                PrefilteredTextureCount++;
                return texture;
            }

            MissingPrefilteredTextureCount++;
            if (MissingPrefilteredTextureCount == 1)
            {
                Logger.Warn($"Prefiltered terrain data unavailable; using original mip generation. Run TerrainTextureBake. {reason}");
            }
        }

        var tga = TgaFile.FromFileSystemEntry(entry);
        var image = Image.LoadPixelData<Rgba32>(TgaFile.ConvertPixelsToRgba8(tga, true), tga.Header.Width, tga.Header.Height);
        try
        {
            if (linear)
            {
                if (image.Width != size)
                {
                    var resized = LinearMipBuilder.ResizeLinear(image, size, size);
                    image.Dispose();
                    image = resized;
                }

                return new ImageSharpTexture(LinearMipBuilder.GenerateLinearMipmaps(image), srgb: true);
            }

            if (image.Width != size)
            {
                image.Mutate(x => x.Resize(size, size, LanczosResampler.Lanczos3));
            }

            return new ImageSharpTexture(image);
        }
        catch
        {
            image.Dispose();
            throw;
        }
    }

    private unsafe Texture CreateTextureViaStaging(ImageSharpTexture texture, GraphicsDevice gd, ResourceFactory factory)
    {
        var staging = factory.CreateTexture(
            TextureDescription.Texture2D(
                texture.Width,
                texture.Height,
                texture.MipLevels,
                1,
                PixelFormat.R8_G8_B8_A8_UNorm,
                TextureUsage.Staging));

        var cl = gd.ResourceFactory.CreateCommandList();
        cl.Begin();
        for (uint level = 0; level < texture.MipLevels; level++)
        {
            var image = texture.Images[level];
            if (!image.DangerousTryGetSinglePixelMemory(out var pixelSpan))
            {
                throw new InvalidOperationException("Unable to get image pixelspan.");
            }

            using (var pin = pixelSpan.Pin())
            {
                var map = gd.Map(staging, MapMode.Write, level);
                var rowWidth = (uint)(image.Width * 4);
                if (rowWidth == map.RowPitch)
                {
                    Unsafe.CopyBlock(map.Data.ToPointer(), pin.Pointer, (uint)(image.Width * image.Height * 4));
                }
                else
                {
                    for (uint y = 0; y < image.Height; y++)
                    {
                        var dstStart = (byte*)map.Data.ToPointer() + y * map.RowPitch;
                        var srcStart = (byte*)pin.Pointer + y * rowWidth;
                        Unsafe.CopyBlock(dstStart, srcStart, rowWidth);
                    }
                }

                gd.Unmap(staging, level);
            }
        }

        cl.End();

        gd.SubmitCommands(cl);
        gd.DisposeWhenIdle(cl);

        return staging;
    }

    public Vector3? Intersect(Ray ray)
    {
        if (_streaming)
        {
            return TerrainHeightfieldRay.Intersect(HeightMap, ray);
        }

        float? closestIntersection = null;

        foreach (var patch in _patches)
        {
            patch.Intersect(ray, ref closestIntersection);
        }

        if (closestIntersection == null)
        {
            return null;
        }

        return ray.Position + (ray.Direction * closestIntersection.Value);
    }

    public float? GetGroundHeight(Vector2 worldPosition)
    {
        var tilePosition = HeightMap.GetTilePosition(worldPosition);
        if (tilePosition == null)
        {
            return null;
        }

        var (x, y) = tilePosition.Value;
        return HeightMap.GetHeight(x, y);
    }

    internal void Update(WaterSettings waterSettings, in TimeInterval time, GraphicsSettings settings, Camera camera = null, bool gameDataShadowDecals = true)
    {
        DrainDirtyRegions(camera?.Position ?? Vector3.Zero, _dirtyRegions.MaxRebuildsPerFrame);
        RefreshRoadBounds();

        _decalRenderer.Update(settings);
        _overlayRenderer.Update();
        _shadowDecalRenderer.Update(settings, gameDataShadowDecals);
        RadiusCursorDecals.Update(time);

        _materialConstantsBuffer.Value.CausticTextureIndex = waterSettings.IsRenderCaustics && _hasCaustics
            ? GetCausticsTextureIndex(time)
            : -1;

        _materialConstantsBuffer.Update(_graphicsDevice);

        if (_streaming && camera != null)
        {
            UpdateStreamedPatches(camera);
        }
    }

    internal void BeginShadowDecalSync() => _seenShadowDecals.Clear();

    internal void RegisterShadowDecal(uint id, string texture, Vector2 center, Vector2 halfExtents)
    {
        _seenShadowDecals.Add(id);
        ShadowDecals.Set(id, texture, center, halfExtents);
    }

    internal void UpdateShadowDecals(GraphicsSettings settings, bool gameDataEnabled) =>
        _shadowDecalRenderer.Update(settings, gameDataEnabled);

    internal void EndShadowDecalSync()
    {
        foreach (var decal in ShadowDecals.Entries.Where(decal => !_seenShadowDecals.Contains(decal.Id)).ToArray())
        {
            ShadowDecals.Remove(decal.Id);
        }
    }

    internal void RemoveShadowDecal(uint id) => ShadowDecals.Remove(id);
}

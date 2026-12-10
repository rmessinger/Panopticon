using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Panopticon.Content.Importing.Maps;
using Panopticon.Content.Loaders;
using Panopticon.Data.Map;
using Panopticon.Graphics.Shaders;
using Panopticon.Mathematics;
using Panopticon.Rendering;
using Veldrid;

namespace Panopticon.Terrain.Overlays;

internal sealed class TerrainOverlayRenderer : DisposableBase
{
    private static readonly NLog.Logger Logger = NLog.LogManager.GetCurrentClassLogger();

    private readonly AssetLoadContext _context;
    private readonly HeightMap _heightMap;
    private readonly Texture _textureArray;
    private readonly TerrainShaderResources.TextureInfo[] _textureDetails;
    private readonly Texture _macroTexture;
    private readonly string[] _paletteNames;
    private readonly bool _macroTextureStretched;
    private readonly IReadOnlyList<TerrainOverlay> _overlays;
    private readonly RectangleF[] _overlayBounds;
    private readonly RenderBucket _bucket;
    private readonly List<TerrainOverlayRenderObject> _objects = new();
    private readonly HashSet<string> _unknownMaterials = new(StringComparer.Ordinal);
    private bool _dirty = true;

    internal int MeshBuildCount { get; private set; }

    /// <summary>Overlay entries in the map layer, including entries skipped for an unknown material.</summary>
    internal int OverlayCount => _overlays.Count;

    internal TerrainOverlayRenderer(
        AssetLoadContext context,
        HeightMap heightMap,
        Texture textureArray,
        TerrainShaderResources.TextureInfo[] textureDetails,
        Texture macroTexture,
        BlendTileData blendTileData,
        bool macroTextureStretched,
        IReadOnlyList<TerrainOverlay> overlays,
        RenderScene scene)
    {
        _context = context;
        _heightMap = heightMap;
        _textureArray = textureArray;
        _textureDetails = textureDetails;
        _macroTexture = macroTexture;
        _paletteNames = blendTileData.Textures.Select(texture => texture.Name).ToArray();
        _macroTextureStretched = macroTextureStretched;
        _overlays = overlays ?? Array.Empty<TerrainOverlay>();
        _overlayBounds = _overlays.Select(BoundsOf).ToArray();
        _bucket = scene.CreateRenderBucket("TerrainOverlays", 3);
    }

    internal void Invalidate() => _dirty = true;

    internal void Invalidate(RectangleF bounds)
    {
        for (var index = 0; index < _overlayBounds.Length; index++)
        {
            if (bounds.Intersects(_overlayBounds[index]))
            {
                _dirty = true;
                return;
            }
        }
    }

    internal void ApplyWorldSampler(Sampler sampler)
    {
        foreach (var renderObject in _objects)
        {
            renderObject.ApplyWorldSampler(sampler);
        }
    }

    internal void Update()
    {
        if (!_dirty)
        {
            return;
        }

        ClearObjects();

        var groups = new SortedDictionary<int, List<TerrainOverlayMesh>>();
        foreach (var overlay in _overlays)
        {
            var paletteIndex = ResolvePaletteIndex(overlay);
            if (paletteIndex < 0)
            {
                continue;
            }

            var mesh = TerrainOverlayMesher.Build(_heightMap, overlay);
            if (mesh.Indices.Length == 0)
            {
                continue;
            }

            if (!groups.TryGetValue(paletteIndex, out var meshes))
            {
                meshes = new List<TerrainOverlayMesh>();
                groups.Add(paletteIndex, meshes);
            }

            meshes.Add(mesh);
        }

        foreach (var (paletteIndex, meshes) in groups)
        {
            var renderObject = new TerrainOverlayRenderObject(
                _context,
                Merge(meshes),
                _textureArray,
                _macroTexture,
                CreateConstants(paletteIndex));
            _bucket.AddObject(renderObject);
            _objects.Add(renderObject);
        }

        _dirty = false;
        MeshBuildCount++;
    }

    private int ResolvePaletteIndex(TerrainOverlay overlay)
    {
        var index = Array.IndexOf(_paletteNames, overlay.Material);
        if (index < 0 && _unknownMaterials.Add(overlay.Material))
        {
            Logger.Warn($"Terrain overlay '{overlay.Id}' names palette material '{overlay.Material}', which is not in the blend palette; skipped.");
        }

        return index;
    }

    private TerrainOverlayShaderResources.TerrainOverlayConstants CreateConstants(int paletteIndex)
    {
        // HeightMap dimensions exclude the unrendered last row and column; the terrain's MapSize
        // uses the full height-map data, which is one larger in each direction.
        var scale = HeightMap.HorizontalScale;
        return new TerrainOverlayShaderResources.TerrainOverlayConstants
        {
            MapBorderWidth = new Vector2(_heightMap.BorderWidth * scale),
            MapSize = new Vector2((_heightMap.Width + 1) * scale, (_heightMap.Height + 1) * scale),
            TextureIndex = paletteIndex,
            CellSize = (int)_textureDetails[paletteIndex].CellSize,
            IsMacroTextureStretched = _macroTextureStretched ? 1 : 0,
            Padding0 = 0,
        };
    }

    private static TerrainOverlayMesh Merge(List<TerrainOverlayMesh> meshes)
    {
        if (meshes.Count == 1)
        {
            return meshes[0];
        }

        var vertices = new List<RoadShaderResources.RoadVertex>();
        var indices = new List<uint>();
        foreach (var mesh in meshes)
        {
            var offset = (uint)vertices.Count;
            vertices.AddRange(mesh.Vertices);
            indices.AddRange(mesh.Indices.Select(index => index + offset));
        }

        return new TerrainOverlayMesh(vertices.ToArray(), indices.ToArray());
    }

    private static RectangleF BoundsOf(TerrainOverlay overlay)
    {
        var rings = new List<IReadOnlyList<TerrainOverlayPosition>> { overlay.OuterRing };
        if (overlay.InnerRings is not null)
        {
            rings.AddRange(overlay.InnerRings);
        }

        var positions = rings.SelectMany(ring => ring).ToArray();
        if (positions.Length == 0)
        {
            return new RectangleF(0, 0, 0, 0);
        }

        var minX = positions.Min(position => position.X);
        var minY = positions.Min(position => position.Y);
        var maxX = positions.Max(position => position.X);
        var maxY = positions.Max(position => position.Y);
        return new RectangleF((float)minX, (float)minY, (float)(maxX - minX), (float)(maxY - minY));
    }

    private void ClearObjects()
    {
        foreach (var renderObject in _objects)
        {
            _bucket.RemoveObject(renderObject);
            _context.GraphicsDevice.DisposeWhenIdle(renderObject);
        }

        _objects.Clear();
    }

    protected override void Dispose(bool disposeManagedResources)
    {
        if (disposeManagedResources)
        {
            ClearObjects();
        }

        base.Dispose(disposeManagedResources);
    }
}

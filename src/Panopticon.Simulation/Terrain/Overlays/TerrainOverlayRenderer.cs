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
    private readonly string[] _textureNames;
    private readonly int[] _textureIndices;
    private readonly bool _macroTextureStretched;
    private readonly IReadOnlyList<TerrainOverlay> _overlays;
    private readonly RectangleF[] _overlayBounds;
    private readonly RenderBucket _bucket;
    private readonly List<TerrainOverlayRenderObject> _objects = new();
    private bool _dirty = true;

    internal int MeshBuildCount { get; private set; }

    /// <summary>Overlay entries in the map layer, including entries whose texture did not resolve.</summary>
    internal int OverlayCount => _overlays.Count;

    /// <summary>Overlay entries whose <see cref="TerrainOverlay.Texture"/> resolves to a layer of the map.</summary>
    internal int RenderedOverlayCount { get; }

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
        _textureNames = blendTileData.Textures.Select(texture => texture.Name).ToArray();
        _macroTextureStretched = macroTextureStretched;
        _overlays = overlays ?? Array.Empty<TerrainOverlay>();
        _overlayBounds = _overlays.Select(BoundsOf).ToArray();
        _textureIndices = ResolveTextureIndices();
        RenderedOverlayCount = _textureIndices.Count(index => index >= 0);
        _bucket = scene.CreateRenderBucket("TerrainOverlays", 3);
    }

    /// <summary>
    /// Returns the texture array layer of <paramref name="overlay"/>, or -1 when its texture is null or
    /// names no layer of <paramref name="textureNames"/>. Comparison is ordinal.
    /// </summary>
    internal static int ResolveTextureIndex(string[] textureNames, TerrainOverlay overlay)
    {
        ArgumentNullException.ThrowIfNull(textureNames);
        ArgumentNullException.ThrowIfNull(overlay);

        if (overlay.Texture is null)
        {
            return -1;
        }

        return Array.IndexOf(textureNames, overlay.Texture);
    }

    private int[] ResolveTextureIndices()
    {
        var indices = new int[_overlays.Count];
        var warned = new HashSet<string?>(StringComparer.Ordinal);

        for (var index = 0; index < _overlays.Count; index++)
        {
            var overlay = _overlays[index];
            indices[index] = ResolveTextureIndex(_textureNames, overlay);

            if (indices[index] < 0 && warned.Add(overlay.Texture))
            {
                Logger.Warn(overlay.Texture is null
                    ? $"Terrain overlay '{overlay.Id}' has no terrain texture; skipped."
                    : $"Terrain overlay '{overlay.Id}' names terrain texture '{overlay.Texture}', which is not in the map's blend textures; skipped.");
            }
        }

        return indices;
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

    /// <summary>World-XY bounds of overlays whose texture resolved, i.e. the overlays that are drawn.</summary>
    internal IEnumerable<RectangleF> Footprints
    {
        get
        {
            for (var index = 0; index < _overlayBounds.Length; index++)
            {
                if (_textureIndices[index] >= 0 && _overlays[index].OuterRing.Count > 0)
                {
                    yield return _overlayBounds[index];
                }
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
        for (var index = 0; index < _overlays.Count; index++)
        {
            var textureIndex = _textureIndices[index];
            if (textureIndex < 0)
            {
                continue;
            }

            var mesh = TerrainOverlayMesher.Build(_heightMap, _overlays[index]);
            if (mesh.Indices.Length == 0)
            {
                continue;
            }

            if (!groups.TryGetValue(textureIndex, out var meshes))
            {
                meshes = new List<TerrainOverlayMesh>();
                groups.Add(textureIndex, meshes);
            }

            meshes.Add(mesh);
        }

        foreach (var (textureIndex, meshes) in groups)
        {
            var renderObject = new TerrainOverlayRenderObject(
                _context,
                Merge(meshes),
                _textureArray,
                _macroTexture,
                CreateConstants(textureIndex));
            _bucket.AddObject(renderObject);
            _objects.Add(renderObject);
        }

        _dirty = false;
        MeshBuildCount++;
    }

    private TerrainOverlayShaderResources.TerrainOverlayConstants CreateConstants(int textureIndex)
    {
        // HeightMap dimensions exclude the unrendered last row and column; the terrain's MapSize
        // uses the full height-map data, which is one larger in each direction.
        var scale = HeightMap.HorizontalScale;
        return new TerrainOverlayShaderResources.TerrainOverlayConstants
        {
            MapBorderWidth = new Vector2(_heightMap.BorderWidth * scale),
            MapSize = new Vector2((_heightMap.Width + 1) * scale, (_heightMap.Height + 1) * scale),
            TextureIndex = textureIndex,
            CellSize = (int)_textureDetails[textureIndex].CellSize,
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

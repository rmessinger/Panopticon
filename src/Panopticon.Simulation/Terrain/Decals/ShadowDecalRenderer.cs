using System.Collections.Generic;
using System.Linq;
using Panopticon.Content.Loaders;
using Panopticon.Graphics;
using Panopticon.Mathematics;
using Panopticon.Rendering;

namespace Panopticon.Terrain.Decals;

internal sealed class ShadowDecalRenderer : DisposableBase
{
    private readonly AssetLoadContext _context;
    private readonly HeightMap _heightMap;
    private readonly ShadowDecalStore _store;
    private readonly RenderBucket _bucket;
    private readonly List<ShadowDecalRenderObject> _objects = new();
    private int _version = -1;
    private bool _dirty;

    internal int MeshBuildCount { get; private set; }

    internal ShadowDecalRenderer(AssetLoadContext context, HeightMap heightMap, ShadowDecalStore store, RenderScene scene)
    {
        _context = context;
        _heightMap = heightMap;
        _store = store;
        _bucket = scene.CreateRenderBucket("ShadowDecals", 4);
    }

    /// <summary>
    /// Rebuilds the shadow meshes on the next <see cref="Update"/> when any decal footprint intersects the changed world bounds.
    /// </summary>
    internal void Invalidate(RectangleF bounds)
    {
        var margin = HeightMap.HorizontalScale;
        foreach (var decal in _store.Entries)
        {
            var footprint = new RectangleF(
                decal.Center.X - decal.HalfExtents.X - margin,
                decal.Center.Y - decal.HalfExtents.Y - margin,
                (decal.HalfExtents.X * 2f) + (margin * 2f),
                (decal.HalfExtents.Y * 2f) + (margin * 2f));

            if (bounds.Intersects(footprint))
            {
                _dirty = true;
                return;
            }
        }
    }

    internal void Invalidate()
    {
        _dirty = true;
    }

    internal void Update(GraphicsSettings settings, bool gameDataEnabled)
    {
        _bucket.Visible = IsEnabled(settings, gameDataEnabled);
        if (!_bucket.Visible || (_version == _store.Version && !_dirty))
        {
            return;
        }

        ClearObjects();
        foreach (var group in _store.Entries.GroupBy(x => x.Texture))
        {
            var vertices = new List<Panopticon.Graphics.Shaders.RoadShaderResources.RoadVertex>();
            var indices = new List<uint>();
            foreach (var decal in group)
            {
                var mesh = TerrainDecalMesher.BuildShadow(_heightMap, decal.Center, decal.HalfExtents);
                var offset = (uint)vertices.Count;
                vertices.AddRange(mesh.Vertices);
                indices.AddRange(mesh.Indices.Select(index => index + offset));
            }

            if (indices.Count == 0)
            {
                continue;
            }

            var renderObject = new ShadowDecalRenderObject(_context, new TerrainDecalMesh(vertices.ToArray(), indices.ToArray()), group.Key);
            _bucket.AddObject(renderObject);
            _objects.Add(renderObject);
        }

        _version = _store.Version;
        _dirty = false;
        MeshBuildCount++;
    }

    internal static bool IsEnabled(GraphicsSettings settings, bool gameDataEnabled) =>
        settings.ShadowDecals && gameDataEnabled;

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

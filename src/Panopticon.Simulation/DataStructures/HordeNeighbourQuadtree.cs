#nullable enable

using System;
using System.Collections.Generic;
using Panopticon.Logic.Object;
using Panopticon.Mathematics;

namespace Panopticon.DataStructures;

/// <summary>
/// Quadtree decorator that keeps a <see cref="HordeNeighbourIndex"/> in step with the wrapped quadtree.
/// Queries are forwarded unchanged; the index is only read by horde queries.
/// </summary>
public sealed class HordeNeighbourQuadtree : IQuadtree<GameObject>
{
    private readonly Quadtree<GameObject> _quadtree;

    public HordeNeighbourQuadtree(Quadtree<GameObject> quadtree)
    {
        ArgumentNullException.ThrowIfNull(quadtree);

        _quadtree = quadtree;
        Index = new HordeNeighbourIndex(quadtree.Bounds);
    }

    public HordeNeighbourIndex Index { get; }

    public RectangleF Bounds => _quadtree.Bounds;

    public IEnumerable<GameObject> FindNearby(GameObject obj, Transform transform, float radius) =>
        _quadtree.FindNearby(obj, transform, radius);

    public IEnumerable<GameObject> FindNearby(GameObject obj, Transform transform, float radius, Predicate<GameObject> candidateFilter) =>
        _quadtree.FindNearby(obj, transform, radius, candidateFilter);

    public void FindNearbyInto(GameObject obj, Transform transform, float radius, Predicate<GameObject> candidateFilter, List<GameObject> results) =>
        _quadtree.FindNearbyInto(obj, transform, radius, candidateFilter, results);

    public IEnumerable<GameObject> FindIntersecting(in RectangleF bounds) => _quadtree.FindIntersecting(bounds);

    public IEnumerable<GameObject> FindIntersecting(GameObject searcher) => _quadtree.FindIntersecting(searcher);

    public IEnumerable<GameObject> FindIntersecting(in Collider collider, GameObject? searcher = null) =>
        _quadtree.FindIntersecting(collider, searcher!);

    public bool Insert(in GameObject item)
    {
        if (!_quadtree.Insert(item))
        {
            return false;
        }

        Index.Insert(item);
        return true;
    }

    public bool Remove(in GameObject item)
    {
        if (!_quadtree.Remove(item))
        {
            return false;
        }

        Index.Remove(item);
        return true;
    }

    public bool Update(in GameObject item)
    {
        Remove(item);
        return Insert(item);
    }
}

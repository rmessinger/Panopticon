using System;
using System.Collections.Generic;
using Panopticon.Logic.Object;
using Panopticon.Mathematics;

namespace Panopticon.DataStructures;

public interface IQuadtree<T> where T : class, ICollidable
{
    IEnumerable<T> FindNearby(T obj, Transform transform, float radius);
    IEnumerable<T> FindNearby(T obj, Transform transform, float radius, Predicate<T> candidateFilter);
    void FindNearbyInto(T obj, Transform transform, float radius, Predicate<T> candidateFilter, List<T> results);
    IEnumerable<T> FindIntersecting(in RectangleF bounds);
    IEnumerable<T> FindIntersecting(T searcher);
    IEnumerable<T> FindIntersecting(in Collider collider, T searcher = null);
    bool Insert(in T item);
    bool Remove(in T item);
    bool Update(in T item);
}

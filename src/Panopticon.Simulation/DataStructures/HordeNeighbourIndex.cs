#nullable enable

using System;
using System.Collections.Generic;
using System.Numerics;
using Panopticon.Logic;
using Panopticon.Logic.Object;
using Panopticon.Mathematics;

namespace Panopticon.DataStructures;

/// <summary>
/// Grid over the objects that own a <see cref="HordeUpdate"/>. Each entry copies the rough collider values read by
/// the quadtree predicate, so a query tests cell entries without dereferencing a GameObject per candidate.
/// Kept in step with the quadtree by <see cref="HordeNeighbourQuadtree"/>.
/// </summary>
public sealed class HordeNeighbourIndex
{
    internal const float CellSize = 8f;
    internal const float MaximumGridRadius = 32f;
    internal const int Unindexed = -1;
    internal const int Overflow = -2;

    // Absorbs float rounding in the cell arithmetic so a cell holding a match is never pruned.
    private const float Slack = 1f;
    private const int InitialCellCapacity = 4;
    private const byte AlliedState = 2;
    private const byte NotAlliedState = 1;

    private readonly RectangleF _bounds;
    private readonly float _originX;
    private readonly float _originY;
    private readonly int _columns;
    private readonly int _rows;
    private readonly HordeNeighbourCell[] _cells;
    private HordeNeighbourCell _overflow;
    private int _count;

    public HordeNeighbourIndex(RectangleF bounds)
    {
        _bounds = bounds;
        _originX = bounds.X;
        _originY = bounds.Y;
        _columns = Math.Max(1, (int)MathF.Ceiling(bounds.Width / CellSize));
        _rows = Math.Max(1, (int)MathF.Ceiling(bounds.Height / CellSize));
        _cells = new HordeNeighbourCell[_columns * _rows];
    }

    internal int Count => _count;

    internal void Insert(GameObject gameObject)
    {
        var horde = gameObject.HordeUpdate;
        if (horde == null || gameObject.RoughCollider == null)
        {
            return;
        }

        // The quadtree can report a second successful insert for an object it already holds.
        if (horde.IndexCell != Unindexed)
        {
            Update(gameObject);
            return;
        }

        Append(horde, CreateEntry(gameObject, horde));
        _count++;
    }

    internal bool Remove(GameObject gameObject)
    {
        var horde = gameObject.HordeUpdate;
        if (horde == null || horde.IndexCell == Unindexed)
        {
            return false;
        }

        ref var storage = ref StorageAt(horde.IndexCell);
        var entries = storage.Entries!;
        var slot = horde.IndexSlot;
        var removedRadius = entries[slot].Sphere.Radius;
        var last = storage.Count - 1;

        // Colliders may have changed since insertion, so the stored slot is the only location used.
        if (slot != last)
        {
            entries[slot] = entries[last];
            entries[slot].Horde.IndexSlot = slot;
        }

        entries[last] = default;
        storage.Count = last;
        if (removedRadius >= storage.MaxRadius)
        {
            RecomputeMaxRadius(ref storage);
        }

        horde.IndexCell = Unindexed;
        horde.IndexSlot = 0;
        _count--;
        return true;
    }

    internal void Update(GameObject gameObject)
    {
        var horde = gameObject.HordeUpdate;
        if (horde == null)
        {
            return;
        }

        if (gameObject.RoughCollider == null)
        {
            Remove(gameObject);
            return;
        }

        if (horde.IndexCell == Unindexed)
        {
            Insert(gameObject);
            return;
        }

        var entry = CreateEntry(gameObject, horde);
        var location = LocateStorage(entry.Sphere);
        if (location != horde.IndexCell)
        {
            Remove(gameObject);
            Append(horde, entry);
            _count++;
            return;
        }

        ref var storage = ref StorageAt(location);
        var entries = storage.Entries!;
        var oldRadius = entries[horde.IndexSlot].Sphere.Radius;
        entries[horde.IndexSlot] = entry;

        var radius = entry.Sphere.Radius;
        if (radius > storage.MaxRadius)
        {
            storage.MaxRadius = radius;
        }
        else if (oldRadius >= storage.MaxRadius)
        {
            RecomputeMaxRadius(ref storage);
        }
    }

    internal void SetOwner(GameObject gameObject)
    {
        var horde = gameObject.HordeUpdate;
        if (horde == null || horde.IndexCell == Unindexed)
        {
            return;
        }

        var owner = gameObject.Owner;
        ref var entry = ref StorageAt(horde.IndexCell).Entries![horde.IndexSlot];
        entry.Owner = owner;
        entry.OwnerId = owner?.Id ?? 0u;
    }

    internal HordeNeighbourEntry? GetEntry(GameObject gameObject)
    {
        var horde = gameObject.HordeUpdate;
        if (horde == null || horde.IndexCell == Unindexed)
        {
            return null;
        }

        return StorageAt(horde.IndexCell).Entries![horde.IndexSlot];
    }

    /// <summary>
    /// Fills <paramref name="results"/> with the horde modules that the quadtree query from <paramref name="searcher"/>
    /// would return and that pass the alliance and type filters of <paramref name="moduleData"/>.
    /// </summary>
    internal void FindNeighbours(GameObject searcher, HordeUpdateModuleData moduleData, float queryRadius, List<HordeUpdate> results)
    {
        results.Clear();

        // The quadtree query depends only on the searcher's transform and radius, never on its own colliders.
        var query = SphereCollider.QueryBounds(searcher.Transform, queryRadius);
        var center = query.Center.Vector2XY();
        if (!_bounds.Intersects(center, query.Radius))
        {
            return;
        }

        var reach = query.Radius + MaximumGridRadius + Slack;
        var minColumn = ColumnOf(center.X - reach);
        var maxColumn = ColumnOf(center.X + reach);
        var minRow = RowOf(center.Y - reach);
        var maxRow = RowOf(center.Y + reach);

        Span<byte> allianceState = stackalloc byte[Player.MaxPlayers];
        var state = new NeighbourQuery
        {
            Searcher = searcher,
            ModuleData = moduleData,
            SearcherOwner = searcher.Owner,
            Sphere = query,
            Center = center,
            RequestedRadius = queryRadius,
            Alliance = allianceState,
        };

        for (var row = minRow; row <= maxRow; row++)
        {
            for (var column = minColumn; column <= maxColumn; column++)
            {
                ref var cell = ref _cells[row * _columns + column];
                if (cell.Count == 0 || !CellWithin(column, row, center, query.Radius + cell.MaxRadius + Slack))
                {
                    continue;
                }

                ScanCell(ref cell, ref state, results);
            }
        }

        ScanCell(ref _overflow, ref state, results);
    }

    private static HordeNeighbourEntry CreateEntry(GameObject gameObject, HordeUpdate horde)
    {
        var rough = gameObject.RoughCollider;
        var owner = gameObject.Owner;
        var entry = new HordeNeighbourEntry
        {
            Sphere = rough.WorldBounds,
            Bounds = rough.AxisAlignedBoundingArea,
            Owner = owner,
            OwnerId = owner?.Id ?? 0u,
            Flags = ClassifyFlags(gameObject, rough),
            Definition = gameObject.Definition,
            Horde = horde,
            Object = gameObject,
        };

        if (entry.Flags == HordeNeighbourEntryFlags.Box)
        {
            entry.WorldBox = ((BoxCollider)rough).WorldAABox;
        }

        return entry;
    }

    private static HordeNeighbourEntryFlags ClassifyFlags(GameObject gameObject, Collider rough)
    {
        var colliders = gameObject.Colliders;
        if (colliders.Count != 1 || !ReferenceEquals(colliders[0], rough))
        {
            return HordeNeighbourEntryFlags.Slow;
        }

        var type = rough.GetType();
        if (type == typeof(SphereCollider))
        {
            return HordeNeighbourEntryFlags.None;
        }

        return type == typeof(BoxCollider) || type == typeof(CylinderCollider)
            ? HordeNeighbourEntryFlags.Box
            : HordeNeighbourEntryFlags.Slow;
    }

    private void Append(HordeUpdate horde, HordeNeighbourEntry entry)
    {
        var location = LocateStorage(entry.Sphere);
        horde.IndexSlot = AppendTo(ref StorageAt(location), entry);
        horde.IndexCell = location;
    }

    private static int AppendTo(ref HordeNeighbourCell cell, HordeNeighbourEntry entry)
    {
        var entries = cell.Entries;
        if (entries == null)
        {
            entries = new HordeNeighbourEntry[InitialCellCapacity];
        }
        else if (cell.Count == entries.Length)
        {
            Array.Resize(ref entries, entries.Length * 2);
        }

        var slot = cell.Count;
        entries[slot] = entry;
        cell.Entries = entries;
        cell.Count = slot + 1;
        cell.MaxRadius = Math.Max(cell.MaxRadius, entry.Sphere.Radius);
        return slot;
    }

    private static void RecomputeMaxRadius(ref HordeNeighbourCell cell)
    {
        var max = 0f;
        var entries = cell.Entries!;
        for (var i = 0; i < cell.Count; i++)
        {
            max = Math.Max(max, entries[i].Sphere.Radius);
        }

        cell.MaxRadius = max;
    }

    private ref HordeNeighbourCell StorageAt(int location)
    {
        if (location == Overflow)
        {
            return ref _overflow;
        }

        return ref _cells[location];
    }

    private int LocateStorage(in BoundingSphere sphere)
    {
        if (sphere.Radius > MaximumGridRadius)
        {
            return Overflow;
        }

        return ColumnOf(sphere.Center.X) + RowOf(sphere.Center.Y) * _columns;
    }

    private int ColumnOf(float x) => Math.Clamp((int)MathF.Floor((x - _originX) / CellSize), 0, _columns - 1);

    private int RowOf(float y) => Math.Clamp((int)MathF.Floor((y - _originY) / CellSize), 0, _rows - 1);

    // Edge cells extend outward, because clamped entries can lie beyond the grid.
    private bool CellWithin(int column, int row, Vector2 center, float reach)
    {
        var minX = column == 0 ? float.NegativeInfinity : _originX + column * CellSize;
        var maxX = column == _columns - 1 ? float.PositiveInfinity : _originX + (column + 1) * CellSize;
        var minY = row == 0 ? float.NegativeInfinity : _originY + row * CellSize;
        var maxY = row == _rows - 1 ? float.PositiveInfinity : _originY + (row + 1) * CellSize;

        var dx = MathF.Max(0f, MathF.Max(minX - center.X, center.X - maxX));
        var dy = MathF.Max(0f, MathF.Max(minY - center.Y, center.Y - maxY));
        return dx * dx + dy * dy <= reach * reach;
    }

    private static void ScanCell(ref HordeNeighbourCell cell, ref NeighbourQuery query, List<HordeUpdate> results)
    {
        if (cell.Count == 0)
        {
            return;
        }

        var entries = cell.Entries!;
        for (var i = 0; i < cell.Count; i++)
        {
            ref var entry = ref entries[i];
            if (IsMatch(ref entry, ref query))
            {
                results.Add(entry.Horde);
            }
        }
    }

    private static bool IsMatch(ref HordeNeighbourEntry entry, ref NeighbourQuery query)
    {
        return !ReferenceEquals(entry.Object, query.Searcher)
            && IsNearby(ref entry, ref query)
            && MatchesAllianceFor(ref entry, ref query)
            && MatchesTypeFor(ref entry, ref query);
    }

    // Mirrors Quadtree.IsMatch and CollidesPrecise for a query made with hasToCollideWithSearcher false:
    // the rough AABB must meet the query circle, the rough collider must meet it in 3D, and some collider
    // must meet it in 2D.
    private static bool IsNearby(ref HordeNeighbourEntry entry, ref NeighbourQuery query)
    {
        if (entry.Flags == HordeNeighbourEntryFlags.Slow)
        {
            return IsNearbySlow(ref entry, ref query);
        }

        if (!BoundsIntersectsCircle(entry.Bounds, query.Center, query.Sphere.Radius))
        {
            return false;
        }

        if (!SphereCollider.RoughCirclesTouch(query.Sphere, entry.Sphere, false))
        {
            return false;
        }

        if (entry.Flags == HordeNeighbourEntryFlags.Box && !query.Sphere.Intersects(entry.WorldBox))
        {
            return false;
        }

        return SphereCollider.RoughCirclesTouch(query.Sphere, entry.Sphere, true);
    }

    // Hot path for IsNearby's rough-AABB check, mirroring RectangleF.Intersects(Vector2, float) operation for
    // operation up to the corner branch. There, MathF.Pow(x, 2) becomes multiplication only outside a
    // conservative rounding band that exceeds the few-ULP difference between the two forms; inside the band,
    // for negative radius or dimensions, and for non-finite values, the exact original implementation decides.
    internal static bool BoundsIntersectsCircle(in RectangleF bounds, Vector2 center, float radius)
    {
        var halfWidth = bounds.Width / 2.0f;
        var halfHeight = bounds.Height / 2.0f;

        var circleDistanceX = MathF.Abs(center.X - (bounds.X + halfWidth));
        var circleDistanceY = MathF.Abs(center.Y - (bounds.Y + halfHeight));

        if (circleDistanceX > halfWidth + radius ||
            circleDistanceY > halfHeight + radius)
        {
            return false;
        }

        if (circleDistanceX <= halfWidth ||
            circleDistanceY <= halfHeight)
        {
            return true;
        }

        var dx = circleDistanceX - halfWidth;
        var dy = circleDistanceY - halfHeight;
        var cornerSquared = dx * dx + dy * dy;
        var radiusSquared = radius * radius;

        // Both squares are finite here, so the delta subtraction cannot overflow; the band scale is
        // max(1, |cornerSquared|, |radiusSquared|) * 1e-6, far above the observed pow/multiplication difference.
        if (radius >= 0f
            && bounds.Width >= 0f
            && bounds.Height >= 0f
            && float.IsFinite(cornerSquared)
            && float.IsFinite(radiusSquared))
        {
            var band = MathF.Max(1f, MathF.Max(MathF.Abs(cornerSquared), MathF.Abs(radiusSquared))) * 1e-6f;
            if (MathF.Abs(cornerSquared - radiusSquared) > band)
            {
                return cornerSquared <= radiusSquared;
            }
        }

        return bounds.Intersects(center, radius);
    }

    private static bool IsNearbySlow(ref HordeNeighbourEntry entry, ref NeighbourQuery query)
    {
        // Built from the same transform and radius as the quadtree query, and only when a slow candidate appears.
        query.SlowCollider ??= new SphereCollider(query.Searcher.Transform, query.RequestedRadius);
        var collider = query.SlowCollider;
        var candidate = entry.Object;
        var rough = candidate.RoughCollider;
        if (!collider.Intersects(rough.AxisAlignedBoundingArea) || !collider.Intersects(rough, false))
        {
            return false;
        }

        foreach (var other in candidate.Colliders)
        {
            if (collider.Intersects(other, true))
            {
                return true;
            }
        }

        return false;
    }

    private static bool MatchesAllianceFor(ref HordeNeighbourEntry entry, ref NeighbourQuery query)
    {
        if (!query.ModuleData.AlliesOnly)
        {
            return true;
        }

        var owner = entry.Owner;
        var searcherOwner = query.SearcherOwner;
        if (owner == searcherOwner)
        {
            return true;
        }

        // Null owners and ids outside the table take the exact HordeUpdate rule, including its failure modes.
        if (owner == null || searcherOwner == null || entry.OwnerId >= Player.MaxPlayers)
        {
            return HordeUpdate.MatchesAlliance(entry.Object, query.Searcher, query.ModuleData);
        }

        var id = (int)entry.OwnerId;
        if (query.Alliance[id] == 0)
        {
            query.Alliance[id] = owner.Allies.Contains(searcherOwner) ? AlliedState : NotAlliedState;
        }

        return query.Alliance[id] == AlliedState;
    }

    private static bool MatchesTypeFor(ref HordeNeighbourEntry entry, ref NeighbourQuery query)
    {
        return query.ModuleData.ExactMatch
            ? entry.Definition == query.Searcher.Definition
            : entry.Definition.KindOf.Intersects(query.ModuleData.KindOf);
    }

    private ref struct NeighbourQuery
    {
        internal GameObject Searcher;
        internal HordeUpdateModuleData ModuleData;
        internal Player? SearcherOwner;
        internal BoundingSphere Sphere;
        internal Vector2 Center;
        internal float RequestedRadius;
        internal Span<byte> Alliance;
        internal SphereCollider? SlowCollider;
    }
}

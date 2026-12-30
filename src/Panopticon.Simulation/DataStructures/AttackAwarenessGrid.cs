#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Numerics;
using Panopticon.Logic;
using Panopticon.Logic.Object;
using Panopticon.Mathematics;

namespace Panopticon.DataStructures;

public enum AttackSearchSource
{
    Spotter,
    Solo,
    Member,
    Contact,
}

/// <summary>
/// Per-owner grid over the objects held by <see cref="HordeNeighbourQuadtree"/>. Attack-move target searches read this
/// grid instead of the quadtree, so friendly units are never visited. Each entry copies the rough collider centre and
/// radius at the quadtree insert or update, and the search applies the quadtree predicate, so results match the quadtree.
/// Objects the quadtree refuses are kept out of the tree; a search that could reach one reports that it must fall back.
/// </summary>
public sealed class AttackAwarenessGrid
{
    internal const int Unindexed = -1;
    internal const float MaximumGridRadius = 32f;

    // Largest XY distance between an entry's Translation and its stored centre for a bounded entry. Entries beyond it
    // are scanned without bounds, so the result stays exact for any movement.
    internal const float MaximumCentreOffset = 16f;

    // Absorbs float rounding in the cell and 2D reject arithmetic so a matching object is never pruned.
    private const float Slack = 1f;
    private const int OverflowCell = -2;
    private const int OutOfTreeCell = -3;
    internal const int UnboundedCell = -4;
    private const int InitialCellCapacity = 4;
    private const int SourceCount = 4;

    private readonly RectangleF _bounds;
    private readonly float _cellSize;
    private readonly float _originX;
    private readonly float _originY;
    private readonly int _columns;
    private readonly int _rows;
    private readonly Dictionary<Player, Layer> _layers = new();
    private Layer? _ownerlessLayer;

    public AttackAwarenessGrid(RectangleF bounds)
    {
        _bounds = bounds;
        _cellSize = DefaultCellSize;
        _originX = bounds.X;
        _originY = bounds.Y;
        _columns = Math.Max(1, (int)MathF.Ceiling(bounds.Width / _cellSize));
        _rows = Math.Max(1, (int)MathF.Ceiling(bounds.Height / _cellSize));
    }

    public static float DefaultCellSize { get; set; } = 128f;

    public static bool TimingEnabled { get; set; }

    public long[] SearchCounts { get; } = new long[SourceCount];

    public long QuadtreeFallbacks { get; private set; }

    public long SearchTicks { get; private set; }

    public long MaintenanceTicks { get; private set; }

    public long MaintenanceCount { get; private set; }

    // Cells whose entries were scanned, and Translation reads, across all searches.
    public long CellsVisited { get; private set; }

    public long EntriesRead { get; private set; }

    // Translation reads of unbounded entries, a subset of EntriesRead.
    public long UnboundedEntriesRead { get; private set; }

    // Off makes each search scan every cell within reach, for tests that compare against a full scan.
    internal bool Pruning { get; set; } = true;

    // Bounded entries lie within this distance of their Translation. Unbounded entries are not bounded at all.
    private float Allowance => MaximumCentreOffset + Slack;

    public interface IQuery
    {
        bool Accept(GameObject candidate);
    }

    internal void Insert(GameObject gameObject) => PlaceTimed(gameObject, outOfTree: false);

    internal void InsertOutOfTree(GameObject gameObject) => PlaceTimed(gameObject, outOfTree: true);

    internal void Remove(GameObject gameObject)
    {
        if (!TimingEnabled)
        {
            TakeEntry(gameObject);
            return;
        }

        var start = Stopwatch.GetTimestamp();
        TakeEntry(gameObject);
        RecordMaintenance(start);
    }

    /// <summary>
    /// Called when an object's transform changes. A bounded entry whose Translation is now further than
    /// <see cref="MaximumCentreOffset"/> from its stored centre moves to the unbounded list. Unbounded entries stay
    /// there until the next refresh, and out-of-tree entries are unchanged.
    /// </summary>
    internal void MarkMoved(GameObject gameObject)
    {
        var layer = gameObject.AttackLayer;
        var cell = gameObject.AttackCell;
        if (layer == null || cell == OutOfTreeCell || cell == UnboundedCell)
        {
            return;
        }

        var stored = StorageAt(layer, cell).Entries![gameObject.AttackSlot];
        if (WithinCentreOffset(gameObject.Translation, stored.X, stored.Y))
        {
            return;
        }

        var entry = TakeEntry(gameObject);
        Append(layer, UnboundedCell, entry);
    }

    internal void SetOwner(GameObject gameObject)
    {
        if (!TimingEnabled)
        {
            MoveToOwnerLayer(gameObject);
            return;
        }

        var start = Stopwatch.GetTimestamp();
        MoveToOwnerLayer(gameObject);
        RecordMaintenance(start);
    }

    /// <summary>
    /// Finds the nearest object owned by one of <paramref name="owners"/> that <paramref name="filter"/> accepts and
    /// that the quadtree query would return. Equal distances resolve to the lower ObjectId. Returns false when the
    /// quadtree may hold a copy this grid cannot answer for; the caller must then search the quadtree.
    /// </summary>
    internal bool TryFindNearest<TQuery>(HashSet<Player> owners, in BoundingSphere query, Vector3 centre, AttackSearchSource source, ref TQuery filter, out GameObject? nearest)
        where TQuery : struct, IQuery
    {
        SearchCounts[(int)source]++;
        bool found;
        if (!TimingEnabled)
        {
            found = TryFindNearestEntry(owners, query, centre, ref filter, out nearest);
        }
        else
        {
            var start = Stopwatch.GetTimestamp();
            found = TryFindNearestEntry(owners, query, centre, ref filter, out nearest);
            SearchTicks += Stopwatch.GetTimestamp() - start;
        }

        if (!found)
        {
            QuadtreeFallbacks++;
        }

        return found;
    }

    private bool TryFindNearestEntry<TQuery>(HashSet<Player> owners, in BoundingSphere query, Vector3 centre, ref TQuery filter, out GameObject? nearest)
        where TQuery : struct, IQuery
    {
        nearest = null;

        // The quadtree returns nothing when the query circle misses its bounds, so stale copies are unreachable too.
        if (!query.Intersects(_bounds))
        {
            return true;
        }

        foreach (var owner in owners)
        {
            if (_layers.TryGetValue(owner, out var layer) && HasOutOfTreeNear(layer, query))
            {
                return false;
            }
        }

        var reach = query.Radius + MaximumGridRadius + Slack;
        var found = new NearestCandidate { DistanceSquared = float.MaxValue };
        foreach (var owner in owners)
        {
            if (_layers.TryGetValue(owner, out var layer) && layer.Count > 0)
            {
                ScanLayer(layer, query, centre, reach, ref filter, ref found);
            }
        }

        nearest = found.Object;
        return true;
    }

    private static bool HasOutOfTreeNear(Layer layer, in BoundingSphere query)
    {
        var storage = layer.OutOfTree;
        if (storage.Count == 0)
        {
            return false;
        }

        var entries = storage.Entries!;
        for (var i = 0; i < storage.Count; i++)
        {
            if (!entries[i].Object.IsEffectivelyDead && MayTouch(in entries[i], query))
            {
                return true;
            }
        }

        return false;
    }

    private void PlaceTimed(GameObject gameObject, bool outOfTree)
    {
        if (!TimingEnabled)
        {
            Place(gameObject, outOfTree);
            return;
        }

        var start = Stopwatch.GetTimestamp();
        Place(gameObject, outOfTree);
        RecordMaintenance(start);
    }

    private void Place(GameObject gameObject, bool outOfTree)
    {
        var rough = gameObject.RoughCollider;
        if (rough == null)
        {
            TakeEntry(gameObject);
            return;
        }

        var sphere = rough.WorldBounds;
        var layer = LayerFor(gameObject.Owner);
        var cell = outOfTree ? OutOfTreeCell : LocateEntry(gameObject.Translation, sphere);
        var entry = new AttackGridEntry
        {
            Object = gameObject,
            Transform = gameObject.Transform,
            X = sphere.Center.X,
            Y = sphere.Center.Y,
            Radius = sphere.Radius,
        };

        // The quadtree can report a second successful insert for an object it already holds.
        if (ReferenceEquals(gameObject.AttackLayer, layer) && gameObject.AttackCell == cell)
        {
            StorageAt(layer, cell).Entries![gameObject.AttackSlot] = entry;
            return;
        }

        TakeEntry(gameObject);
        Append(layer, cell, entry);
    }

    private void MoveToOwnerLayer(GameObject gameObject)
    {
        if (gameObject.AttackLayer == null)
        {
            return;
        }

        var layer = LayerFor(gameObject.Owner);
        if (ReferenceEquals(layer, gameObject.AttackLayer))
        {
            return;
        }

        // Position is unchanged by an owner change, so the entry stays in the same storage.
        var cell = gameObject.AttackCell;
        var entry = TakeEntry(gameObject);
        Append(layer, cell, entry);
    }

    // Visits rings of cells outward from the cell holding the search centre. The unbounded and overflow lists are scanned
    // first, so a near hit there tightens the limit before any cell is visited. A ring stops the walk once no cell in
    // it or beyond can hold an object nearer than the best so far, or lies beyond the reach.
    private void ScanLayer<TQuery>(Layer layer, in BoundingSphere query, Vector3 centre, float reach, ref TQuery filter, ref NearestCandidate nearest)
        where TQuery : struct, IQuery
    {
        ScanCell(ref layer.Unbounded, query, centre, bounded: false, ref filter, ref nearest);
        ScanCell(ref layer.Overflow, query, centre, bounded: true, ref filter, ref nearest);

        var center = new Vector2(query.Center.X, query.Center.Y);
        var centreOffset = Vector2.Distance(new Vector2(centre.X, centre.Y), center);
        var centreColumn = ColumnOf(centre.X);
        var centreRow = RowOf(centre.Y);
        var lastRing = Math.Max(
            Math.Max(centreColumn, _columns - 1 - centreColumn),
            Math.Max(centreRow, _rows - 1 - centreRow));

        for (var ring = 0; ring <= lastRing; ring++)
        {
            var ringDistance = RingDistance(ring);
            if (ringDistance - centreOffset > reach + Slack)
            {
                break;
            }

            if (Pruning && CannotBeat(ringDistance, nearest.DistanceSquared))
            {
                break;
            }

            ScanRing(layer, centreColumn, centreRow, ring, query, centre, center, reach, ref filter, ref nearest);
        }
    }

    // Every cell in ring r lies at least (r - 1) cell widths from the centre cell, which contains the centre.
    private float RingDistance(int ring) => MathF.Max(0f, (ring - 1) * _cellSize);

    private void ScanRing<TQuery>(Layer layer, int centreColumn, int centreRow, int ring, in BoundingSphere query, Vector3 centre, Vector2 center, float reach, ref TQuery filter, ref NearestCandidate nearest)
        where TQuery : struct, IQuery
    {
        for (var row = centreRow - ring; row <= centreRow + ring; row++)
        {
            if (row < 0 || row >= _rows)
            {
                continue;
            }

            // Top and bottom rows of the ring are whole. Rows between them contribute only their two side columns.
            var wholeRow = row == centreRow - ring || row == centreRow + ring;
            var step = wholeRow ? 1 : 2 * ring;
            for (var column = centreColumn - ring; column <= centreColumn + ring; column += step)
            {
                if (column < 0 || column >= _columns)
                {
                    continue;
                }

                ScanGridCell(layer, column, row, query, centre, center, reach, ref filter, ref nearest);
            }
        }
    }

    private void ScanGridCell<TQuery>(Layer layer, int column, int row, in BoundingSphere query, Vector3 centre, Vector2 center, float reach, ref TQuery filter, ref NearestCandidate nearest)
        where TQuery : struct, IQuery
    {
        ref var cell = ref layer.Cells[row * _columns + column];
        if (cell.Count == 0 || !CellWithin(column, row, center, reach))
        {
            return;
        }

        if (Pruning && CannotBeat(MathF.Sqrt(CellDistanceSquared(column, row, new Vector2(centre.X, centre.Y))), nearest.DistanceSquared))
        {
            return;
        }

        CellsVisited++;
        ScanCell(ref cell, query, centre, bounded: true, ref filter, ref nearest);
    }

    // True when no object whose centre is at least 'distance' from the search centre can be strictly nearer than the
    // best so far. Strict, because an equal distance with a lower ObjectId still wins.
    private bool CannotBeat(float distance, float bestDistanceSquared)
    {
        var bound = distance - Allowance;
        return bound > 0f && bound * bound > bestDistanceSquared;
    }

    private void ScanCell<TQuery>(ref AttackGridCell cell, in BoundingSphere query, Vector3 centre, bool bounded, ref TQuery filter, ref NearestCandidate nearest)
        where TQuery : struct, IQuery
    {
        if (cell.Count == 0)
        {
            return;
        }

        var entries = cell.Entries!;
        for (var i = 0; i < cell.Count; i++)
        {
            ScanEntry(in entries[i], query, centre, bounded, ref filter, ref nearest);
        }
    }

    private void ScanEntry<TQuery>(in AttackGridEntry entry, in BoundingSphere query, Vector3 centre, bool bounded, ref TQuery filter, ref NearestCandidate nearest)
        where TQuery : struct, IQuery
    {
        if (!MayTouch(in entry, query))
        {
            return;
        }

        // Rejects on the stored centre before the candidate's Translation is read, which is a likely cache miss.
        if (Pruning && bounded)
        {
            var dx = entry.X - centre.X;
            var dy = entry.Y - centre.Y;
            if (CannotBeat(MathF.Sqrt(dx * dx + dy * dy), nearest.DistanceSquared))
            {
                return;
            }
        }

        // The distance reads the live Translation, so direct Transform mutations stay visible, and the GameObject
        // load waits until the distance check passes so rejected entries never pay for the object dereference.
        var distance = Vector3.DistanceSquared(centre, entry.Transform.Translation);
        EntriesRead++;
        if (!bounded)
        {
            UnboundedEntriesRead++;
        }

        if (distance > nearest.DistanceSquared)
        {
            return;
        }

        var candidate = entry.Object;

        if (distance == nearest.DistanceSquared && nearest.Object != null && candidate.Id.Index > nearest.Object.Id.Index)
        {
            return;
        }

        if (!filter.Accept(candidate))
        {
            return;
        }

        nearest.Object = candidate;
        nearest.DistanceSquared = distance;
    }

    // The quadtree tests rough spheres in 3D, so this 2D distance bound never rejects a match.
    private static bool MayTouch(in AttackGridEntry entry, in BoundingSphere query)
    {
        var dx = entry.X - query.Center.X;
        var dy = entry.Y - query.Center.Y;
        var reach = query.Radius + entry.Radius + Slack;
        return !(dx * dx + dy * dy > reach * reach);
    }

    private Layer LayerFor(Player? owner)
    {
        if (owner == null)
        {
            return _ownerlessLayer ??= new Layer(_columns * _rows);
        }

        if (!_layers.TryGetValue(owner, out var layer))
        {
            layer = new Layer(_columns * _rows);
            _layers.Add(owner, layer);
        }

        return layer;
    }

    private static void Append(Layer layer, int cell, in AttackGridEntry entry)
    {
        ref var storage = ref StorageAt(layer, cell);
        var entries = storage.Entries;
        if (entries == null)
        {
            entries = new AttackGridEntry[InitialCellCapacity];
        }
        else if (storage.Count == entries.Length)
        {
            Array.Resize(ref entries, entries.Length * 2);
        }

        var slot = storage.Count;
        entries[slot] = entry;
        storage.Entries = entries;
        storage.Count = slot + 1;
        layer.Count++;

        var gameObject = entry.Object;
        gameObject.AttackLayer = layer;
        gameObject.AttackCell = cell;
        gameObject.AttackSlot = slot;
    }

    // Returns the removed entry. Does nothing when the object is not indexed.
    private static AttackGridEntry TakeEntry(GameObject gameObject)
    {
        if (gameObject.AttackLayer == null)
        {
            return default;
        }

        var layer = gameObject.AttackLayer;
        ref var storage = ref StorageAt(layer, gameObject.AttackCell);
        var entries = storage.Entries!;
        var slot = gameObject.AttackSlot;
        var last = storage.Count - 1;
        var entry = entries[slot];

        // Entries may have moved since insertion, so the stored slot is the only location used.
        if (slot != last)
        {
            entries[slot] = entries[last];
            entries[slot].Object.AttackSlot = slot;
        }

        entries[last] = default;
        storage.Count = last;
        layer.Count--;

        gameObject.AttackLayer = null;
        gameObject.AttackCell = Unindexed;
        gameObject.AttackSlot = 0;
        return entry;
    }

    private void RecordMaintenance(long start)
    {
        MaintenanceTicks += Stopwatch.GetTimestamp() - start;
        MaintenanceCount++;
    }

    private static ref AttackGridCell StorageAt(Layer layer, int cell)
    {
        if (cell == OutOfTreeCell)
        {
            return ref layer.OutOfTree;
        }

        if (cell == OverflowCell)
        {
            return ref layer.Overflow;
        }

        if (cell == UnboundedCell)
        {
            return ref layer.Unbounded;
        }

        return ref layer.Cells[cell];
    }

    private int LocateEntry(Vector3 translation, BoundingSphere sphere)
    {
        if (!WithinCentreOffset(translation, sphere.Center.X, sphere.Center.Y))
        {
            return UnboundedCell;
        }

        return LocateCell(sphere.Center.X, sphere.Center.Y, sphere.Radius);
    }

    // False for NaN, so a NaN position is treated as beyond the limit.
    private static bool WithinCentreOffset(Vector3 translation, float x, float y)
    {
        var dx = translation.X - x;
        var dy = translation.Y - y;
        return dx * dx + dy * dy <= MaximumCentreOffset * MaximumCentreOffset;
    }

    private int LocateCell(float x, float y, float radius)
    {
        if (radius > MaximumGridRadius)
        {
            return OverflowCell;
        }

        return ColumnOf(x) + RowOf(y) * _columns;
    }

    private int ColumnOf(float x) => Math.Clamp((int)MathF.Floor((x - _originX) / _cellSize), 0, _columns - 1);

    private int RowOf(float y) => Math.Clamp((int)MathF.Floor((y - _originY) / _cellSize), 0, _rows - 1);

    // Edge cells extend outward, because clamped entries can lie beyond the grid.
    private bool CellWithin(int column, int row, Vector2 center, float reach) =>
        CellDistanceSquared(column, row, center) <= reach * reach;

    private float CellDistanceSquared(int column, int row, Vector2 point)
    {
        var minX = column == 0 ? float.NegativeInfinity : _originX + column * _cellSize;
        var maxX = column == _columns - 1 ? float.PositiveInfinity : _originX + (column + 1) * _cellSize;
        var minY = row == 0 ? float.NegativeInfinity : _originY + row * _cellSize;
        var maxY = row == _rows - 1 ? float.PositiveInfinity : _originY + (row + 1) * _cellSize;

        var dx = MathF.Max(0f, MathF.Max(minX - point.X, point.X - maxX));
        var dy = MathF.Max(0f, MathF.Max(minY - point.Y, point.Y - maxY));
        return dx * dx + dy * dy;
    }

    internal sealed class Layer
    {
        internal Layer(int cellCount)
        {
            Cells = new AttackGridCell[cellCount];
        }

        internal AttackGridCell[] Cells { get; }

        internal AttackGridCell Overflow;

        internal AttackGridCell Unbounded;

        internal AttackGridCell OutOfTree;

        internal int Count;
    }

    internal struct AttackGridCell
    {
        internal AttackGridEntry[]? Entries;
        internal int Count;
    }

    internal struct AttackGridEntry
    {
        internal GameObject Object;
        internal Transform Transform;
        internal float X;
        internal float Y;
        internal float Radius;
    }

    private struct NearestCandidate
    {
        internal GameObject? Object;
        internal float DistanceSquared;
    }
}

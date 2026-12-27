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

/// <summary>Why a spotter or solo soldier searched: its command, an enemy entering weapon range, or the missed-event fallback.</summary>
public enum AttackSearchTrigger
{
    Command,
    Reaction,
    Fallback,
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

    // Absorbs float rounding in the cell and 2D reject arithmetic so a matching object is never pruned.
    private const float Slack = 1f;
    private const int OverflowCell = -2;
    private const int OutOfTreeCell = -3;
    private const int InitialCellCapacity = 4;
    private const int SourceCount = 4;
    private const int TriggerCount = 3;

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

    public long[] TriggerCounts { get; } = new long[TriggerCount];

    public long PollCount { get; private set; }

    public long PollTicks { get; private set; }

    public long QuadtreeFallbacks { get; private set; }

    public long SearchTicks { get; private set; }

    public long MaintenanceTicks { get; private set; }

    public long MaintenanceCount { get; private set; }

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

    /// <summary>
    /// Reports whether <see cref="TryFindNearest"/> would accept an object for this query. Visits the same entries with
    /// the same tests and stops at the first accepted one, so it holds only when the search would find something.
    /// </summary>
    internal bool AnyInRange<TQuery>(HashSet<Player> owners, in BoundingSphere query, ref TQuery filter)
        where TQuery : struct, IQuery
    {
        PollCount++;
        if (!TimingEnabled)
        {
            return AnyInRangeEntry(owners, query, ref filter);
        }

        var start = Stopwatch.GetTimestamp();
        var any = AnyInRangeEntry(owners, query, ref filter);
        PollTicks += Stopwatch.GetTimestamp() - start;
        return any;
    }

    private bool AnyInRangeEntry<TQuery>(HashSet<Player> owners, in BoundingSphere query, ref TQuery filter)
        where TQuery : struct, IQuery
    {
        if (!query.Intersects(_bounds))
        {
            return false;
        }

        var reach = query.Radius + MaximumGridRadius + Slack;
        foreach (var owner in owners)
        {
            if (_layers.TryGetValue(owner, out var layer) && layer.Count > 0 && AnyInLayer(layer, query, reach, ref filter))
            {
                return true;
            }
        }

        return false;
    }

    private bool AnyInLayer<TQuery>(Layer layer, in BoundingSphere query, float reach, ref TQuery filter)
        where TQuery : struct, IQuery
    {
        if (AnyAccepted(ref layer.OutOfTree, query, ref filter))
        {
            return true;
        }

        var center = new Vector2(query.Center.X, query.Center.Y);
        var minColumn = ColumnOf(center.X - reach);
        var maxColumn = ColumnOf(center.X + reach);
        var minRow = RowOf(center.Y - reach);
        var maxRow = RowOf(center.Y + reach);

        for (var row = minRow; row <= maxRow; row++)
        {
            for (var column = minColumn; column <= maxColumn; column++)
            {
                ref var cell = ref layer.Cells[row * _columns + column];
                if (cell.Count == 0 || !CellWithin(column, row, center, reach))
                {
                    continue;
                }

                if (AnyAccepted(ref cell, query, ref filter))
                {
                    return true;
                }
            }
        }

        return AnyAccepted(ref layer.Overflow, query, ref filter);
    }

    private static bool AnyAccepted<TQuery>(ref AttackGridCell cell, in BoundingSphere query, ref TQuery filter)
        where TQuery : struct, IQuery
    {
        if (cell.Count == 0)
        {
            return false;
        }

        var entries = cell.Entries!;
        for (var i = 0; i < cell.Count; i++)
        {
            if (MayTouch(in entries[i], query) && filter.Accept(entries[i].Object))
            {
                return true;
            }
        }

        return false;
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
        var cell = outOfTree ? OutOfTreeCell : LocateCell(sphere.Center.X, sphere.Center.Y, sphere.Radius);
        var entry = new AttackGridEntry
        {
            Object = gameObject,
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

    private void ScanLayer<TQuery>(Layer layer, in BoundingSphere query, Vector3 centre, float reach, ref TQuery filter, ref NearestCandidate nearest)
        where TQuery : struct, IQuery
    {
        var center = new Vector2(query.Center.X, query.Center.Y);
        var minColumn = ColumnOf(center.X - reach);
        var maxColumn = ColumnOf(center.X + reach);
        var minRow = RowOf(center.Y - reach);
        var maxRow = RowOf(center.Y + reach);

        for (var row = minRow; row <= maxRow; row++)
        {
            for (var column = minColumn; column <= maxColumn; column++)
            {
                ref var cell = ref layer.Cells[row * _columns + column];
                if (cell.Count == 0 || !CellWithin(column, row, center, reach))
                {
                    continue;
                }

                ScanCell(ref cell, query, centre, ref filter, ref nearest);
            }
        }

        ScanCell(ref layer.Overflow, query, centre, ref filter, ref nearest);
    }

    private static void ScanCell<TQuery>(ref AttackGridCell cell, in BoundingSphere query, Vector3 centre, ref TQuery filter, ref NearestCandidate nearest)
        where TQuery : struct, IQuery
    {
        if (cell.Count == 0)
        {
            return;
        }

        var entries = cell.Entries!;
        for (var i = 0; i < cell.Count; i++)
        {
            ScanEntry(in entries[i], query, centre, ref filter, ref nearest);
        }
    }

    private static void ScanEntry<TQuery>(in AttackGridEntry entry, in BoundingSphere query, Vector3 centre, ref TQuery filter, ref NearestCandidate nearest)
        where TQuery : struct, IQuery
    {
        if (!MayTouch(in entry, query))
        {
            return;
        }

        var candidate = entry.Object;
        var distance = Vector3.DistanceSquared(centre, candidate.Translation);
        if (distance > nearest.DistanceSquared)
        {
            return;
        }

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

        return ref layer.Cells[cell];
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
    private bool CellWithin(int column, int row, Vector2 center, float reach)
    {
        var minX = column == 0 ? float.NegativeInfinity : _originX + column * _cellSize;
        var maxX = column == _columns - 1 ? float.PositiveInfinity : _originX + (column + 1) * _cellSize;
        var minY = row == 0 ? float.NegativeInfinity : _originY + row * _cellSize;
        var maxY = row == _rows - 1 ? float.PositiveInfinity : _originY + (row + 1) * _cellSize;

        var dx = MathF.Max(0f, MathF.Max(minX - center.X, center.X - maxX));
        var dy = MathF.Max(0f, MathF.Max(minY - center.Y, center.Y - maxY));
        return dx * dx + dy * dy <= reach * reach;
    }

    internal sealed class Layer
    {
        internal Layer(int cellCount)
        {
            Cells = new AttackGridCell[cellCount];
        }

        internal AttackGridCell[] Cells { get; }

        internal AttackGridCell Overflow;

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

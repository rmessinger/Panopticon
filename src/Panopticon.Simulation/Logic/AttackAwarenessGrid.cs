using System;
using System.Diagnostics;
using System.Numerics;
using System.Runtime.CompilerServices;
using Panopticon.Logic.Object;
using Panopticon.Mathematics;

namespace Panopticon.Logic;

/// <summary>
/// Coarse uniform grid over every registered game object, used by attack-move to ask whether an enemy is
/// within weapon range without enumerating the quadtree. Entries are bucketed by player bit so cells that hold
/// no enemy of the querying player are skipped.
/// </summary>
public sealed class AttackAwarenessGrid
{
    public const float CellSize = 512f;

    private const int PlayerSlots = 64;

    public static RectangleF DefaultBounds => new(-16384f, -16384f, 32768f, 32768f);

    /// <summary>Opt-in clock reads for the poll and move counters; off by default so the hot path stays clock-free.</summary>
    public static bool TimingEnabled { get; set; }

    public int EntryCount { get; private set; }

    public long PollCount { get; private set; }

    public long PollTicks { get; private set; }

    public long MoveCount { get; private set; }

    public long MoveTicks { get; private set; }

    private readonly float _originX;
    private readonly float _originY;
    private readonly int _cellsX;
    private readonly int _cellsY;

    private readonly ulong[] _masks;
    private readonly int[] _playerCounts;
    private readonly Entry[][] _entries;
    private readonly int[] _entryCounts;

    private float _maxRadius;

    public AttackAwarenessGrid(RectangleF bounds)
    {
        _originX = bounds.X;
        _originY = bounds.Y;
        _cellsX = Math.Max(1, (int)MathF.Ceiling(bounds.Width / CellSize));
        _cellsY = Math.Max(1, (int)MathF.Ceiling(bounds.Height / CellSize));

        var cellCount = _cellsX * _cellsY;
        _masks = new ulong[cellCount];
        _playerCounts = new int[cellCount * PlayerSlots];
        _entries = new Entry[cellCount][];
        _entryCounts = new int[cellCount];
    }

    /// <summary>Predicate over a candidate found in range. Implemented by value so the hot path does not allocate.</summary>
    public interface IQuery
    {
        bool Accept(GameObject candidate);
    }

    /// <summary>
    /// Enemy bitmask for <paramref name="player"/>: one bit per enemy id below 64. Ids at or above 64 cannot be
    /// represented, so those enemies are never matched.
    /// </summary>
    public static ulong EnemyMaskOf(Player player)
    {
        var enemies = player?.Enemies;
        if (enemies == null)
        {
            return 0UL;
        }

        var mask = 0UL;
        foreach (var enemy in enemies)
        {
            if (enemy != null && enemy.Id < PlayerSlots)
            {
                mask |= 1UL << (int)enemy.Id;
            }
        }

        return mask;
    }

    public void Register(GameObject gameObject)
    {
        ArgumentNullException.ThrowIfNull(gameObject);
        if (gameObject.AwarenessCellIndex >= 0)
        {
            return;
        }

        gameObject.AwarenessGrid = this;
        var position = gameObject.Translation;
        var radius = RadiusOf(gameObject);
        var cell = CellIndexOf(position.X, position.Y);
        AddToCell(cell, gameObject, position.X, position.Y, radius, PlayerBitOf(gameObject.Owner));
        EntryCount++;
        RaiseMaxRadius(radius);
    }

    public void Unregister(GameObject gameObject)
    {
        ArgumentNullException.ThrowIfNull(gameObject);
        if (gameObject.AwarenessCellIndex < 0)
        {
            return;
        }

        RemoveFromCell(gameObject.AwarenessCellIndex, gameObject.AwarenessSlot);
        gameObject.AwarenessCellIndex = -1;
        gameObject.AwarenessSlot = 0;
        gameObject.AwarenessGrid = null;
        EntryCount--;
    }

    public void Move(GameObject gameObject)
    {
        ArgumentNullException.ThrowIfNull(gameObject);
        if (gameObject.AwarenessCellIndex < 0)
        {
            return;
        }

        if (!TimingEnabled)
        {
            MoveCore(gameObject);
            return;
        }

        var start = Stopwatch.GetTimestamp();
        MoveCore(gameObject);
        MoveTicks += Stopwatch.GetTimestamp() - start;
        MoveCount++;
    }

    public void SetOwner(GameObject gameObject, Player owner)
    {
        ArgumentNullException.ThrowIfNull(gameObject);
        if (gameObject.AwarenessCellIndex < 0)
        {
            return;
        }

        var cell = gameObject.AwarenessCellIndex;
        ref var entry = ref _entries[cell][gameObject.AwarenessSlot];
        var newBit = PlayerBitOf(owner);
        if (entry.PlayerBit == newBit)
        {
            return;
        }

        AdjustPlayerCount(cell, entry.PlayerBit, -1);
        AdjustPlayerCount(cell, newBit, 1);
        entry.PlayerBit = newBit;
    }

    /// <summary>
    /// True when some entry whose player bit is in <paramref name="enemyMask"/> lies within
    /// <paramref name="range"/> of <paramref name="position"/> (plus its own radius) and passes
    /// <paramref name="query"/>. Timed wrapper: it stays out of line so clock reads are never attributed to callers.
    /// </summary>
    public bool AnyEnemyInRange<TQuery>(in Vector3 position, float range, ulong enemyMask, ref TQuery query)
        where TQuery : struct, IQuery
    {
        if (enemyMask == 0 || EntryCount == 0)
        {
            return false;
        }

        if (!TimingEnabled)
        {
            return Scan(position, range, enemyMask, ref query);
        }

        var start = Stopwatch.GetTimestamp();
        var found = Scan(position, range, enemyMask, ref query);
        PollTicks += Stopwatch.GetTimestamp() - start;
        PollCount++;
        return found;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool Scan<TQuery>(Vector3 position, float range, ulong enemyMask, ref TQuery query)
        where TQuery : struct, IQuery
    {
        var reach = range + _maxRadius + 1f;
        var minX = CellCoordinate(position.X - reach - _originX, _cellsX);
        var maxX = CellCoordinate(position.X + reach - _originX, _cellsX);
        var minY = CellCoordinate(position.Y - reach - _originY, _cellsY);
        var maxY = CellCoordinate(position.Y + reach - _originY, _cellsY);

        for (var cy = minY; cy <= maxY; cy++)
        {
            for (var cx = minX; cx <= maxX; cx++)
            {
                var cell = cy * _cellsX + cx;
                if ((_masks[cell] & enemyMask) == 0)
                {
                    continue;
                }

                var entries = _entries[cell];
                var count = _entryCounts[cell];
                for (var i = 0; i < count; i++)
                {
                    ref var entry = ref entries[i];
                    if ((entry.PlayerBit & enemyMask) == 0)
                    {
                        continue;
                    }

                    var dx = entry.X - position.X;
                    var dy = entry.Y - position.Y;
                    var reachRadius = range + entry.Radius;
                    if (dx * dx + dy * dy > reachRadius * reachRadius)
                    {
                        continue;
                    }

                    if (query.Accept(entry.Object))
                    {
                        return true;
                    }
                }
            }
        }

        return false;
    }

    private void MoveCore(GameObject gameObject)
    {
        var oldCell = gameObject.AwarenessCellIndex;
        var slot = gameObject.AwarenessSlot;
        var position = gameObject.Translation;
        var radius = RadiusOf(gameObject);
        var newCell = CellIndexOf(position.X, position.Y);

        if (newCell == oldCell)
        {
            ref var entry = ref _entries[oldCell][slot];
            entry.X = position.X;
            entry.Y = position.Y;
            entry.Radius = radius;
            RaiseMaxRadius(radius);
            return;
        }

        var bit = _entries[oldCell][slot].PlayerBit;
        RemoveFromCell(oldCell, slot);
        AddToCell(newCell, gameObject, position.X, position.Y, radius, bit);
        RaiseMaxRadius(radius);
    }

    private int AddToCell(int cell, GameObject gameObject, float x, float y, float radius, ulong playerBit)
    {
        var entries = _entries[cell] ??= new Entry[4];
        var count = _entryCounts[cell];
        if (count == entries.Length)
        {
            Array.Resize(ref entries, count * 2);
            _entries[cell] = entries;
        }

        entries[count] = new Entry
        {
            Object = gameObject,
            X = x,
            Y = y,
            Radius = radius,
            PlayerBit = playerBit,
        };
        _entryCounts[cell] = count + 1;
        AdjustPlayerCount(cell, playerBit, 1);

        gameObject.AwarenessCellIndex = cell;
        gameObject.AwarenessSlot = count;
        return count;
    }

    private void RemoveFromCell(int cell, int slot)
    {
        var entries = _entries[cell];
        var last = _entryCounts[cell] - 1;
        var removedBit = entries[slot].PlayerBit;

        if (slot != last)
        {
            entries[slot] = entries[last];
            entries[slot].Object.AwarenessSlot = slot;
        }

        entries[last] = default;
        _entryCounts[cell] = last;
        AdjustPlayerCount(cell, removedBit, -1);
    }

    private void AdjustPlayerCount(int cell, ulong playerBit, int delta)
    {
        if (playerBit == 0)
        {
            return;
        }

        var index = cell * PlayerSlots + BitOperations.TrailingZeroCount(playerBit);
        _playerCounts[index] += delta;
        if (_playerCounts[index] == 0)
        {
            _masks[cell] &= ~playerBit;
        }
        else
        {
            _masks[cell] |= playerBit;
        }
    }

    private void RaiseMaxRadius(float radius)
    {
        if (radius > _maxRadius)
        {
            _maxRadius = radius;
        }
    }

    private int CellIndexOf(float x, float y)
    {
        return CellCoordinate(y - _originY, _cellsY) * _cellsX + CellCoordinate(x - _originX, _cellsX);
    }

    private static int CellCoordinate(float local, int cellCount)
    {
        var cell = MathF.Floor(local / CellSize);
        if (cell < 0f)
        {
            return 0;
        }

        if (cell >= cellCount)
        {
            return cellCount - 1;
        }

        return (int)cell;
    }

    private static ulong PlayerBitOf(Player player)
    {
        if (player == null || player.Id >= PlayerSlots)
        {
            return 0UL;
        }

        return 1UL << (int)player.Id;
    }

    private static float RadiusOf(GameObject gameObject) => gameObject.RoughCollider?.WorldBounds.Radius ?? 0f;

    private struct Entry
    {
        public GameObject Object;
        public float X;
        public float Y;
        public float Radius;
        public ulong PlayerBit;
    }
}

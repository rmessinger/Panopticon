using System;
using System.Collections.Generic;

namespace Panopticon.Logic.Object;

/// <summary>
/// Registry of attack-move squads (OP #1242). Owned by <see cref="Panopticon.Logic.GameLogic"/>; holds no statics.
/// Formation groups the soldiers of one attack-move order by spatial cell and chunks each cell into squads.
/// </summary>
internal sealed class AttackMoveSquads
{
    internal const int DefaultSquadSize = 10;
    internal const float DefaultSquadCellSize = 100f;

    /// <summary>Repeat scan radius for squad members that are not the spotter.</summary>
    internal const float DefaultMemberNearRange = 100f;

    /// <summary>Radius around a spotted enemy that members search when they react to contact.</summary>
    internal const float DefaultContactSearchRadius = 100f;

    private readonly Dictionary<long, AttackMoveSquad> _squadsById = new();
    private readonly List<(int CellX, int CellY, uint Index, AIUpdate Unit)> _candidates = new();
    private int _squadSize = DefaultSquadSize;
    private float _squadCellSize = DefaultSquadCellSize;

    // Tuning overrides for tests and benchmarks. Set them before formation; existing squads keep their values.
    internal int SquadSize
    {
        get => _squadSize;
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 1);
            _squadSize = value;
        }
    }

    internal float SquadCellSize
    {
        get => _squadCellSize;
        set
        {
            Ensure.GreaterThan(value, 0f, "Squad cell size must be positive.");
            _squadCellSize = value;
        }
    }

    internal float MemberNearRange { get; set; } = DefaultMemberNearRange;

    internal float ContactSearchRadius { get; set; } = DefaultContactSearchRadius;

    /// <summary>
    /// Puts every unit of an attack-move order into the attack-move path, then forms squads from the units that
    /// became attack-move eligible. Units are grouped by ground cell (X, Y), cells are visited in lexicographic
    /// order, and each cell is chunked by ObjectId into squads of at most <see cref="SquadSize"/>.
    /// </summary>
    /// <returns>The number of units configured for attack-move.</returns>
    internal int ConfigureAttackMoveSquads(IEnumerable<GameObject> units, uint formationFrame)
    {
        ArgumentNullException.ThrowIfNull(units);

        _candidates.Clear();
        foreach (var unit in units)
        {
            var attackMove = unit.AIUpdate;
            if (attackMove == null)
            {
                continue;
            }

            attackMove.ConfigureAttackMove(true);
            if (!attackMove.IsAttackMoveEligible)
            {
                continue;
            }

            var translation = unit.Translation;
            _candidates.Add((CellCoordinate(translation.X), CellCoordinate(translation.Y), unit.Id.Index, attackMove));
        }

        _candidates.Sort(static (a, b) =>
        {
            var order = a.CellX.CompareTo(b.CellX);
            if (order == 0)
            {
                order = a.CellY.CompareTo(b.CellY);
            }

            return order != 0 ? order : a.Index.CompareTo(b.Index);
        });

        var configured = _candidates.Count;
        var start = 0;
        while (start < _candidates.Count)
        {
            var end = start + 1;
            while (end < _candidates.Count && _candidates[end].CellX == _candidates[start].CellX && _candidates[end].CellY == _candidates[start].CellY)
            {
                end++;
            }

            for (var chunkStart = start; chunkStart < end; chunkStart += SquadSize)
            {
                FormSquad(chunkStart, Math.Min(chunkStart + SquadSize, end), formationFrame);
            }

            start = end;
        }

        _candidates.Clear();
        return configured;
    }

    /// <summary>Drops all squads. Called before a load rebuilds memberships.</summary>
    internal void Clear()
    {
        _squadsById.Clear();
    }

    /// <summary>
    /// Rejoins squads from the ids persisted on each soldier. The list must be in ObjectId order so every
    /// squad's membership comes out sorted, matching the uninterrupted run.
    /// </summary>
    internal void RestoreMemberships(IReadOnlyList<GameObject> objectsInIdOrder)
    {
        ArgumentNullException.ThrowIfNull(objectsInIdOrder);

        for (var i = 0; i < objectsInIdOrder.Count; i++)
        {
            var unit = objectsInIdOrder[i]?.AIUpdate;
            var squadId = unit?.TakeRestoredAttackMoveSquadId() ?? 0;
            if (squadId == 0)
            {
                continue;
            }

            if (!_squadsById.TryGetValue(squadId, out var squad))
            {
                squad = new AttackMoveSquad(squadId, this);
                _squadsById.Add(squadId, squad);
            }

            squad.AddMember(unit);
        }
    }

    internal void Remove(AttackMoveSquad squad)
    {
        if (_squadsById.TryGetValue(squad.Id, out var registered) && ReferenceEquals(registered, squad))
        {
            _squadsById.Remove(squad.Id);
        }
    }

    private void FormSquad(int start, int end, uint formationFrame)
    {
        // formationFrame in the high word and the lowest member index in the low word. Two live squads can share
        // both only when a same-frame re-order peels the lowest member off a squad, so advance the frame word.
        var squadId = ((long)formationFrame << 32) | _candidates[start].Index;
        while (_squadsById.ContainsKey(squadId))
        {
            squadId += 1L << 32;
        }

        var squad = new AttackMoveSquad(squadId, this);
        _squadsById.Add(squadId, squad);
        for (var i = start; i < end; i++)
        {
            squad.AddMember(_candidates[i].Unit);
        }
    }

    private int CellCoordinate(float value) => (int)MathF.Floor(value / SquadCellSize);
}

using System.Collections.Generic;

namespace Panopticon.Logic.Object;

/// <summary>
/// One attack-move squad (OP #1242). Members stay in ObjectId order. The spotter is the lowest-ObjectId living
/// member; it is cached and re-derived only when the cached spotter dies or leaves.
/// </summary>
internal sealed class AttackMoveSquad
{
    private readonly List<AIUpdate> _members = new();
    private readonly AttackMoveSquads _registry;
    private AIUpdate _spotter;

    internal AttackMoveSquad(long id, AttackMoveSquads registry)
    {
        Id = id;
        _registry = registry;
    }

    internal long Id { get; }

    internal int MemberCount => _members.Count;

    /// <summary>
    /// Last spotter contact. Not persisted: pending member reactions carry the state that outlives a contact.
    /// </summary>
    internal ObjectId LastContactEnemyId { get; private set; }

    internal uint LastContactFrame { get; private set; }

    internal AIUpdate Spotter
    {
        get
        {
            if (_spotter == null || !_spotter.IsLiveAttackMoveSquadMember(this))
            {
                _spotter = FindSpotter();
            }

            return _spotter;
        }
    }

    internal void AddMember(AIUpdate unit)
    {
        _members.Add(unit);
        unit.JoinAttackMoveSquad(this);
    }

    internal void RemoveMember(AIUpdate unit)
    {
        _members.Remove(unit);
        if (_members.Count == 0)
        {
            _registry.Remove(this);
        }
    }

    /// <summary>
    /// Records a spotter contact and schedules a reaction on every other living member without a valid target.
    /// A later contact replaces any reaction still pending.
    /// </summary>
    internal void RecordContact(ObjectId enemyId, uint frame)
    {
        LastContactEnemyId = enemyId;
        LastContactFrame = frame;

        var spotter = Spotter;
        foreach (var member in _members)
        {
            if (!ReferenceEquals(member, spotter))
            {
                member.ScheduleContactReaction(frame, enemyId);
            }
        }
    }

    private AIUpdate FindSpotter()
    {
        foreach (var member in _members)
        {
            if (member.IsLiveAttackMoveSquadMember(this))
            {
                return member;
            }
        }

        return null;
    }
}

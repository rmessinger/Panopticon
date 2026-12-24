using System;
using System.Collections.Generic;
namespace Panopticon.Tools.ReplaySketch.Model.Capture;

/// <summary>
/// Groups a profile's commands by capture-relative frame, preserving declaration order within a
/// frame. Pure so scheduling can be tested without a game.
/// </summary>
public sealed class CaptureSchedule
{
    private readonly Dictionary<int, List<CaptureCommand>> _commandsByFrame;
    private readonly List<CaptureCommand> _awaitingDeath = [];

    /// <summary>Commands whose <see cref="CaptureCommand.AfterDeathOf"/> actor has not finished dying.</summary>
    public IReadOnlyList<CaptureCommand> AwaitingDeath => _awaitingDeath;

    public CaptureSchedule(CaptureProfile profile)
    {
        _commandsByFrame = [];
        foreach (var command in profile.Commands)
        {
            if (!string.IsNullOrWhiteSpace(command.AfterDeathOf))
            {
                _awaitingDeath.Add(command);
                continue;
            }

            Add(command.StartFrame, command);
        }
    }

    /// <summary>Schedules the commands anchored to this actor, counting their frames from <paramref name="frame"/>.</summary>
    public void ResolveDeath(string actorId, int frame)
    {
        foreach (var command in _awaitingDeath)
        {
            if (command.AfterDeathOf == actorId)
            {
                Add(frame + command.StartFrame, command);
            }
        }

        _awaitingDeath.RemoveAll(command => command.AfterDeathOf == actorId);
    }

    private void Add(int frame, CaptureCommand command)
    {
        if (!_commandsByFrame.TryGetValue(frame, out var due))
        {
            due = [];
            _commandsByFrame[frame] = due;
        }

        due.Add(command);
    }

    /// <summary>Commands due before the tick of the given capture-relative frame, in declaration order.</summary>
    public IReadOnlyList<CaptureCommand> DueAt(int frame) =>
        _commandsByFrame.TryGetValue(frame, out var due) ? due : [];
}

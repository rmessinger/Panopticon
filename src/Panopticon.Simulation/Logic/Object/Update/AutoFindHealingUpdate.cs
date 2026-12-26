using Panopticon.Data.Ini;

namespace Panopticon.Logic.Object;

public sealed class AutoFindHealingUpdate : UpdateModule
{
    private readonly AutoFindHealingUpdateModuleData _moduleData;

    public AutoFindHealingUpdate(GameObject gameObject, IGameEngine gameEngine, AutoFindHealingUpdateModuleData moduleData)
        : base(gameObject, gameEngine)
    {
        _moduleData = moduleData;
    }

    // Persisted countdown: the value after the update on _counterFrame. The per-frame countdown is derived
    // from it, not stored: while _updatesEveryFrameSince holds, every frame after _counterFrame stepped it.
    private LogicFrameSpan _framesUntilNextScan;
    private LogicFrame _counterFrame = NoFrame;
    private bool _updatesEveryFrameSince;

    public override UpdateSleepTime Update()
    {
        var now = GameEngine.GameLogic.CurrentFrame;
        var steps = _counterFrame == NoFrame || !_updatesEveryFrameSince ? 1u : now.Value - _counterFrame.Value;
        var value = Advance(_framesUntilNextScan, steps);

        _framesUntilNextScan = value;
        _counterFrame = now;
        _updatesEveryFrameSince = true;

        // The countdown reaches zero on the update at now + value and resets on the following frame, which is the next wake.
        // TODO(Port): Find healing on reset.
        return UpdateSleepTime.Frames(value + LogicFrameSpan.One);
    }

    // Applies the per-frame rule for `steps` frames: zero resets to ScanRate, otherwise the countdown decrements.
    private LogicFrameSpan Advance(LogicFrameSpan value, uint steps)
    {
        var scanRate = _moduleData.ScanRate.Value;
        if (steps <= value.Value)
        {
            return new LogicFrameSpan(value.Value - steps);
        }

        // Past zero the countdown cycles ScanRate, ScanRate - 1, ..., 0 with a period of ScanRate + 1.
        return new LogicFrameSpan(scanRate - ((steps - value.Value - 1) % (scanRate + 1)));
    }

    // Applies the frames after _counterFrame up to and including lastFrame, when the per-frame rule would have stepped them.
    private void MaterializeThrough(uint lastFrame)
    {
        if (!_updatesEveryFrameSince || _counterFrame == NoFrame || lastFrame <= _counterFrame.Value)
        {
            return;
        }

        _framesUntilNextScan = Advance(_framesUntilNextScan, lastFrame - _counterFrame.Value);
        _counterFrame = new LogicFrame(lastFrame);
    }

    // The countdown a save holds at the frame boundary `frame`, which is the value after frame - 1.
    internal LogicFrameSpan CountdownAfterFrame(uint frame)
    {
        if (frame == 0 || !_updatesEveryFrameSince || _counterFrame == NoFrame || frame - 1 <= _counterFrame.Value)
        {
            return _framesUntilNextScan;
        }

        return Advance(_framesUntilNextScan, frame - 1 - _counterFrame.Value);
    }

    // Called when the object's disabled state changes. The old per-frame code skipped Update while the object was
    // disabled, so the countdown froze: the frames before a disable are applied here, and the next enabled update steps once.
    // Known limit: an object disabled on the same frame as this module's old turn had already passed still steps that frame in the old code.
    internal void OnDisabledStateChanged(bool disabled)
    {
        var logic = GameEngine.GameLogic;
        var now = logic.CurrentFrame;
        if (disabled && now.Value > 0)
        {
            MaterializeThrough(now.Value - 1);
        }

        _updatesEveryFrameSince = false;

        // While disabled, GameLogic re-arms the module for the next frame, so UnDisable only needs a wake for a module that is asleep.
        var wakeLimit = disabled ? now : now + LogicFrameSpan.One;
        if (NextCallFrame > wakeLimit)
        {
            logic.AwakenUpdateModule(GameObject, this, now);
        }
    }

    internal override void Load(StatePersister reader)
    {
        reader.PersistVersion(1);

        reader.BeginObject("Base");
        base.Load(reader);
        reader.EndObject();

        if (reader.Mode == StatePersistMode.Write)
        {
            var frame = GameEngine.GameLogic.CurrentFrame.Value;
            if (frame > 0)
            {
                MaterializeThrough(frame - 1);
            }
        }

        reader.PersistLogicFrameSpan(ref _framesUntilNextScan);

        if (reader.Mode == StatePersistMode.Read)
        {
            // A loaded countdown is the value after frame - 1. A checkpoint from the per-frame code loads the same way.
            // GameObject loads its disabled flags before its modules, so the skip test below sees the saved state.
            var frame = GameEngine.GameLogic.CurrentFrame.Value;
            _counterFrame = frame == 0 ? NoFrame : new LogicFrame(frame - 1);

            var disabledFlags = GameObject.DisabledFlags;
            _updatesEveryFrameSince = !disabledFlags.AnyBitSet || disabledFlags.Intersects(DisabledTypesToProcess);
        }
    }
}

/// <summary>
/// Searches for a nearby healing station. AI only.
/// </summary>
public sealed class AutoFindHealingUpdateModuleData : UpdateModuleData
{
    internal static AutoFindHealingUpdateModuleData Parse(IniParser parser) => parser.ParseBlock(FieldParseTable);

    private static readonly IniParseTable<AutoFindHealingUpdateModuleData> FieldParseTable = new IniParseTable<AutoFindHealingUpdateModuleData>
    {
        { "ScanRate", (parser, x) => x.ScanRate = parser.ParseTimeMillisecondsToLogicFrames() },
        { "ScanRange", (parser, x) => x.ScanRange = parser.ParseInteger() },
        { "NeverHeal", (parser, x) => x.NeverHeal = parser.ParseFloat() },
        { "AlwaysHeal", (parser, x) => x.AlwaysHeal = parser.ParseFloat() }
    };

    public LogicFrameSpan ScanRate { get; private set; }
    public int ScanRange { get; private set; }
    public float NeverHeal { get; private set; }
    public float AlwaysHeal { get; private set; }

    internal override BehaviorModule CreateModule(GameObject gameObject, IGameEngine gameEngine)
    {
        return new AutoFindHealingUpdate(gameObject, gameEngine, this);
    }
}

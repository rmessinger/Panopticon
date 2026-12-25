#nullable enable

using System;
using System.Collections.Generic;
using ImGuiNET;
using Panopticon.Content;
using Panopticon.Data.Ini;
using Panopticon.Diagnostics.Util;
using Panopticon.FX;
using Panopticon.Mathematics;

namespace Panopticon.Logic.Object;

public class SlowDeathBehavior : UpdateModule, IDieModule
{
    private readonly SlowDeathBehaviorModuleData _moduleData;

    private bool _isDying;
    private SlowDeathPhase? _phase;
    private bool _passedMidpoint;
    private LogicFrame _sinkStartTime;
    private LogicFrame _midpointTime;
    private LogicFrame _destructionTime;

    private uint _frameSinkStart;
    private uint _frameMidpoint;
    private uint _frameDestruction;
    private float _slowDeathScale;
    private SlowDeathBehaviorFlags _flags;

    public int ProbabilityModifier => _moduleData.ProbabilityModifier;

    /// <summary>
    /// Leaves the corpse where it fell: it never sinks and is never destroyed. For scripted
    /// captures only; not persisted. Subclasses with their own update ignore it.
    /// </summary>
    internal bool KeepCorpse { get; set; }

    internal SlowDeathBehavior(GameObject gameObject, IGameEngine gameEngine, SlowDeathBehaviorModuleData moduleData)
        : base(gameObject, gameEngine)
    {
        _moduleData = moduleData;
    }

    public bool IsDieApplicable(in DamageInfoInput damageInput) =>
        _moduleData.DieData.IsDieApplicable(damageInput, GameObject);

    public int GetProbabilityModifier(in DamageInfoOutput damageOutput)
    {
        // Calculating how far past dead we ewre allows us to pick more
        // spectacular deaths when severely killed, and more sedate ones when
        // only slightly killed. For example:
        // 200 hp max, had 10 left, took 50 damage, 40 overkill, (40/200) * 100 = 20 overkill %
        var overkillDamage = damageOutput.ActualDamageDealt - damageOutput.ActualDamageClipped;
        var overkillPercent = (float)overkillDamage / GameObject.BodyModule.MaxHealth;
        var overkillModifier = (int)(overkillPercent * _moduleData.ModifierBonusPerOverkillPercent);

        return Math.Max(_moduleData.ProbabilityModifier + overkillModifier, 1);
    }

    public virtual void OnDie(in DamageInfoInput damageInput)
    {
        if (!_moduleData.DieData.IsDieApplicable(damageInput, GameObject))
        {
            return;
        }

        _isDying = true;

        GameObject.ModelConditionFlags.Set(ModelConditionFlag.Dying, true);

        // TODO: ProbabilityModifier

        var destructionDelay = GetDelayWithVariance(_moduleData.DestructionDelay, _moduleData.DestructionDelayVariance);
        _midpointTime = GameEngine.GameLogic.CurrentFrame + (destructionDelay / 2.0f);
        _destructionTime = GameEngine.GameLogic.CurrentFrame + destructionDelay;

        _sinkStartTime = GameEngine.GameLogic.CurrentFrame + GetDelayWithVariance(_moduleData.SinkDelay, _moduleData.SinkDelayVariance);

        // TODO: Decay
        // TODO: Fling

        // Wakes a parked module for the next logic tick. Times above are absolute, so the per-frame Update() adds no drift.
        SetWakeFrame(UpdateSleepTime.None);

        ExecutePhaseActions(SlowDeathPhase.Initial);
    }

    public void BeginSlowDeath(in DamageInfoInput damageInput)
    {
        // TODO(Port): Implement this.
    }

    private LogicFrameSpan GetDelayWithVariance(LogicFrameSpan delay, LogicFrameSpan variance)
    {
        var randomMultiplier = GameEngine.GameLogic.Random.NextSingle(-1.0f, 1.0f);
        return delay + (variance * (float)randomMultiplier);
    }

    private void ExecutePhaseActions(SlowDeathPhase phase)
    {
        _phase = phase;

        if (_moduleData.OCLs.TryGetValue(phase, out var ocl) && ocl != null)
        {
            GameEngine.ObjectCreationLists.Create(ocl.Value, GameObject, GameEngine);
        }

        if (_moduleData.FXs.TryGetValue(phase, out var fx) && fx != null)
        {
            fx.Value.Execute(
                new FXListExecutionContext(
                    GameObject.Rotation,
                    GameObject.Translation,
                    GameEngine));
        }

        // TODO: Weapon
    }

    // Exact type only: Jet and Helicopter subtypes have their own Update() states.
    internal override bool IsPureIdleNoOp => GetType() == typeof(SlowDeathBehavior) && !_isDying;

    // OnDie wakes the parked module for the next logic tick.
    internal override UpdateSleepTime IdleWakeDelay => UpdateSleepTime.Forever;

    public override UpdateSleepTime Update()
    {
        if (!_isDying)
        {
            // TODO(Port): Use correct value.
            return UpdateSleepTime.None;
        }

        // TODO: SlowDeathPhase.HitGround

        // Midpoint
        if (!_passedMidpoint && GameEngine.GameLogic.CurrentFrame >= _midpointTime)
        {
            ExecutePhaseActions(SlowDeathPhase.Midpoint);
            _passedMidpoint = true;
        }

        if (KeepCorpse)
        {
            return UpdateSleepTime.None;
        }

        // Destruction
        if (GameEngine.GameLogic.CurrentFrame >= _destructionTime)
        {
            ExecutePhaseActions(SlowDeathPhase.Final);
            GameObject.ModelConditionFlags.Set(ModelConditionFlag.Dying, false);
            GameEngine.GameLogic.DestroyObject(GameObject);
            _isDying = false;
        }

        // Sinking
        if (GameEngine.GameLogic.CurrentFrame >= _sinkStartTime)
        {
            GameObject.VerticalOffset -= _moduleData.SinkRate;
        }

        // TODO(Port): Use correct value.
        return UpdateSleepTime.None;
    }

    internal override void DrawInspector()
    {
        if (_phase == null)
        {
            ImGui.LabelText("Phase", "<not dying>");
        }
        else
        {
            var phase = _phase.Value;
            if (ImGuiUtility.ComboEnum("Phase", ref phase))
            {
                _phase = phase;
            }
        }
    }

    internal override void Load(StatePersister reader)
    {
        reader.PersistVersion(1);

        reader.BeginObject("Base");
        base.Load(reader);
        reader.EndObject();

        // The version-1 layout stores the dying timeline in the _frame* fields and _flags. The runtime
        // state lives in the _*Time/_isDying/_passedMidpoint fields, so map between them around the persist.
        if (reader.Mode == StatePersistMode.Write)
        {
            CopyRuntimeStateToPersisted();
        }

        reader.PersistFrame(ref _frameSinkStart);
        reader.PersistFrame(ref _frameMidpoint);
        reader.PersistFrame(ref _frameDestruction);
        reader.PersistSingle(ref _slowDeathScale);
        reader.PersistEnumFlags(ref _flags);

        if (reader.Mode == StatePersistMode.Read)
        {
            CopyPersistedStateToRuntime();
        }
    }

    private void CopyRuntimeStateToPersisted()
    {
        _frameSinkStart = _sinkStartTime.Value;
        _frameMidpoint = _midpointTime.Value;
        _frameDestruction = _destructionTime.Value;

        _flags = SlowDeathBehaviorFlags.None;
        if (_isDying)
        {
            _flags |= SlowDeathBehaviorFlags.BegunSlowDeath;
        }

        if (_passedMidpoint)
        {
            _flags |= SlowDeathBehaviorFlags.ReachedMidpoint;
        }
    }

    private void CopyPersistedStateToRuntime()
    {
        _sinkStartTime = new LogicFrame(_frameSinkStart);
        _midpointTime = new LogicFrame(_frameMidpoint);
        _destructionTime = new LogicFrame(_frameDestruction);

        _isDying = _flags.HasFlag(SlowDeathBehaviorFlags.BegunSlowDeath);
        _passedMidpoint = _flags.HasFlag(SlowDeathBehaviorFlags.ReachedMidpoint);

        if (_isDying)
        {
            // Dying flags and phase are not persisted with the module, so rebuild them from the timeline.
            _phase = _passedMidpoint ? SlowDeathPhase.Midpoint : SlowDeathPhase.Initial;
            GameObject.ModelConditionFlags.Set(ModelConditionFlag.Dying, true);

            // A dying module must not stay parked. This is a no-op when the persisted wake is already the next frame.
            SetWakeFrame(UpdateSleepTime.None);
        }
        else
        {
            _phase = null;
        }
    }

    [Flags]
    private enum SlowDeathBehaviorFlags
    {
        None = 0,
        BegunSlowDeath = 1,
        ReachedMidpoint = 2,
    }
}

public class SlowDeathBehaviorModuleData : UpdateModuleData
{
    public override ModuleKinds ModuleKinds => ModuleKinds.Update | ModuleKinds.Die;

    internal static SlowDeathBehaviorModuleData Parse(IniParser parser) => parser.ParseBlock(FieldParseTable);

    internal static readonly IniParseTable<SlowDeathBehaviorModuleData> FieldParseTable =
        new IniParseTableChild<SlowDeathBehaviorModuleData, DieLogicData>(x => x.DieData, DieLogicData.FieldParseTable)
        .Concat(new IniParseTable<SlowDeathBehaviorModuleData>
        {
            { "DeathFlags", (parser, x) => x.DeathFlags = parser.ParseEnumFlags<DeathFlags>() },
            { "ProbabilityModifier", (parser, x) => x.ProbabilityModifier = parser.ParseInteger() },
            { "ModifierBonusPerOverkillPercent", (parser, x) => x.ModifierBonusPerOverkillPercent = parser.ParsePercentage() },
            { "SinkRate", (parser, x) => x.SinkRate = parser.ParseVelocityToLogicFrames() },
            { "SinkDelay", (parser, x) => x.SinkDelay = parser.ParseTimeMillisecondsToLogicFrames() },
            { "SinkDelayVariance", (parser, x) => x.SinkDelayVariance = parser.ParseTimeMillisecondsToLogicFrames() },
            { "DestructionDelay", (parser, x) => x.DestructionDelay = parser.ParseTimeMillisecondsToLogicFrames() },
            { "DestructionDelayVariance", (parser, x) => x.DestructionDelayVariance = parser.ParseTimeMillisecondsToLogicFrames() },
            { "FlingForce", (parser, x) => x.FlingForce = parser.ParseInteger() },
            { "FlingForceVariance", (parser, x) => x.FlingForceVariance = parser.ParseInteger() },
            { "FlingPitch", (parser, x) => x.FlingPitch = parser.ParseInteger() },
            { "FlingPitchVariance", (parser, x) => x.FlingPitchVariance = parser.ParseInteger() },
            { "OCL", (parser, x) => x.OCLs[parser.ParseEnum<SlowDeathPhase>()] = parser.ParseObjectCreationListReference() },
            { "FX", (parser, x) => x.FXs[parser.ParseEnum<SlowDeathPhase>()] = parser.ParseFXListReference() },
            { "Weapon", (parser, x) => x.Weapons[parser.ParseEnum<SlowDeathPhase>()] = parser.ParseAssetReference() },
            { "FadeDelay", (parser, x) => x.FadeDelay = parser.ParseInteger() },
            { "FadeTime", (parser, x) => x.FadeTime = parser.ParseInteger() },
            { "Sound", (parser, x) => x.Sound = parser.ParseString() },
            { "DecayBeginTime", (parser, x) => x.DecayBeginTime = parser.ParseInteger() },
            { "ShadowWhenDead", (parser, x) => x.ShadowWhenDead = parser.ParseBoolean() },
            { "DoNotRandomizeMidpoint", (parser, x) => x.DoNotRandomizeMidpoint = parser.ParseBoolean() }
        });

    public DieLogicData DieData { get; } = new();

    public int ProbabilityModifier { get; private set; } = 100;
    public Percentage ModifierBonusPerOverkillPercent { get; private set; }
    public float SinkRate { get; private set; }
    public LogicFrameSpan SinkDelay { get; private set; }
    public LogicFrameSpan SinkDelayVariance { get; private set; }
    public LogicFrameSpan DestructionDelay { get; internal set; }
    public LogicFrameSpan DestructionDelayVariance { get; private set; }
    public int FlingForce { get; private set; }
    public int FlingForceVariance { get; private set; }
    public int FlingPitch { get; private set; }
    public int FlingPitchVariance { get; private set; }

    public Dictionary<SlowDeathPhase, LazyAssetReference<ObjectCreationList>?> OCLs { get; } = new Dictionary<SlowDeathPhase, LazyAssetReference<ObjectCreationList>?>();
    public Dictionary<SlowDeathPhase, LazyAssetReference<FXList>?> FXs { get; } = new Dictionary<SlowDeathPhase, LazyAssetReference<FXList>?>();
    public Dictionary<SlowDeathPhase, string> Weapons { get; } = new Dictionary<SlowDeathPhase, string>();

    [AddedIn(SageGame.Bfme)]
    public DeathFlags DeathFlags { get; private set; }

    [AddedIn(SageGame.Bfme)]
    public int FadeDelay { get; private set; }

    [AddedIn(SageGame.Bfme)]
    public int FadeTime { get; private set; }

    [AddedIn(SageGame.Bfme)]
    public string? Sound { get; private set; }

    [AddedIn(SageGame.Bfme)]
    public int DecayBeginTime { get; private set; }

    [AddedIn(SageGame.Bfme)]
    public bool ShadowWhenDead { get; private set; }

    [AddedIn(SageGame.Bfme2Rotwk)]
    public bool DoNotRandomizeMidpoint { get; private set; }

    internal override BehaviorModule CreateModule(GameObject gameObject, IGameEngine gameEngine)
    {
        return new SlowDeathBehavior(gameObject, gameEngine, this);
    }
}

public enum SlowDeathPhase
{
    [IniEnum("INITIAL")]
    Initial,

    [IniEnum("MIDPOINT")]
    Midpoint,

    [IniEnum("FINAL")]
    Final,

    [IniEnum("HIT_GROUND")]
    HitGround
}

[AddedIn(SageGame.Bfme)]
[Flags]
public enum DeathFlags
{
    None = 0,

    [IniEnum("DEATH_1")]
    Death1 = 1 << 0,

    [IniEnum("DEATH_2")]
    Death2 = 1 << 1,

    [IniEnum("DEATH_3")]
    Death3 = 1 << 2,

    [IniEnum("DEATH_4")]
    Death4 = 1 << 3,

    [IniEnum("DEATH_5")]
    Death5 = 1 << 4,
}

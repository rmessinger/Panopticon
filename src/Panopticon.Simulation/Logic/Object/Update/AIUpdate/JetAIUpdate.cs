using System;
using System.Collections.Generic;
using System.Numerics;
using Panopticon.Data.Ini;
using Panopticon.Logic.AI;
using Panopticon.Logic.AI.AIStates;
using Panopticon.Mathematics;

namespace Panopticon.Logic.Object;

public sealed class JetAIUpdate : AIUpdate
{
    public GameObject Base;
    internal override JetAIUpdateModuleData ModuleData { get; }

    private Vector3 _currentTargetPoint;
    private bool _unparkingRequested;
    private bool _dyingCleanupReported;
    private Vector3 _previousJetArrivalPosition;
    private Vector3 _previousJetArrivalDestination;
    private LogicFrame? _previousJetArrivalFrame;

    private Queue<string> _pathToStart;
    private Queue<string> _pathToParking;
    private string _currentTaxiingTarget;

    public JetAIState CurrentJetAIState;

    private LogicFrame _waitUntil;

    private bool _afterburnerEnabled;

    private Vector3 _positionSomething;

    private uint _unknownInt6;
    private uint _unknownInt7;
    private uint _unknownInt8;
    private uint _unknownInt9;
    private uint _unknownInt10;
    private uint _unknownInt11;
    private bool _unknownBool5;

    private readonly UnknownStateData _stateData = new();

    public enum JetAIState
    {
        JustCreated, //TODO: better name
        MovingToParkingPlace,
        ReachedParkingPlace,
        Rotating, //TODO: better name
        Parked,
        MovingTowardsStart,
        PreparingStart,
        Starting,
        Started,
        MovingTowardsTarget,
        ReachedTargetPoint,
        Landing,
        ReturningToBase,
        MovingBackToHangar
    }

    internal JetAIUpdate(GameObject gameObject, IGameEngine gameEngine, JetAIUpdateModuleData moduleData)
        : base(gameObject, gameEngine, moduleData)
    {
        ModuleData = moduleData;
        CurrentJetAIState = JetAIState.Parked;
    }

    /// <summary>
    /// Whether the attack run is currently using <see cref="JetAIUpdateModuleData.AttackLocomotorType"/>.
    /// Derived state (the weapon target and current locomotor set are themselves persisted), so
    /// it is not persisted.
    /// </summary>
    private bool _attackLocomotorActive;

    // Retail Path::computeFlightDistToGoal accepts pass-destination arrivals; bound lateral misses to CloseEnoughDist.
    protected internal override bool HasFlownThroughDestination(in Vector3 destination, float closeEnoughDist)
    {
        var locomotor = CurrentLocomotor;
        var weapon = GameObject.CurrentWeapon;
        var eligible = CurrentJetAIState == JetAIState.MovingTowardsTarget
            && ModuleData.KeepsParkingSpaceWhenAirborne
            && locomotor?.Appearance == LocomotorAppearance.Wings
            && !locomotor.LocomotorTemplate.CloseEnoughDist3D
            && !_attackLocomotorActive
            && weapon?.CurrentTarget is not { IsDestroyed: false };
        var frame = GameEngine.GameLogic.CurrentFrame;
        var passed = false;

        if (eligible
            && _previousJetArrivalFrame is { } previousFrame
            && previousFrame == frame - 1
            && _previousJetArrivalDestination == destination)
        {
            var previous = new Vector2(_previousJetArrivalPosition.X, _previousJetArrivalPosition.Y);
            var current = new Vector2(GameObject.Translation.X, GameObject.Translation.Y);
            var goal = new Vector2(destination.X, destination.Y);
            var segment = current - previous;
            var segmentLengthSquared = segment.LengthSquared();
            var fraction = segmentLengthSquared <= float.Epsilon
                ? 0
                : Math.Clamp(Vector2.Dot(goal - previous, segment) / segmentLengthSquared, 0, 1);
            var closest = previous + (segment * fraction);
            passed = Vector2.DistanceSquared(closest, goal) <= closeEnoughDist * closeEnoughDist;
        }

        if (eligible)
        {
            _previousJetArrivalPosition = GameObject.Translation;
            _previousJetArrivalDestination = destination;
            _previousJetArrivalFrame = frame;
        }
        else
        {
            _previousJetArrivalFrame = null;
        }

        return passed;
    }

    /// <summary>
    /// Attack pursuit: a jet whose current weapon target is out of range flies toward it, on the
    /// attack locomotor when the object defines one; AIUpdate's base movement then stops the jet
    /// and the weapon fires once the target is in range. Jets parked at an airfield do not fly
    /// directly: the taxi/takeoff flow below (driven by <see cref="SetTargetPoint"/>'s
    /// unpark request) delivers them into the air first, and pursuit takes over once airborne.
    /// Jets with no airfield (spawned directly, e.g. map objects and the validation ground) start
    /// pursuing immediately.
    /// </summary>
    private void UpdateAttackPursuit()
    {
        var weapon = GameObject.CurrentWeapon;
        var target = weapon?.CurrentTarget;

        if (target != null && !target.IsDestroyed && !weapon!.HasValidTarget)
        {
            var canFlyDirect = Base == null
                || CurrentJetAIState is JetAIState.Started
                    or JetAIState.MovingTowardsTarget
                    or JetAIState.ReachedTargetPoint
                    or JetAIState.ReturningToBase
                    or JetAIState.Landing;

            if (!canFlyDirect)
            {
                return;
            }

            if (!_attackLocomotorActive
                && ModuleData.AttackLocomotorType is not (LocomotorSetType.Invalid or LocomotorSetType.Normal))
            {
                SetLocomotor(ModuleData.AttackLocomotorType);
                _attackLocomotorActive = true;
            }

            base.SetTargetPoint(target.TargetPosition);
        }
        else if (_attackLocomotorActive)
        {
            _attackLocomotorActive = false;
            SetLocomotor(LocomotorSetType.Normal);
        }
    }

    internal override void Load(StatePersister reader)
    {
        reader.PersistVersion(2);
        reader.BeginObject("Base");
        base.Load(reader);
        reader.EndObject();

        _previousJetArrivalFrame = null;
        reader.PersistVector3(ref _positionSomething);

        reader.PersistObject(_stateData);

        reader.PersistUInt32(ref _unknownInt6); // 255, probably frameSomething
        reader.PersistUInt32(ref _unknownInt7); // 255, probably frameSomething
        reader.PersistUInt32(ref _unknownInt8); // 0
        reader.PersistUInt32(ref _unknownInt9); // 1
        reader.PersistUInt32(ref _unknownInt10); // 0
        reader.PersistUInt32(ref _unknownInt11); // 6

        reader.PersistBoolean(ref _unknownBool5);
    }

    internal override void SetTargetPoint(Vector3 targetPoint, bool asyncEligible = false)
    {
        if (ModuleData.KeepsParkingSpaceWhenAirborne) // check if not a helicopter
        {
            switch (CurrentJetAIState)
            {
                case JetAIState.JustCreated:
                case JetAIState.MovingToParkingPlace:
                case JetAIState.ReachedParkingPlace:
                case JetAIState.Rotating:
                case JetAIState.Parked:
                case JetAIState.MovingTowardsStart:
                case JetAIState.Starting:
                case JetAIState.MovingBackToHangar:
                    _currentTargetPoint = targetPoint;
                    _unparkingRequested = true;
                    return;
                case JetAIState.Started:
                case JetAIState.MovingTowardsTarget:
                case JetAIState.ReachedTargetPoint:
                case JetAIState.ReturningToBase:
                    CurrentJetAIState = JetAIState.MovingTowardsTarget;
                    break;
            }
        }

        base.SetTargetPoint(targetPoint, asyncEligible);
    }

    // WI-N4-02: aircraft taxi/takeoff movement keeps synchronous paths.
    internal override bool SupportsAsyncOrderPaths => false;

    public override UpdateSleepTime Update()
    {
        UpdateAttackPursuit();

        var sleepTime = base.Update();

        if (!ModuleData.KeepsParkingSpaceWhenAirborne)
        {
            return sleepTime; // helicopters are way more simple (at least for now)
        }

        if (Base == null)
        {
            // fix for mapObject aircrafts etc (e.g. ZH shellmap)
            // TODO: handle scenario of a destroyed airfield
            return sleepTime;
        }

        var parkingPlaceBehavior = Base.FindBehavior<ParkingPlaceBehaviour>();

        if (GameObject.ModelConditionFlags.Get(ModelConditionFlag.Dying))
        {
            // A dying aircraft must not keep flying the parking state machine: the slot
            // cleanup below would race the landing flow (ReportInbound re-assigns a slot
            // that the cleanup then clears again, so ReportLanded finds no hangar).
            if (!_dyingCleanupReported)
            {
                _dyingCleanupReported = true;
                var clearedSlot = parkingPlaceBehavior.ClearObjectFromSlot(GameObject.Id);
                if (clearedSlot >= 0)
                {
                    Base.ProductionUpdate?.CloseDoor(clearedSlot);
                }
            }

            return sleepTime;
        }

        var isMoving = GameObject.ModelConditionFlags.Get(ModelConditionFlag.Moving);

        var trans = GameObject.Translation;

        var terrainHeight = GameEngine.Terrain.HeightMap.GetHeight(trans.X, trans.Y);

        switch (CurrentJetAIState)
        {
            case JetAIState.JustCreated:
                var parkingTransform = parkingPlaceBehavior.GetParkingTransform(GameObject.Id);
                var parkingOffset = Vector4.Transform(new Vector4(ModuleData.ParkingOffset, 0, 0, 1),
                    parkingTransform.Rotation).ToVector3();
                base.SetTargetPoint(Base.ToWorldspace(parkingTransform.Translation + parkingOffset));
                CurrentJetAIState = JetAIState.MovingToParkingPlace;
                break;

            case JetAIState.MovingToParkingPlace:
                ScrubLateralDrift();
                if (isMoving)
                {
                    break;
                }

                CurrentJetAIState = JetAIState.ReachedParkingPlace;
                break;

            case JetAIState.ReachedParkingPlace:
                var createTransform = Base.ToWorldspace(parkingPlaceBehavior.GetUnitCreateTransform(GameObject.Id));
                SetTargetDirection(createTransform.LookDirection);
                CurrentJetAIState = JetAIState.Rotating;
                break;

            case JetAIState.Rotating:
                if (isMoving)
                {
                    break;
                }

                //base.SetTargetPoint(GameObject.Transform.Translation + GameObject.Transform.LookDirection * _moduleData.ParkingOffset);
                parkingPlaceBehavior.ReportParkedIdle(GameObject.Id, GameEngine.GameLogic.CurrentFrame);
                CurrentJetAIState = JetAIState.Parked;
                break;

            case JetAIState.Parked:
                if (_unparkingRequested)
                {
                    if (!parkingPlaceBehavior.ReportReadyToTaxi(GameObject.Id, out var runway))
                    {
                        break;
                    }

                    _pathToStart = parkingPlaceBehavior.GetPathToRunway(GameObject.Id, runway);
                    CurrentJetAIState = JetAIState.MovingTowardsStart;
                    _unparkingRequested = false;
                }

                break;

            case JetAIState.MovingTowardsStart:
                ScrubLateralDrift();
                if (isMoving || ProcessWaypointPath(parkingPlaceBehavior, _pathToStart))
                {
                    break;
                }

                parkingPlaceBehavior.ReportEngineRunUp(GameObject.Id);
                CurrentJetAIState = JetAIState.PreparingStart;
                _waitUntil = GameEngine.GameLogic.CurrentFrame + ModuleData.TakeoffPause;
                break;

            case JetAIState.PreparingStart:
                if (GameEngine.GameLogic.CurrentFrame < _waitUntil)
                {
                    break;
                }

                SetLocomotor(LocomotorSetType.Normal);
                GameObject.ModelConditionFlags.Set(ModelConditionFlag.JetExhaust, true);
                GameObject.ModelConditionFlags.Set(ModelConditionFlag.JetAfterburner, true);
                _afterburnerEnabled = true;
                var endPointPosition =
                    Base.ToWorldspace(parkingPlaceBehavior.GetRunwayEndPoint(GameObject.Id));
                base.SetTargetPoint(endPointPosition);
                AddTargetPoint(_currentTargetPoint);
                CurrentJetAIState = JetAIState.Starting;
                CurrentLocomotor.LiftFactor = 0;
                break;

            case JetAIState.Starting:
                ScrubLateralDrift();
                var speed = GameObject.Physics?.Velocity.Length() ?? 0.0f;
                var speedPercentage = speed / CurrentLocomotor.GetMaxSpeedForCondition(GameObject.BodyModule.DamageState);
                CurrentLocomotor.LiftFactor = speedPercentage;

                var runwayEnd = Base.ToWorldspace(parkingPlaceBehavior.GetRunwayEndPoint(GameObject.Id));
                var takeoffDirection = GameObject.UnitDirectionVector2D;
                var beyondRunwayEnd = Vector2.Dot(
                    new Vector2(trans.X - runwayEnd.X, trans.Y - runwayEnd.Y),
                    new Vector2(takeoffDirection.X, takeoffDirection.Y)) > 0;
                if (speedPercentage < ModuleData.TakeoffSpeedForMaxLift && !beyondRunwayEnd)
                {
                    break;
                }

                var endedBecauseBeyondRunwayEnd =
                    speedPercentage < ModuleData.TakeoffSpeedForMaxLift && beyondRunwayEnd;
                if (endedBecauseBeyondRunwayEnd
                    && TargetPoints.Count > 1
                    && TargetPoints[0] == runwayEnd)
                {
                    TargetPoints.RemoveAt(0);
                }

                // Runway completion also ends takeoff when speed alone cannot reach the threshold.
                // todo: this actually shouldn't happen until we're above a certain altitude
                parkingPlaceBehavior.ReportDeparted(GameObject.Id);
                CurrentJetAIState = JetAIState.MovingTowardsTarget;
                break;

            case JetAIState.MovingTowardsTarget:
                if (isMoving)
                {
                    if (_afterburnerEnabled && trans.Z - terrainHeight >= CurrentLocomotor.LocomotorTemplate.PreferredHeight)
                    {
                        GameObject.ModelConditionFlags.Set(ModelConditionFlag.JetAfterburner, false);
                        _afterburnerEnabled = false;
                    }

                    break;
                }

                CurrentJetAIState = JetAIState.ReachedTargetPoint;
                _waitUntil = GameEngine.GameLogic.CurrentFrame + ModuleData.ReturnToBaseIdleTime;
                break;

            case JetAIState.ReachedTargetPoint:
                if (GameEngine.GameLogic.CurrentFrame < _waitUntil)
                {
                    break;
                }

                parkingPlaceBehavior.ReportInbound(GameObject.Id);
                var endPosition = Base.ToWorldspace(parkingPlaceBehavior.GetRunwayEndPoint(GameObject.Id));

                base.SetTargetPoint(endPosition);
                CurrentJetAIState = JetAIState.Landing;
                break;
            case JetAIState.Landing:
                parkingPlaceBehavior.ReportLanding(GameObject.Id);
                CurrentJetAIState = JetAIState.ReturningToBase;
                break;

            case JetAIState.ReturningToBase:
                ScrubLateralDrift();
                if (isMoving)
                {
                    break;
                }

                GameObject.ModelConditionFlags.Set(ModelConditionFlag.JetExhaust, false);
                CurrentJetAIState = JetAIState.MovingBackToHangar;
                SetLocomotor(LocomotorSetType.Taxiing);
                var (landedRunway, parkingSlot) = parkingPlaceBehavior.ReportLanded(GameObject.Id);
                _pathToParking = parkingPlaceBehavior.GetPathToHangar(landedRunway, parkingSlot);
                break;

            case JetAIState.MovingBackToHangar:
                ScrubLateralDrift();
                if (isMoving || ProcessWaypointPath(parkingPlaceBehavior, _pathToParking))
                {
                    break;
                }

                CurrentJetAIState = JetAIState.JustCreated;
                break;

        }

        // Retail MinHeight is render-only; clamping logic Z injects downward velocity on ground contact.
        if (ModuleData.ImportedMinHeightIsCruisingHeight && trans.Z - terrainHeight < ModuleData.MinHeight)
        {
            trans.Z = terrainHeight + ModuleData.MinHeight;
            GameObject.SetTranslation(trans);
        }

        return sleepTime;
    }

    internal float GetRenderLift()
    {
        if (ModuleData.ImportedMinHeightIsCruisingHeight)
        {
            return 0;
        }

        var translation = GameObject.Translation;
        var terrainHeight = GameEngine.Terrain.HeightMap.GetHeight(translation.X, translation.Y);
        var heightAboveTerrain = MathF.Max(0, translation.Z - terrainHeight);
        return MathF.Max(0, ModuleData.MinHeight - heightAboveTerrain);
    }

    /// <summary>
    /// Ground taxi waypoints end inside the airfield footprint, and the taxi locomotor's
    /// turn radius at speed exceeds the arrival distance (<c>CloseEnoughDist</c>), so an
    /// aircraft that overshoots a bone keeps circling it without ever arriving. Neither
    /// the ground nor the airborne friction model constrains velocity to the heading, so
    /// leftover lateral velocity makes the body sideslip around the waypoint while the
    /// heading already points at it. Remove the lateral component every update, and stop
    /// outright when the waypoint is close and the heading is far off, letting the
    /// locomotor turn in place before creeping the remaining distance.
    /// </summary>
    private void ScrubLateralDrift()
    {
        GameObject.Physics?.ScrubVelocityLateral2D(GameObject.UnitDirectionVector2D);

        if (TargetPoints.Count == 0)
        {
            return;
        }

        var toTarget = TargetPoints[0] - GameObject.Translation;
        var toTarget2D = new Vector2(toTarget.X, toTarget.Y);
        var distanceSq = toTarget2D.LengthSquared();
        if (distanceSq > MathUtility.Square(2 * AIPathfind.PathfindCellSizeF))
        {
            return;
        }

        var forward = GameObject.UnitDirectionVector2D;
        var forward2D = new Vector2(forward.X, forward.Y);
        var distance = MathF.Sqrt(distanceSq);
        if (distance < 0.001f || forward2D.LengthSquared() < 0.001f)
        {
            return;
        }

        var alignment = Vector2.Dot(toTarget2D, forward2D) / distance;
        const float misalignedCosine = 0.866f; // cos(30 degrees)
        if (alignment < misalignedCosine)
        {
            GameObject.Physics?.ScrubVelocity2D(0);
        }
    }

    private bool ProcessWaypointPath(ParkingPlaceBehaviour parkingPlaceBehavior, Queue<string> path)
    {
        if (_currentTaxiingTarget != null)
        {
            parkingPlaceBehavior.ClearRunway(GameObject.Id);
        }

        if (path.Count > 0)
        {
            var nextPoint = path.Peek();
            if (parkingPlaceBehavior.IsTaxiingPointBlocked(nextPoint))
            {
                _waitUntil = GameEngine.GameLogic.CurrentFrame + ModuleData.TakeoffPause;
                return true;
            }

            if (GameEngine.GameLogic.CurrentFrame < _waitUntil)
            {
                return true;
            }

            _currentTaxiingTarget = nextPoint;
            parkingPlaceBehavior.ReserveRunway(GameObject.Id);
            base.SetTargetPoint(Base.ToWorldspace(parkingPlaceBehavior.GetBoneTranslation(path.Dequeue())));
            return true;
        }

        return false;
    }
}

internal sealed class JetAIUpdateStateMachine : AIUpdateStateMachine
{
    public override JetAIUpdate AIUpdate { get; }

    public JetAIUpdateStateMachine(GameObject gameObject, IGameEngine gameEngine, JetAIUpdate aiUpdate)
        : base(gameObject, gameEngine, aiUpdate)
    {
        AIUpdate = aiUpdate;

        DefineState(JetAIStateIds.CirclingDeadAirfield, new WaitForAirfieldWinchesterState(this), AIStateIds.Idle, AIStateIds.Idle);
    }
}

internal static class JetAIStateIds
{
    public static readonly StateId CirclingDeadAirfield = new(1013);
}

/// <summary>
/// Allows the use of VoiceLowFuel and Afterburner within UnitSpecificSounds section of the object.
/// Requires Kindof = AIRCRAFT.
/// Allows the use of JETEXHAUST JETAFTERBURNER model condition states; this is triggered when
/// it's taking off from the runway.
/// </summary>
public sealed class JetAIUpdateModuleData : AIUpdateModuleData
{
    internal new static JetAIUpdateModuleData Parse(IniParser parser) => parser.ParseBlock(FieldParseTable);

    private new static readonly IniParseTable<JetAIUpdateModuleData> FieldParseTable = AIUpdateModuleData.FieldParseTable
        .Concat(new IniParseTable<JetAIUpdateModuleData>
        {
            { "OutOfAmmoDamagePerSecond", (parser, x) => x.OutOfAmmoDamagePerSecond = parser.ParsePercentage() },
            { "TakeoffSpeedForMaxLift", (parser, x) => x.TakeoffSpeedForMaxLift = parser.ParsePercentage() },
            { "TakeoffDistForMaxLift", (parser, x) => x.TakeoffDistForMaxLift = parser.ParsePercentage() },
            { "TakeoffPause", (parser, x) => x.TakeoffPause = parser.ParseTimeMillisecondsToLogicFrames() },
            { "MinHeight", (parser, x) => x.MinHeight = parser.ParseDistanceFloat() },
            { "NeedsRunway", (parser, x) => x.NeedsRunway = parser.ParseBoolean() },
            { "KeepsParkingSpaceWhenAirborne", (parser, x) => x.KeepsParkingSpaceWhenAirborne = parser.ParseBoolean() },
            { "SneakyOffsetWhenAttacking", (parser, x) => x.SneakyOffsetWhenAttacking = parser.ParseDistanceFloat() },
            { "AttackLocomotorType", (parser, x) => x.AttackLocomotorType = parser.ParseEnum<LocomotorSetType>() },
            { "AttackLocomotorPersistTime", (parser, x) => x.AttackLocomotorPersistTime = parser.ParseInteger() },
            { "AttackersMissPersistTime", (parser, x) => x.AttackersMissPersistTime = parser.ParseInteger() },
            { "ReturnForAmmoLocomotorType", (parser, x) => x.ReturnForAmmoLocomotorType = parser.ParseEnum<LocomotorSetType>() },
            { "ParkingOffset", (parser, x) => x.ParkingOffset = parser.ParseDistanceFloat() },
            { "ReturnToBaseIdleTime", (parser, x) => x.ReturnToBaseIdleTime = parser.ParseTimeMillisecondsToLogicFrames() },
        });

    /// <summary>
    /// Amount of damage, as a percentage of max health, to take per second when out of ammo.
    /// </summary>
    public Percentage OutOfAmmoDamagePerSecond { get; private set; }
    /// <summary>
    /// smaller numbers give more lift sooner when taking off
    /// </summary>
    public Percentage TakeoffSpeedForMaxLift { get; private set; }
    public LogicFrameSpan TakeoffPause { get; private set; }

    /// <summary>
    /// Import seam (WI-M2-02): the typed aircraft materializer constructs this module from
    /// validated interchange fields; runtime behavior is unchanged for parsed definitions.
    /// </summary>
    internal bool ImportedNeedsRunway
    {
        get => NeedsRunway;
        set => NeedsRunway = value;
    }

    internal bool ImportedKeepsParkingSpaceWhenAirborne
    {
        get => KeepsParkingSpaceWhenAirborne;
        set => KeepsParkingSpaceWhenAirborne = value;
    }

    internal float ImportedMinHeight
    {
        get => MinHeight;
        set
        {
            MinHeight = value;
            // Imported heights are flight floors, not ground clearance.
            ImportedMinHeightIsCruisingHeight = true;
        }
    }

    internal bool ImportedMinHeightIsCruisingHeight { get; private set; }

    /// <summary>
    /// Minimum height above terrain, in metres.
    /// </summary>
    public float MinHeight { get; private set; }

    /// <summary>
    /// comanche (helicopter) does not need a runway
    /// </summary>
    public bool NeedsRunway { get; private set; } = true;

    /// <summary>
    /// comanche (helicopter) does not keep its parking space
    /// </summary>
    public bool KeepsParkingSpaceWhenAirborne { get; private set; } = true;
    /// <summary>
    /// this is how far behind us people aim when we are in attack mode
    /// </summary>
    public float SneakyOffsetWhenAttacking { get; private set; }
    public LocomotorSetType AttackLocomotorType { get; private set; }
    /// <summary>
    /// we start slowing down almost immediately
    /// </summary>
    public int AttackLocomotorPersistTime { get; private set; }
    /// <summary>
    /// but remain untargetable fer a bit longer
    /// </summary>
    public int AttackersMissPersistTime { get; private set; }
    public LocomotorSetType ReturnForAmmoLocomotorType { get; private set; }
    /// <summary>
    /// scooch it a little forward so the tail doesn't hit the doors
    /// </summary>
    public float ParkingOffset { get; private set; }
    /// <summary>
    /// if idle for this long, return to base, even if not out of ammo
    /// </summary>
    public LogicFrameSpan ReturnToBaseIdleTime { get; private set; }

    [AddedIn(SageGame.CncGeneralsZeroHour)]
    public Percentage TakeoffDistForMaxLift { get; private set; }

    internal override BehaviorModule CreateModule(GameObject gameObject, IGameEngine gameEngine)
    {
        return new JetAIUpdate(gameObject, gameEngine, this);
    }
}

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.Intrinsics.X86;
using ImGuiNET;
using Panopticon;
using Panopticon.Content;
using Panopticon.Logic.Map;
using Panopticon.Logic.Object;
using Panopticon.Mathematics;
using Panopticon.Simulation.GeneratedBuildings.Integrity;

namespace Panopticon.Logic;

internal sealed class GameLogic : DisposableBase, IGameObjectCollection, IPersistableObject
{
    private readonly IGame _game;
    private readonly ObjectDefinitionLookupTable _objectDefinitionLookupTable;

    private readonly List<GameObject> _objects = new();
    // Owns every live object so DeleteDestroyed unregisters in O(1). Registered once in the constructor, so it is
    // the only entry in this instance's disposable list and disposal order is unchanged.
    private readonly DisposableRegistry<GameObject> _objectDisposables = new();
    private readonly List<GameObject> _objectsForLogicTick = new();
    private ObjectKindIndex _objectKindIndex;

    private readonly Dictionary<string, GameObject> _nameLookup = new();

    private readonly List<GameObject> _destroyList = new();

    private readonly SleepyUpdateList _sleepyUpdates = new();
    private UpdateModule _currentUpdateModule;

    private readonly Dictionary<string, ObjectBuildableType> _techTreeOverrides = new();
    private readonly List<string> _commandSetNamesPrefixedWithCommandButtonIndex = new();

    private LogicFrame _currentFrame;

    public LogicFrame CurrentFrame => _currentFrame;

    internal UpdateModule CurrentUpdateModule => _currentUpdateModule;

    public GameOutcome CurrentOutcome => _game.CurrentOutcome;

    internal event EventHandler<GameObjectLifecycleEventArgs> ObjectLifecycleChanged;

    private uint _rankLevelLimit;

    // object id -> some frame? unsure if order matters for this collection
    private readonly Dictionary<ObjectId, uint> _structuresBeingSold = [];

    internal uint NextObjectId = 1;

    private readonly List<GameObject> _objectsToIterate = new();
    // TODO: This allocates memory. Don't do this.
    public IEnumerable<GameObject> Objects
    {
        get
        {
            // TODO: We can't return _objects directly because it's possible for new objects to be added
            // during iteration. We should instead create new objects in a pending list, like we do for
            // removed objects.
            _objectsToIterate.Clear();
            foreach (var gameObject in _objects)
            {
                if (gameObject != null)
                {
                    _objectsToIterate.Add(gameObject);
                }
            }

            return _objectsToIterate;
        }
    }

    internal IReadOnlyList<GameObject> ObjectsForLogicTick => _objectsForLogicTick;

    public readonly IRandom Random;

    internal uint[] PendingRandomStateWords { get; set; }

    internal void ApplyPendingRandomState()
    {
        if (PendingRandomStateWords is not { } words)
        {
            return;
        }

        PendingRandomStateWords = null;
        if (Random is SageRandom random)
        {
            random.RestoreState(words);
        }
    }

    /// <summary>Structure registration and integrity work queue of generated buildings. Not persisted: restored from the map.</summary>
    internal GeneratedBuildingIntegrityService GeneratedBuildingIntegrity { get; } = new();

    /// <summary>
    /// Attack-move squads (OP #1242). Membership is persisted per soldier and rebuilt on load, so the registry itself
    /// is not saved.
    /// </summary>
    internal AttackMoveSquads AttackMoveSquadRegistry { get; } = new();

    public GameLogic(IGame game)
    {
        _game = game;
        _objectDefinitionLookupTable = new ObjectDefinitionLookupTable(game.AssetStore.ObjectDefinitions);

        Random = game.CreateRandom();

        game.VictorySystem.Attach(this);

        AddDisposable(_objectDisposables);
    }

    public GameObject CreateObject(ObjectDefinition objectDefinition, Player player)
    {
        if (objectDefinition == null)
        {
            // TODO: Is this ever valid?
            return null;
        }

        var gameObject = new GameObject(objectDefinition, _game.GameEngine, player);
        _objectDisposables.Add(gameObject);
        if (!gameObject.Definition.SkipIdleObjectLogicTicks)
        {
            _objectsForLogicTick.Add(gameObject);
        }

        gameObject.Id = new ObjectId(NextObjectId++);

        var now = CurrentFrame;
        if (now == LogicFrame.Zero)
        {
            now = new LogicFrame(1);
        }

        foreach (var module in gameObject.BehaviorModules)
        {
            if (module is UpdateModule updateModule)
            {
                var when = updateModule.NextCallFrame;

                // Note that "when" can be zero here for any update module
                // that didn't bother to call SetWakeFrame in its constructor.
                // This is legal.
                if (when == LogicFrame.Zero)
                {
                    updateModule.NextCallFrame = now;
                }

                DebugUtility.AssertCrash(updateModule.NextCallFrame >= now, $"You may not specify a zero initial sleep time for sleepy modules ({updateModule.NextCallFrame} {now})");

                _sleepyUpdates.Add(updateModule);
            }
        }

        foreach (var module in gameObject.BehaviorModules)
        {
            if (module is ICreateModule createModule)
            {
                createModule.OnCreate();
            }
        }

        if (_game.Scene3D != null)
        {
            _game.Scene3D.Quadtree?.Insert(gameObject);
            _game.Scene3D.Radar?.AddGameObject(gameObject);
        }

        _game.PartitionCellManager?.OnObjectAdded(gameObject);

        gameObject.Owner?.AddOwnedObject(gameObject);

        if (_game is Game concreteGame)
        {
            concreteGame.RaiseObjectCreated(new GameObjectCreatedEventArgs(gameObject));
        }

        return gameObject;
    }

    internal void OnObjectIdChanged(GameObject gameObject, ObjectId oldObjectId)
    {
        if (oldObjectId.IsValid)
        {
            SetObject(oldObjectId, null);
        }

        SetObject(gameObject.Id, gameObject);
        gameObject.Owner?.OnOwnedObjectIdChanged(gameObject);
    }

    private void SetObject(ObjectId objectId, GameObject gameObject)
    {
        while (_objects.Count <= objectId.Index)
        {
            _objects.Add(null);
        }

        var previousObject = _objects[(int)objectId.Index];
        if (previousObject != null)
        {
            _objectKindIndex?.Remove(previousObject);
        }

        _objects[(int)objectId.Index] = gameObject;
        if (gameObject != null)
        {
            _objectKindIndex?.Add(gameObject);
        }
    }

    internal IReadOnlyList<GameObject> GetObjectsByKind(ObjectKinds kind)
    {
        _objectKindIndex ??= new ObjectKindIndex();
        return _objectKindIndex.GetObjectsByKind(kind, _objects);
    }

    internal IReadOnlyList<GameObject> GetObjectsByDefinition(ObjectDefinition definition)
    {
        _objectKindIndex ??= new ObjectKindIndex();
        return _objectKindIndex.GetObjectsByDefinition(definition, _objects);
    }

    public GameObject GetObjectById(ObjectId id)
    {
        return _objects[(int)id.Index];
    }

    public bool TryGetObjectByName(string name, out GameObject gameObject)
    {
        return _nameLookup.TryGetValue(name, out gameObject);
    }

    public void AddNameLookup(GameObject gameObject)
    {
        _nameLookup[gameObject.Name ?? throw new ArgumentException("Cannot add lookup for unnamed object.")] = gameObject;
    }

    private void DestroyAllObjectsNow()
    {
        foreach (var gameObject in _objects)
        {
            if (gameObject != null)
            {
                DestroyObject(gameObject);
            }
        }

        DeleteDestroyed();
    }

    public void DestroyObject(GameObject gameObject)
    {
        if (gameObject.IsDestroyed)
        {
            return;
        }

        _game.Scene3D?.Quadtree.Remove(gameObject);
        _game.Scene3D?.Radar.RemoveGameObject(gameObject);
        gameObject.PartitionObject?.Remove();

        gameObject.Client?.Destroy();

        var owner = gameObject.Owner;
        // A destroyed object must leave no dangling selection reference. Destroy can run without
        // a prior OnDie (e.g. Sell, CancelBuild, scenario teardown), so deselect explicitly here.
        // Idempotent with OnDie's DeselectUnit, which is a no-op if already deselected.
        owner?.DeselectUnit(gameObject);
        owner?.RemoveOwnedObject(gameObject);
        gameObject.RaiseLifecycleEvent(GameObjectLifecycleEventReason.Destroyed, owner, owner);
        gameObject.OnDestroy();

        gameObject.SetObjectStatus(ObjectStatus.Destroyed, true);

        if (_game is Game concreteGame)
        {
            concreteGame.RaiseObjectDestroyed(new GameObjectDestroyedEventArgs(gameObject));
        }

        _destroyList.Add(gameObject);
    }

    internal void RaiseObjectLifecycleChanged(GameObjectLifecycleEventArgs args)
    {
        ObjectLifecycleChanged?.Invoke(this, args);
    }

    internal void RaiseConstructionCompleted(GameObjectConstructionCompletedEventArgs args)
    {
        if (_game is Game concreteGame)
        {
            concreteGame.RaiseConstructionCompleted(args);
        }
    }

    public void DeleteDestroyed()
    {
        var removedFromLogicTick = false;
        foreach (var gameObject in _destroyList)
        {
            removedFromLogicTick |= !gameObject.Definition.SkipIdleObjectLogicTicks;

            if (gameObject.Name != null)
            {
                _nameLookup.Remove(gameObject.Name);
            }

            foreach (var updateModule in gameObject.FindBehaviors<UpdateModule>())
            {
                _sleepyUpdates.Remove(updateModule.IndexInLogic);

                DebugUtility.AssertCrash(updateModule.IndexInLogic == -1, "Hmm, expected index to be -1 here");
            }

            gameObject.Dispose();

            _objectDisposables.Remove(gameObject);

            SetObject(gameObject.Id, null);
        }

        _destroyList.Clear();

        if (removedFromLogicTick)
        {
            // One pass per batch keeps the remaining creation order.
            _objectsForLogicTick.RemoveAll(static gameObject => gameObject.IsDestroyed);
        }
    }

    public void Reset()
    {
        DestroyAllObjectsNow();
        AttackMoveSquadRegistry.Clear();

        NextObjectId = 1;
    }

    public void DeselectObject(GameObject obj, PlayerMaskType playerMask, bool affectClient)
    {
        // TODO(Port): Implement this.
    }

    public void Update()
    {
        var now = _currentFrame;

        while (_sleepyUpdates.Count > 0)
        {
            var updateModule = _sleepyUpdates.Peek();

            if (updateModule.NextCallFrame > now)
            {
                // We're done. Everything else is sleeping.
                // Break from the loop _before_ we pop this item off.
                break;
            }

            // The root is due; warm the cache lines of the predicted next two dispatches.
            _sleepyUpdates.PrefetchUpcoming(now.Value);

            if (updateModule.IsPureIdleNoOp)
            {
                // Same heap position as calling Update() and getting IdleWakeDelay.
                updateModule.NextCallFrame = now + updateModule.IdleWakeDelay.FrameSpan;
                updateModule.OnIdleSleep(now);
                _sleepyUpdates.RequeueDueRoot();
                continue;
            }

            // Default, if it is disabled.
            var sleepLength = UpdateSleepTime.None;

            var disabledMask = updateModule.ParentGameObject.DisabledFlags;
            if (!disabledMask.AnyBitSet || disabledMask.Intersects(updateModule.DisabledTypesToProcess))
            {
                _currentUpdateModule = updateModule;

                sleepLength = updateModule.Update();

                DebugUtility.AssertCrash(sleepLength.FrameSpan > LogicFrameSpan.Zero, "You may not return 0 from an update");
                if (sleepLength.FrameSpan < LogicFrameSpan.One)
                {
                    sleepLength = UpdateSleepTime.None;
                }

                _currentUpdateModule = null;
            }

            // Defer it till the next frame and re-push it.
            updateModule.NextCallFrame = now + sleepLength.FrameSpan;
            _sleepyUpdates.Rebalance(updateModule.IndexInLogic);
        }

        _sleepyUpdates.Validate();

        // Generated building integrity is driven here, not by sleepy updates: buildings are excluded from the idle tick list.
        GeneratedBuildingIntegrity.Tick(_currentFrame);

        _currentFrame++;
        _game.VictorySystem.Tick(_currentFrame);
    }

    // Sleepy update stuff.

    internal void AwakenUpdateModule(GameObject gameObject, UpdateModule updateModule, LogicFrame whenToWakeUp)
    {
        var now = CurrentFrame;
        DebugUtility.AssertCrash(whenToWakeUp >= now, "SetWakeFrame frame is in the past... are you sure this is what you want?");

        if (updateModule == _currentUpdateModule)
        {
            DebugUtility.Crash("You should not call SetWakeFrame() from inside your Update(), because it will be ignored, in favor of the return code from Update");
            return;
        }

        if (whenToWakeUp == updateModule.NextCallFrame)
        {
            // That was easy.
            return;
        }

        if (now > LogicFrame.Zero && updateModule.NextCallFrame == now && whenToWakeUp == now + LogicFrameSpan.One)
        {
            // Subtle but important detail: if we are already awake, and someone
            // calls SetWakeFrame(UpdateSleepTime.None), we don't want to reset
            // our wake frame, since that would prevent us from getting called
            // THIS frame. Since UpdateSleepTime.None really means "wake up as
            // soon as possible", we don't want to change our status if we are
            // already awake.
            return;
        }

        var index = updateModule.IndexInLogic;
        if (IsRegisteredObject(gameObject))
        {
            Ensure.InRange(index, 0, _sleepyUpdates.Count, "Sleepy update module illegal index");

            if (_sleepyUpdates[index] != updateModule)
            {
                throw new InvalidOperationException("Sleepy update module index mismatch");
            }

            // Update the value.
            updateModule.NextCallFrame = whenToWakeUp;

            // Rebalance.
            _sleepyUpdates.Rebalance(index);

            // Validate.
            _sleepyUpdates.Validate();
        }
        else
        {
            if (index != -1)
            {
                throw new ArgumentOutOfRangeException(nameof(index), "Sleepy update module index mismatch");
            }

            // This can happen if stuff happens during object initialization.
            // Fortunately, it's easy to deal with.
            updateModule.NextCallFrame = whenToWakeUp;
        }
    }

    // A registered object occupies the slot named by its id, so this is a constant-time equivalent of _objects.Contains.
    private bool IsRegisteredObject(GameObject gameObject)
    {
        if (gameObject is null)
        {
            // Only test modules built with a null owner reach this. Keeps the legacy Contains(null) answer.
            return _objects.Contains(null);
        }

        var index = gameObject.Id.Index;
        return index < (uint)_objects.Count && ReferenceEquals(_objects[(int)index], gameObject);
    }

    internal int RegisteredObjectCount => _objectDisposables.Count;

    internal bool IsObjectRegisteredForDisposal(GameObject gameObject) => _objectDisposables.Contains(gameObject);

    internal void DrawUpdateModulesDiagnosticTable()
    {
        _sleepyUpdates.DrawDiagnosticTable();
    }

    public void Persist(StatePersister reader)
    {
        var version = reader.PersistVersion(11);

        var currentFrame = _currentFrame.Value;
        reader.PersistUInt32(ref currentFrame);
        _currentFrame = new LogicFrame(currentFrame);

        // Version 11 adds the logic random state so restored runs continue
        // the exact draw stream; retail version 10 saves carry no words here.
        // Read mode only stages the words: recreating the persisted objects
        // consumes draws, so SaveFile applies the state after the full
        // restore completes.
        if (version >= 11)
        {
            var randomWords = new uint[SageRandom.StateWordCount];
            if (reader.Mode == StatePersistMode.Write)
            {
                if (Random is not SageRandom writeableRandom)
                {
                    throw new InvalidStateException();
                }

                writeableRandom.CopyState(randomWords);
            }

            for (var i = 0; i < randomWords.Length; i++)
            {
                reader.PersistUInt32(ref randomWords[i]);
            }

            if (reader.Mode == StatePersistMode.Read)
            {
                PendingRandomStateWords = randomWords;
            }
        }

        // Write mode must assign every object definition an id before the
        // lookup table hits the stream; GetId otherwise appends entries after
        // the table has already been persisted (WI-A1-13).
        if (reader.Mode == StatePersistMode.Write)
        {
            foreach (var gameObject in _objects)
            {
                if (gameObject != null)
                {
                    _objectDefinitionLookupTable.GetId(gameObject.Definition);
                }
            }
        }

        reader.PersistObject(_objectDefinitionLookupTable, "ObjectDefinitions");

        // _objects keeps null slots for destroyed objects; the write loop
        // below skips them, so the persisted count must count live objects
        // only (WI-A1-13).
        var objectsCount = (uint)_objects.Count;
        if (reader.Mode == StatePersistMode.Write)
        {
            foreach (var gameObject in _objects)
            {
                if (gameObject == null)
                {
                    objectsCount--;
                }
            }
        }

        reader.PersistUInt32(ref objectsCount);

        reader.BeginArray("Objects");
        if (reader.Mode == StatePersistMode.Read)
        {
            DestroyAllObjectsNow();
            AttackMoveSquadRegistry.Clear();
            _objects.EnsureCapacity((int)objectsCount);

            for (var i = 0; i < objectsCount; i++)
            {
                reader.BeginObject();

                ushort objectDefinitionId = 0;
                reader.PersistUInt16(ref objectDefinitionId);
                var objectDefinition = _objectDefinitionLookupTable.GetById(objectDefinitionId);

                var gameObject = CreateObject(objectDefinition, null);

                reader.BeginSegment(objectDefinition.Name);

                reader.PersistObject(gameObject, "Object");

                NextObjectId = Math.Max(NextObjectId, gameObject.Id.Index + 1);

                reader.EndSegment();

                reader.EndObject();
            }

            // Every soldier is restored by now, and no update has run yet, so squads are whole before the first scan.
            AttackMoveSquadRegistry.RestoreMemberships(_objects);
            _sleepyUpdates.Remake();
        }
        else
        {
            foreach (var gameObject in _objects)
            {
                if (gameObject == null)
                {
                    continue;
                }

                reader.BeginObject();

                var objectDefinitionId = _objectDefinitionLookupTable.GetId(gameObject.Definition);
                reader.PersistUInt16(ref objectDefinitionId);

                reader.BeginSegment(gameObject.Definition.Name);

                reader.PersistObject(gameObject, "Object");

                reader.EndSegment();

                reader.EndObject();
            }
        }

        reader.EndArray();

        // Don't know why this is duplicated here. It's also loaded by a top-level .sav chunk.
        reader.PersistObject(reader.Game.CampaignManager, "CampaignManager");

        var unknown1 = true;
        reader.PersistBoolean(ref unknown1);
        if (!unknown1)
        {
            throw new InvalidStateException();
        }

        reader.SkipUnknownBytes(2);

        var unknown1_1 = true;
        reader.PersistBoolean(ref unknown1_1);
        if (!unknown1_1)
        {
            throw new InvalidStateException();
        }

        reader.PersistFixedLengthListWithUInt32Count(
            _game.Scene3D.MapFile.PolygonTriggers.Triggers,
            static (StatePersister persister, ref PolygonTrigger item) =>
            {
                persister.BeginObject();

                var id = item.TriggerId;
                persister.PersistUInt32(ref id);

                if (id != item.TriggerId)
                {
                    throw new InvalidStateException();
                }

                persister.PersistObject(item);

                persister.EndObject();
            },
            "PolygonTriggers");

        reader.PersistUInt32(ref _rankLevelLimit);

        reader.PersistDictionaryWithUInt32Count(_structuresBeingSold,
            (StatePersister persister, ref ObjectId objectId, ref uint saleFinishedFrameMaybe) =>
            {
                persister.PersistObjectId(ref objectId);
                persister.PersistUInt32(ref saleFinishedFrameMaybe);
            });

        reader.BeginArray("TechTreeOverrides");
        if (reader.Mode == StatePersistMode.Read)
        {
            while (true)
            {
                reader.BeginObject();

                var objectDefinitionName = "";
                reader.PersistAsciiString(ref objectDefinitionName);

                if (objectDefinitionName == "")
                {
                    reader.EndObject();
                    break;
                }

                ObjectBuildableType buildableStatus = default;
                reader.PersistEnum(ref buildableStatus);

                _techTreeOverrides.Add(
                    objectDefinitionName,
                    buildableStatus);

                reader.EndObject();
            }
        }
        else
        {
            foreach (var techTreeOverride in _techTreeOverrides)
            {
                reader.BeginObject();

                var objectDefinitionName = techTreeOverride.Key;
                reader.PersistAsciiString(ref objectDefinitionName);

                var buildableStatus = techTreeOverride.Value;
                reader.PersistEnum(ref buildableStatus);

                reader.EndObject();
            }

            reader.BeginObject();

            var endString = "";
            reader.PersistAsciiString(ref endString, "ObjectDefinitionName");

            reader.EndObject();
        }

        reader.EndArray();

        var unknownBool1 = true;
        reader.PersistBoolean(ref unknownBool1);
        if (!unknownBool1)
        {
            throw new InvalidStateException();
        }

        var unknownBool2 = true;
        reader.PersistBoolean(ref unknownBool2);
        if (!unknownBool2)
        {
            throw new InvalidStateException();
        }

        var unknownBool3 = true;
        reader.PersistBoolean(ref unknownBool3);
        if (!unknownBool3)
        {
            throw new InvalidStateException();
        }

        var unknown3 = uint.MaxValue;
        reader.PersistUInt32(ref unknown3);
        if (unknown3 != uint.MaxValue)
        {
            throw new InvalidStateException();
        }

        // Command button overrides
        reader.BeginArray("CommandButtonOverrides");
        if (reader.Mode == StatePersistMode.Read)
        {
            while (true)
            {
                var commandSetNamePrefixedWithCommandButtonIndex = "";
                reader.PersistAsciiStringValue(ref commandSetNamePrefixedWithCommandButtonIndex);

                if (commandSetNamePrefixedWithCommandButtonIndex == "")
                {
                    break;
                }

                _commandSetNamesPrefixedWithCommandButtonIndex.Add(commandSetNamePrefixedWithCommandButtonIndex);

                reader.SkipUnknownBytes(1);
            }
        }
        else
        {
            foreach (var commandSetName in _commandSetNamesPrefixedWithCommandButtonIndex)
            {
                var commandSetNameCopy = commandSetName;
                reader.PersistAsciiStringValue(ref commandSetNameCopy);

                reader.SkipUnknownBytes(1);
            }

            var endString = "";
            reader.PersistAsciiStringValue(ref endString);
        }

        reader.EndArray();

        reader.SkipUnknownBytes(4);

        if (version >= 10)
        {
            reader.SkipUnknownBytes(2);
        }
    }
}

internal sealed class ObjectDefinitionLookupTable : IPersistableObject
{
    private readonly ScopedAssetCollection<ObjectDefinition> _objectDefinitions;
    private readonly List<ObjectDefinitionLookupEntry> _entries = new();

    public ObjectDefinitionLookupTable(ScopedAssetCollection<ObjectDefinition> objectDefinitions)
    {
        _objectDefinitions = objectDefinitions;
    }

    public ObjectDefinition GetById(ushort id)
    {
        foreach (var entry in _entries)
        {
            if (entry.Id == id)
            {
                return _objectDefinitions.GetByName(entry.Name);
            }
        }

        throw new InvalidOperationException();
    }

    public ushort GetId(ObjectDefinition objectDefinition)
    {
        foreach (var entry in _entries)
        {
            if (entry.Name == objectDefinition.Name)
            {
                return entry.Id;
            }
        }

        var newEntry = new ObjectDefinitionLookupEntry
        {
            Name = objectDefinition.Name,
            Id = (ushort)_entries.Count
        };

        _entries.Add(newEntry);

        return newEntry.Id;
    }

    public void Persist(StatePersister reader)
    {
        reader.PersistVersion(1);

        reader.PersistListWithUInt32Count(
            _entries,
            static (StatePersister persister, ref ObjectDefinitionLookupEntry item) =>
            {
                persister.PersistObjectValue(ref item);
            });
    }

    private struct ObjectDefinitionLookupEntry : IPersistableObject
    {
        public string Name;
        public ushort Id;

        public void Persist(StatePersister persister)
        {
            persister.PersistAsciiString(ref Name);
            persister.PersistUInt16(ref Id);
        }
    }
}

/// <summary>
/// A binary min-heap of sleepy <see cref="UpdateModule"/>s, ordered by wake frame and phase.
/// </summary>
/// <remarks>
/// The heap holds only primitives: keys and slots by heap index, and the module for each slot in a
/// separate array. Sifts never store object references, so they avoid array covariance checks and GC write barriers.
/// Each module owns a slot, and <see cref="IndexAt"/> maps the slot back to the module's current heap index.
/// </remarks>
internal sealed class SleepyUpdateList
{
    // A sift path never exceeds the heap depth, which is at most 31 levels for an int-indexed heap.
    private const int MaxDepth = 32;

    // Indexed by heap index.
    private uint[] _keys = [];
    private int[] _slots = [];

    // Indexed by slot. Slots are reused before new ones are allocated, so the high-water mark never exceeds capacity.
    private UpdateModule[] _moduleBySlot = [];
    private int[] _indexBySlot = [];
    private readonly Stack<int> _freeSlots = new();
    private int _slotHighWater;
    private int _count;

    public int Count => _count;

    public UpdateModule this[int index]
    {
        get
        {
            ArgumentOutOfRangeException.ThrowIfNegative(index);
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, _count);

            return _moduleBySlot[_slots[index]];
        }
    }

    /// <summary>
    /// Returns the current heap index of the module that owns <paramref name="slot"/>, or -1 if the slot is free.
    /// </summary>
    internal int IndexAt(int slot)
    {
        return _indexBySlot[slot];
    }

    public void Rebalance(int index)
    {
        DebugUtility.AssertCrash(index >= 0 && index < _count, "Bad sleepy index");

        // The caller has just changed the module's wake frame, so the cached key is refreshed here.
        _keys[index] = _moduleBySlot[_slots[index]].Priority;

        index = RebalanceParent(index);
        RebalanceChild(index);
    }

    /// <summary>
    /// Re-sifts the root after its wake frame moved later. Equivalent to <see cref="Rebalance"/>(0):
    /// the root has no parent, and a later key cannot move it up.
    /// </summary>
    public void RequeueDueRoot()
    {
        DebugUtility.AssertCrash(_count > 0, "Bad sleepy index");

        _keys[0] = _moduleBySlot[_slots[0]].Priority;
        RebalanceChild(0);
    }

    // Prefetch hints only: PREFETCHT0 cannot fault, and the hinted addresses are consumed
    // immediately, never stored, so hints cannot change heap state or scheduling.
    internal unsafe void PrefetchUpcoming(uint now)
    {
        if (!Sse.IsSupported || _count < 7)
        {
            return;
        }

        var (next, second) = PredictNextTwoSuccessors(_keys.AsSpan(0, _count));

        // Two ahead: the module's scheduling-state lines. The null-conditional avoids an
        // implicit header read on the speculative hint only.
        if ((_keys[second] >> 2) <= now)
        {
            _moduleBySlot[_slots[second]]?.PrefetchSchedulingState();
        }

        // One ahead: the owner's disabled-state line, read by the dispatch's disabled check.
        if ((_keys[next] >> 2) <= now)
        {
            _moduleBySlot[_slots[next]].ParentGameObject?.PrefetchDisabledState();
        }
    }

    // Pure predictor shared with the tests: identifies the entries the next two pops remove.
    // Mirrors the sift paths: the smaller key wins, ties go to the left child.
    internal static (int Next, int Second) PredictNextTwoSuccessors(ReadOnlySpan<uint> keys)
    {
        var next = keys[1] > keys[2] ? 2 : 1;
        var other = 3 - next;
        var child = (next * 2) + 1;
        if (keys[child] > keys[child + 1])
        {
            child++;
        }

        var second = next == 1
            ? (keys[child] <= keys[other] ? child : other)
            : (keys[other] <= keys[child] ? other : child);

        return (next, second);
    }

    private int RebalanceParent(int index)
    {
        DebugUtility.AssertCrash(index >= 0 && index < _count, "Bad sleepy index");

        // Find the highest ancestor the moving item must reach before moving anything.
        // Ancestor keys are not modified during the walk, so the path matches a swap-based sift.
        var key = _keys[index];
        var slot = _slots[index];
        var top = index;
        var parent = ((top + 1) >> 1) - 1;
        while (parent >= 0 && _keys[parent] > key)
        {
            top = parent;
            parent = ((top + 1) >> 1) - 1;
        }

        // Each ancestor on the path moves down one level, starting from the bottom.
        var hole = index;
        while (hole != top)
        {
            var from = ((hole + 1) >> 1) - 1;
            MoveEntry(from, hole);
            hole = from;
        }

        Place(top, key, slot);
        return top;
    }

    private int RebalanceChild(int index)
    {
        DebugUtility.AssertCrash(index >= 0 && index < _count, "Bad sleepy index");

        // Walk down choosing the smaller child. Ties go to the left child.
        // Child keys are not modified during the walk, so the path matches a swap-based sift.
        var key = _keys[index];
        var slot = _slots[index];
        Span<int> path = stackalloc int[MaxDepth];
        var depth = 0;
        var i = index;
        var child = ((i + 1) << 1) - 1;
        while (child < _count)
        {
            if (child < _count - 1 && _keys[child] > _keys[child + 1])
            {
                ++child;
            }

            if (key <= _keys[child])
            {
                break;
            }

            path[depth++] = child;
            i = child;
            child = ((i + 1) << 1) - 1;
        }

        if (depth == 0)
        {
            return index;
        }

        // Each child on the path moves up one level, starting from the top. Then the moving item goes to the bottom.
        var hole = index;
        for (var step = 0; step < depth; step++)
        {
            var from = path[step];
            MoveEntry(from, hole);
            hole = from;
        }

        Place(hole, key, slot);
        return hole;
    }

    public void Add(UpdateModule updateModule)
    {
        DebugUtility.AssertCrash(updateModule != null, "You may not pass null for sleepy update info");

        if (_count == _keys.Length)
        {
            Grow();
        }

        var index = _count++;
        var slot = AllocateSlot();
        _moduleBySlot[slot] = updateModule;

        updateModule.SleepyList = this;
        updateModule.SleepySlot = slot;

        Place(index, updateModule.Priority, slot);

        RebalanceParent(index);
    }

    public void Remove(int index)
    {
        DebugUtility.AssertCrash(index >= 0 && index < _count, "Bad sleepy index");

        // Free the removed module's slot, move the final item into its place, then rebalance.
        var removedSlot = _slots[index];
        var removed = _moduleBySlot[removedSlot];
        _moduleBySlot[removedSlot] = null;
        _indexBySlot[removedSlot] = -1;
        _freeSlots.Push(removedSlot);
        removed.SleepySlot = -1;
        removed.SleepyList = null;

        var final = _count - 1;
        if (index < final)
        {
            MoveEntry(final, index);
            _count = final;

            Rebalance(index);
        }
        else
        {
            _count = final;
        }
    }

    /// <summary>
    /// Returns the <see cref="UpdateModule"/> at the front of the list,
    /// but does not modify the list.
    /// </summary>
    /// <returns></returns>
    public UpdateModule Peek()
    {
        var updateModule = _moduleBySlot[_slots[0]];

        if (updateModule.IndexInLogic != 0)
        {
            DebugUtility.Crash($"Index mismatch: expected 0, got {updateModule.IndexInLogic}");
        }

        return updateModule;
    }

    /// <summary>
    /// Restores heap order after a save load: each module's wake frame is persisted after its
    /// object was added to the list, so the heap is rebuilt once all objects are loaded.
    /// </summary>
    public void Remake()
    {
        if (_count == 0)
        {
            return;
        }

        for (var i = 0; i < _count; i++)
        {
            _keys[i] = _moduleBySlot[_slots[i]].Priority;
        }

        var parent = _count / 2;
        while (true)
        {
            RebalanceChild(parent);
            if (parent == 0)
            {
                break;
            }

            --parent;
        }

        Validate();
    }

    [Conditional("DEBUG")]
    public void Validate()
    {
        for (var i = 0; i < _count; i++)
        {
            var slot = _slots[i];
            var updateModule = _moduleBySlot[slot];

            DebugUtility.AssertCrash(updateModule.IndexInLogic == i, $"Index mismatch: expected {i}, got {updateModule.IndexInLogic}");
            DebugUtility.AssertCrash(_indexBySlot[slot] == i, $"Slot index mismatch: expected {i}, got {_indexBySlot[slot]}");
            DebugUtility.AssertCrash(updateModule.SleepySlot == slot, "Sleepy slot mismatch");
            DebugUtility.AssertCrash(updateModule.Priority == _keys[i], "Sleepy key is stale");

            var priority = _keys[i];
            if (i > 0)
            {
                var i0 = ((i + 1) / 2) - 1;
                var priority0 = _keys[i0];
                DebugUtility.AssertCrash(priority >= priority0, "Sleepy updates are broken");
            }

            var i1 = (2 * (i + 1)) - 1;
            var i2 = 2 * (i + 1);
            if (i1 < _count)
            {
                var priority1 = _keys[i1];
                DebugUtility.AssertCrash(priority <= priority1, "Sleepy updates are broken");
            }

            if (i2 < _count)
            {
                var priority2 = _keys[i2];
                DebugUtility.AssertCrash(priority <= priority2, "Sleepy updates are broken");
            }
        }

        foreach (var freeSlot in _freeSlots)
        {
            DebugUtility.AssertCrash(_indexBySlot[freeSlot] == -1, "Free sleepy slot has an index");
            DebugUtility.AssertCrash(_moduleBySlot[freeSlot] == null, "Free sleepy slot still holds a module");
        }
    }

    private void Place(int index, uint key, int slot)
    {
        _keys[index] = key;
        _slots[index] = slot;
        _indexBySlot[slot] = index;
    }

    private void MoveEntry(int from, int to)
    {
        _keys[to] = _keys[from];
        var slot = _slots[from];
        _slots[to] = slot;
        _indexBySlot[slot] = to;
    }

    private int AllocateSlot()
    {
        return _freeSlots.Count > 0 ? _freeSlots.Pop() : _slotHighWater++;
    }

    private void Grow()
    {
        var capacity = _keys.Length == 0 ? 16 : _keys.Length * 2;
        Array.Resize(ref _keys, capacity);
        Array.Resize(ref _slots, capacity);
        Array.Resize(ref _moduleBySlot, capacity);

        var oldLength = _indexBySlot.Length;
        Array.Resize(ref _indexBySlot, capacity);
        Array.Fill(_indexBySlot, -1, oldLength, capacity - oldLength);
    }

    private readonly List<UpdateModule> _sortedList = new();

    internal void DrawDiagnosticTable()
    {
        ImGui.Text($"Total update modules: {_count}");
        ImGui.Separator();

        if (ImGui.BeginTable("update-modules", 4, ImGuiTableFlags.ScrollY))
        {
            ImGui.TableSetupScrollFreeze(0, 1);
            ImGui.TableSetupColumn("Module");
            ImGui.TableSetupColumn("Object");
            ImGui.TableSetupColumn("Next Frame");
            ImGui.TableSetupColumn("Phase");
            ImGui.TableHeadersRow();

            // Unfortunately, we can't directly get an ordered list out of a priority queue.
            // So instead we copy the whole thing into a simple list and sort that.
            // This is super slow.
            _sortedList.Clear();
            for (var i = 0; i < _count; i++)
            {
                _sortedList.Add(_moduleBySlot[_slots[i]]);
            }

            _sortedList.Sort(static (x, y) => x.Priority.CompareTo(y.Priority));
            foreach (var updateModule in _sortedList)
            {
                DrawDiagnosticTableRow(updateModule);
            }

            ImGui.EndTable();
        }
    }

    private static void DrawDiagnosticTableRow(UpdateModule updateModule)
    {
        ImGui.TableNextRow();

        ImGui.TableNextColumn();
        ImGui.Text(updateModule.GetType().Name);

        ImGui.TableNextColumn();
        ImGui.Text(updateModule.ParentGameObject.Name ?? updateModule.ParentGameObject.Definition.Name);

        ImGui.TableNextColumn();
        if (updateModule.NextCallFrame.Value == UpdateSleepTime.SleepForever)
        {
            ImGui.Text($"Sleep forever");
        }
        else
        {
            ImGui.Text(updateModule.NextCallFrame.Value.ToString());
        }

        ImGui.TableNextColumn();
        ImGui.Text(((int)updateModule.NextCallPhase).ToString());
    }
}

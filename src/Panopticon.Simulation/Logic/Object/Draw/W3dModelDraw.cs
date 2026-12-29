using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using ImGuiNET;
using Panopticon.Client;
using Panopticon.Content;
using Panopticon.Content.Importing.Units.Materialization;
using Panopticon.Data.Ini;
using Panopticon.Graphics;
using Panopticon.Graphics.Animation;
using Panopticon.Graphics.Cameras;
using Panopticon.Graphics.ParticleSystems;
using Panopticon.Graphics.Rendering;
using Panopticon.Graphics.Shaders;
using Panopticon.Mathematics;
using Panopticon.Utilities;

namespace Panopticon.Logic.Object;

public class W3dModelDraw : DrawModule
{
    private readonly W3dModelDrawModuleData _data;
    protected readonly IGameEngine _gameEngine;

    private ModelConditionState _activeConditionState;
    protected AnimationState _activeAnimationState;

    private W3dModelDrawConditionState _activeModelDrawConditionState;
    private List<AxisAlignedBoundingBox> _partBoundsCache;
    private W3dModelDrawConditionState _partBoundsCacheFor;

    // Union of every WeaponMuzzleFlash BoneName across all condition states. Static INI data, so it
    // is computed once and reused to build the per-model MuzzleFlashBoneIndices cache at creation.
    private List<string> _muzzleFlashBoneNames;

    private readonly List<W3dModelDrawSomething>[] _unknownSomething;
    private bool _hasUnknownThing;
    private int _unknownInt;
    private float _unknownFloat;

    public AnimationState PreviousAnimationState { get; private set; }

    protected ModelInstance ActiveModelInstance => _activeModelDrawConditionState.Model;

    /// <summary>Active model instance, or null before the first condition state is applied.</summary>
    internal ModelInstance ActiveModelInstanceOrNull => _activeModelDrawConditionState?.Model;
    internal ModelConditionState ActiveConditionState => _activeConditionState;

    public override IEnumerable<BitArray<ModelConditionFlag>> ModelConditionStates
    {
        get
        {
            foreach (var conditionState in _data.ConditionStates)
            {
                foreach (var conditionStateFlags in conditionState.ConditionFlags)
                {
                    yield return conditionStateFlags;
                }
            }

            foreach (var animationState in _data.AnimationStates)
            {
                foreach (var animationStateFlags in animationState.ConditionFlags)
                {
                    yield return animationStateFlags;
                }
            }
        }
    }

    internal override string GetWeaponFireFXBone(WeaponSlot slot)
        => _activeConditionState?.WeaponFireFXBones.Find(x => x.WeaponSlot == slot)?.BoneName;

    internal override string GetWeaponLaunchBone(WeaponSlot slot)
        => _activeConditionState?.WeaponLaunchBones.Find(x => x.WeaponSlot == slot)?.BoneName;

    // TODO: This is probably not right, and should anyway be cached.
    public override BoundingSphere? BoundingSphere
    {
        get
        {
            var modelInstance = _activeModelDrawConditionState?.Model;
            if (modelInstance == null)
            {
                return null;
            }

            foreach (var subObject in modelInstance.Model.SubObjects)
            {
                if (subObject.RenderObject is ModelMesh mesh)
                {
                    return mesh.BoundingSphere;
                }

            }

            return null;
        }
    }

    internal override bool TryGetModelSpaceBounds(out AxisAlignedBoundingBox bounds)
    {
        bounds = default;

        var partBounds = new List<AxisAlignedBoundingBox>();
        if (!TryGetModelSpacePartBounds(partBounds))
        {
            return false;
        }

        bounds = partBounds[0];
        for (var i = 1; i < partBounds.Count; i++)
        {
            bounds = AxisAlignedBoundingBox.CreateMerged(bounds, partBounds[i]);
        }

        return true;
    }

    /// <summary>Per visible sub-object bounds in model space; the merged form overstates thin
    /// protrusions like gun barrels. Cached per model condition state: rebuilding per damage hit
    /// re-walked and re-transformed every sub-object.</summary>
    internal override bool TryGetModelSpacePartBounds(List<AxisAlignedBoundingBox> partBounds)
    {
        if (_partBoundsCache is null || !ReferenceEquals(_partBoundsCacheFor, _activeModelDrawConditionState))
        {
            var cached = new List<AxisAlignedBoundingBox>();
            if (!CollectModelSpacePartBounds(cached))
            {
                return false;
            }

            _partBoundsCache = cached;
            _partBoundsCacheFor = _activeModelDrawConditionState;
        }

        partBounds.AddRange(_partBoundsCache);
        return true;
    }

    private bool CollectModelSpacePartBounds(List<AxisAlignedBoundingBox> partBounds)
    {
        var modelInstance = _activeModelDrawConditionState?.Model;
        if (modelInstance == null)
        {
            return false;
        }

        var foundBounds = false;
        foreach (var subObject in modelInstance.Model.SubObjects)
        {
            if (subObject.RenderObject is not ModelMesh mesh
                || !IsBoneVisible(modelInstance, subObject.Bone))
            {
                continue;
            }

            var boneTransform = mesh.Skinned
                ? Matrix4x4.Identity
                : modelInstance.RelativeBoneTransforms[subObject.Bone.Index];
            partBounds.Add(AxisAlignedBoundingBox.Transform(mesh.BoundingBox, boneTransform));
            foundBounds = true;
        }

        return foundBounds;
    }

    private static bool IsBoneVisible(ModelInstance modelInstance, ModelBone bone)
    {
        for (var current = bone; current != null; current = current.Parent)
        {
            if (!modelInstance.BoneVisibilities[current.Index]
                || !modelInstance.ModelBoneInstances[current.Index].Visible)
            {
                return false;
            }
        }

        return true;
    }

    internal W3dModelDraw(
        W3dModelDrawModuleData data,
        Drawable drawable,
        IGameEngine gameEngine)
    {
        _data = data;
        Drawable = drawable;
        _gameEngine = gameEngine;

        UpdateConditionState(new BitArray<ModelConditionFlag>(), gameEngine.GameClient.Random);

        _unknownSomething = new List<W3dModelDrawSomething>[3];
        for (var i = 0; i < _unknownSomething.Length; i++)
        {
            _unknownSomething[i] = new List<W3dModelDrawSomething>();
        }
    }

    private void SetActiveConditionState(ModelConditionState conditionState, IRandom random)
    {
        if (_activeConditionState == conditionState || ShouldWaitForRunningAnimationsToFinish())
        {
            UpdateBoneVisibilities(_activeConditionState, _activeModelDrawConditionState);

            return;
        }

        if (_activeModelDrawConditionState != null)
        {
            _activeModelDrawConditionState.Deactivate();
            RemoveAndDispose(ref _activeModelDrawConditionState);
        }

        var modelDrawConditionState = AddDisposable(CreateModelDrawConditionStateInstance(conditionState, random));

        _activeConditionState = conditionState;
        _activeModelDrawConditionState = modelDrawConditionState;

        NLog.LogManager.GetCurrentClassLogger().Info($"Set active condition state for {Drawable.Definition.Name}");
    }

    private bool ShouldWaitForRunningAnimationsToFinish()
    {
        return false;

        //return _activeConditionState != null;
        // TODO
        //&& animationState.WaitForStateToFinishIfPossible != null
        //&& _activeConditionState.TransitionKey == conditionState.WaitForStateToFinishIfPossible
        //&& (_activeModelDrawConditionState?.StillActive() ?? false);
    }

    protected virtual bool SetActiveAnimationState(AnimationState animationState, IRandom random)
    {
        if (animationState == _activeAnimationState && (_activeModelDrawConditionState?.StillActive() ?? false))
        {
            return false;
        }

        if (animationState?.Script != null)
        {
            _gameEngine.Scene3D.Game.Lua.ExecuteDrawModuleLuaCode(this, animationState.Script);
        }

        if (animationState == null
            || animationState.Animations.Count == 0
            || _activeModelDrawConditionState == null)
        {
            return true;
        }

        PreviousAnimationState = _activeAnimationState;

        if (_activeModelDrawConditionState?.Model != null)
        {
            foreach (var animationInstance in _activeModelDrawConditionState.Model.AnimationInstances)
            {
                animationInstance.Stop();
            }
        }

        var modelInstance = _activeModelDrawConditionState.Model;
        modelInstance.AnimationInstances.Clear();
        _activeAnimationState = animationState;

        var animationBlock = animationState.Animations[random.Next(0, animationState.Animations.Count - 1)];
        var anim = animationBlock?.Animation?.Value;
        //Check if the animation does really exist
        if (anim != null)
        {
            var flags = animationState.Flags;
            var mode = animationBlock.AnimationMode;
            var animationInstance = modelInstance.CreateAnimationInstance(
                anim, mode, flags, GameObject, _gameEngine.GameClient.Random);
            modelInstance.AnimationInstances.Add(animationInstance);
            animationInstance.Play(animationBlock.AnimationSpeedFactorRange.GetValue(random));
        }

        NLog.LogManager.GetCurrentClassLogger().Info($"Set active animation state for {Drawable.Definition.Name}");

        return true;
    }

    public void SetTransitionState(string state)
    {
        var transitionState = _data.TransitionStates.FirstOrDefault(x => x.StateName == state);
        SetActiveAnimationState(transitionState, _gameEngine.GameClient.Random);
    }

    internal static T FindBestFittingConditionState<T, TFlag>(List<T> conditionStates, BitArray<TFlag> flags)
        where T : IConditionState<TFlag>
        where TFlag : Enum
    {
        return BitArrayMatchFinder.FindBest(
            CollectionsMarshal.AsSpan(conditionStates),
            flags);
    }

    internal static ModelConditionState FindModelConditionState(
        List<ModelConditionState> conditionStates,
        BitArray<ModelConditionFlag> flags)
    {
        var best = FindBestFittingConditionState(conditionStates, flags);
        return best?.DrawsAs ?? best;
    }

    public override void UpdateConditionState(BitArray<ModelConditionFlag> flags, IRandom random)
    {
        if (!flags.BitsChanged)
        {
            if (!(_activeModelDrawConditionState?.StillActive() ?? false)
                && _activeAnimationState != null
                && _activeAnimationState.IsIdleAnimation)
            {
                SetActiveAnimationState(_activeAnimationState, random);
            }

            return;
        }

        var bestConditionState = FindModelConditionState(_data.ConditionStates, flags);
        SetActiveConditionState(bestConditionState, random);

        // Muzzle flash visibility mirrors the FiringA flag. The bone indices (skeleton bones and
        // sub-object meshes alike) are resolved once per model instance (MuzzleFlashBoneIndices) so
        // this is O(M') -- a handful of indices -- rather than re-scanning every bone and sub-object
        // against every condition state's muzzle flashes each update. Runs after
        // SetActiveConditionState/UpdateBoneVisibilities, which can re-enable bones, so it always
        // reasserts the correct state.
        if (_activeModelDrawConditionState != null)
        {
            var firingA = flags.Get(ModelConditionFlag.FiringA);
            var visibilities = _activeModelDrawConditionState.Model.BoneVisibilities;
            foreach (var i in _activeModelDrawConditionState.MuzzleFlashBoneIndices)
            {
                visibilities[i] = firingA;
            }
        }

        var bestAnimationState = FindBestFittingConditionState(_data.AnimationStates, flags);
        SetActiveAnimationState(bestAnimationState, random);
    }

    private List<string> GetMuzzleFlashBoneNames()
    {
        return _muzzleFlashBoneNames ??= MuzzleFlashBones.CollectNames(_data.ConditionStates);
    }

    private void UpdateBoneVisibilities(ModelConditionState conditionState, W3dModelDrawConditionState drawState)
    {
        var model = conditionState.Model?.Value;
        if (model == null) return;

        foreach (var subObject in model.SubObjects)
        {
            // The dictionaries record a state, not just an intent: WeaponHideShowBone feedback
            // writes MISSILE=false while a round is loaded, so testing for the key alone would
            // hide the SCUD's stowed missile forever.
            var forcedHidden = IsSubObjectFlagged(Drawable.HiddenSubObjects, subObject);
            var forcedShown = IsSubObjectFlagged(Drawable.ShownSubObjects, subObject);

            drawState.Model.BoneVisibilities[subObject.Bone.Index] =
                !forcedHidden && (!subObject.RenderObject.Hidden || forcedShown);
        }
    }

    // Entries are keyed by sub-object name or by bone name, matching ModelInstance's own lookup.
    private static bool IsSubObjectFlagged(Dictionary<string, bool> flags, ModelSubObject subObject)
    {
        return (flags.TryGetValue(subObject.Name, out var byName) && byName)
            || (subObject.Bone?.Name != null && flags.TryGetValue(subObject.Bone.Name, out var byBone) && byBone);
    }

    private W3dModelDrawConditionState CreateModelDrawConditionStateInstance(ModelConditionState conditionState, IRandom random)
    {
        // Load model, fallback to default model.
        var model = conditionState.Model?.Value;
        var projectile = Drawable.Definition.KindOf.Get(ObjectKinds.Projectile);
        var pool = projectile ? _gameEngine.GameClient.ProjectileModelInstances : null;
        var modelInstance = model == null ? null : pool?.Acquire(model, _gameEngine.AssetLoadContext) ?? model.CreateInstance(_gameEngine.AssetLoadContext);

        if (modelInstance == null)
        {
            return null;
        }

        var particleSystems = new List<ParticleSystem>();
        var drawState = new W3dModelDrawConditionState(modelInstance, particleSystems, _gameEngine, pool);

        foreach (var particleSysBone in conditionState.ParticleSysBones)
        {
            var particleSystemTemplate = particleSysBone.ParticleSystem.Value;
            if (particleSystemTemplate == null)
            {
                throw new InvalidOperationException();
            }

            var bone = modelInstance.Model.BoneHierarchy.Bones.FirstOrDefault(x => string.Equals(x.Name, particleSysBone.BoneName, StringComparison.OrdinalIgnoreCase));
            if (bone == null)
            {
                // TODO: Should this ever happen?
                continue;
            }

            var particleSystem = _gameEngine.ParticleSystems.Create(
                particleSystemTemplate,
                () => ref drawState.ParticleBoneTransforms[bone.Index],
                GetPresentationScale,
                () => drawState.ParticleAnchor());

            // Null when effects are off; the draw state then has nothing to finish.
            if (particleSystem != null)
            {
                particleSystems.Add(particleSystem);
            }
        }

        drawState.SetParticleSystems(particleSystems);
        UpdateBoneVisibilities(conditionState, drawState);

        // Cache the muzzle-flash bone indices for this model once. Muzzle flash bones default to
        // visible (ModelInstance inits BoneVisibilities to true), so they are hidden by the toggle
        // in UpdateConditionState (which runs right after creation) rather than here.
        drawState.MuzzleFlashBoneIndices = MuzzleFlashBones.ResolveBoneIndices(modelInstance.Model, GetMuzzleFlashBoneNames());

        return drawState;
    }

    internal override (ModelInstance, ModelBone) FindBone(string boneName)
    {
        return (ActiveModelInstance, ActiveModelInstance.Model.BoneHierarchy.Bones.FirstOrDefault(x => string.Equals(x.Name, boneName, StringComparison.OrdinalIgnoreCase)));
    }

    internal ModelBoneInstance FindBoneInstance(string name)
    {
        foreach (var bone in ActiveModelInstance.Model.BoneHierarchy.Bones)
        {
            if (bone.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                return ActiveModelInstance.ModelBoneInstances[bone.Index];
            }
        }

        return null;
    }

    public override void SetAnimationDuration(LogicFrameSpan frames)
    {
        var animation = ActiveModelInstance.AnimationInstances.Single();

        var desiredDuration = TimeSpan.FromSeconds(frames.Value / _gameEngine.LogicFramesPerSecond);

        var speedFactor = (float)(animation.Duration / desiredDuration);

        animation.SetSpeedFactor(speedFactor);
    }

    internal override void Update(in TimeInterval gameTime)
    {
        if (_activeAnimationState?.Flags.HasFlag(AnimationFlags.AdjustHeightByConstructionPercent) ?? false)
        {
            var progress = GameObject.BuildProgress;
            GameObject.VerticalOffset = -((1.0f - progress) * GameObject.Geometry.MaxZ);
        }

        UpdateTurretAim();
        UpdateProjectileBoneFeedback();

        _activeModelDrawConditionState?.Update(gameTime);
    }

    // Turret aiming: the condition state names the yaw bone (Turret) and pitch bone
    // (TurretPitch, e.g. the SCUD launcher's erector arm); their animated offsets follow the
    // logic-side turret angles so every model draw gets data-driven turrets. Children of the
    // pitch bone (the WeaponLaunchBone) inherit the elevation.
    private ModelBoneInstance _turretYawBone;
    private ModelBoneInstance _turretPitchBone;
    private string _turretYawBoneName;
    private string _turretPitchBoneName;

    private void UpdateTurretAim()
    {
        if (GameObject == null || _activeConditionState == null)
        {
            return;
        }

        // Bone instances belong to the active condition state's model; re-resolve when it changes.
        if (!ReferenceEquals(_turretYawBoneName, _activeConditionState.Turret))
        {
            _turretYawBoneName = _activeConditionState.Turret;
            _turretYawBone = _turretYawBoneName != null ? FindBoneInstance(_turretYawBoneName) : null;
        }

        if (!ReferenceEquals(_turretPitchBoneName, _activeConditionState.TurretPitch))
        {
            _turretPitchBoneName = _activeConditionState.TurretPitch;
            _turretPitchBone = _turretPitchBoneName != null ? FindBoneInstance(_turretPitchBoneName) : null;
        }

        if (_turretYawBone != null)
        {
            _turretYawBone.AnimatedOffset.Rotation = Quaternion.CreateFromYawPitchRoll(0, 0, GameObject.TurretYaw);
        }

        if (_turretPitchBone != null)
        {
            // Positive pitch elevates the arm: rotate about the model's lateral (Y) axis so the
            // forward (+X) direction tips up toward +Z. CreateFromYawPitchRoll's "pitch"
            // parameter is rotation about X, which only rolls the arm about its own length.
            _turretPitchBone.AnimatedOffset.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, -GameObject.TurretPitch);
        }
    }

    // ProjectileBoneFeedbackEnabledSlots + WeaponHideShowBone: while a weapon's clip is
    // spent (fired, not yet reloaded), its hide-show bone is hidden. This is what makes the
    // SCUD launcher's stowed missile disappear for the flight and return after reload.
    private void UpdateProjectileBoneFeedback()
    {
        if (GameObject == null
            || _activeConditionState == null
            || _data.ProjectileBoneFeedbackEnabledSlots == null
            || _activeConditionState.WeaponHideShowBones.Count == 0)
        {
            return;
        }

        // The same bone can be declared for several weapon slots (the SCUD's PRIMARY and
        // SECONDARY both use MISSILE): the bone hides while ANY of them has a spent clip,
        // and shows again once every clip has reloaded.
        var hiddenByBone = new Dictionary<string, bool>();
        foreach (var hideShowBone in _activeConditionState.WeaponHideShowBones)
        {
            if (!_data.ProjectileBoneFeedbackEnabledSlots.Get(hideShowBone.WeaponSlot))
            {
                continue;
            }

            var weapon = FindWeaponForSlot(hideShowBone.WeaponSlot);
            var hidden = weapon != null && weapon.UsesClip && weapon.CurrentRounds < weapon.Template.ClipSize;
            hiddenByBone.TryGetValue(hideShowBone.BoneName, out var alreadyHidden);
            hiddenByBone[hideShowBone.BoneName] = alreadyHidden || hidden;
        }

        foreach (var (boneName, hidden) in hiddenByBone)
        {
            Drawable.HiddenSubObjects[boneName] = hidden;
        }
    }

    private Weapon FindWeaponForSlot(WeaponSlot slot)
    {
        foreach (var weapon in GameObject.ActiveWeaponSet.Weapons)
        {
            if (weapon != null && weapon.Slot == slot)
            {
                return weapon;
            }
        }

        return null;
    }

    internal override void SetWorldMatrix(in Matrix4x4 worldMatrix)
    {
        if (GameObject != null && GameObject.VerticalOffset != 0)
        {
            var mat = worldMatrix * Matrix4x4.CreateTranslation(Vector3.UnitZ * GameObject.VerticalOffset);
            _activeModelDrawConditionState?.SetWorldMatrix(mat);
        }
        else
        {
            _activeModelDrawConditionState?.SetWorldMatrix(worldMatrix);
        }
    }

    internal float GetPresentationScale()
    {
        return GameObject != null && _gameEngine.Game.GraphicsSettings.RealisticProportions
            ? VisualScaleOverrides.GetScale(GameObject.Definition.Name)
            : 1f;
    }

    internal override void BuildRenderList(
        RenderList renderList,
        Camera camera,
        bool castsShadow,
        MeshShaderResources.RenderItemConstantsPS renderItemConstantsPS,
        Dictionary<string, bool> shownSubObjects = null,
        Dictionary<string, bool> hiddenSubObjects = null)
    {
        // Drawable-level callers never pass a scale; the presentation override is
        // injected here, at the audited render-only entry point.
        var effectiveScale = GetPresentationScale();

        _activeModelDrawConditionState?.BuildRenderList(
            renderList,
            camera,
            castsShadow,
            renderItemConstantsPS,
            shownSubObjects,
            hiddenSubObjects,
            effectiveScale);
    }

    internal override void DrawInspector()
    {
        foreach (var conditionFlags in _activeConditionState.ConditionFlags)
        {
            ImGui.LabelText("ConditionFlags", conditionFlags.DisplayName);
        }

        _activeModelDrawConditionState?.Model?.DrawInspector();
    }

    internal override void Load(StatePersister reader)
    {
        reader.PersistVersion(2);

        reader.BeginObject("Base");
        base.Load(reader);
        reader.EndObject();

        reader.PersistArray(
            _unknownSomething,
            static (StatePersister persister, ref List<W3dModelDrawSomething> item) =>
            {
                persister.PersistListWithByteCountValue(item, static (StatePersister persister, ref W3dModelDrawSomething item) =>
                {
                    persister.PersistObjectValue(ref item);
                });
            });

        reader.SkipUnknownBytes(1);

        reader.PersistBoolean(ref _hasUnknownThing);
        if (_hasUnknownThing)
        {
            reader.PersistInt32(ref _unknownInt);
            reader.PersistSingle(ref _unknownFloat);
        }
    }

    public struct W3dModelDrawSomething : IPersistableObject
    {
        public uint UnknownInt;
        public float UnknownFloat1;
        public float UnknownFloat2;

        public void Persist(StatePersister persister)
        {
            persister.PersistUInt32(ref UnknownInt);
            persister.PersistSingle(ref UnknownFloat1);
            persister.PersistSingle(ref UnknownFloat2);
        }
    }
}

internal sealed class W3dModelDrawConditionState : DisposableBase
{
    private IEnumerable<ParticleSystem> _particleSystems;
    private readonly IGameEngine _gameEngine;
    private readonly ProjectileModelInstancePool _pool;
    private Matrix4x4[] _frozenParticleTransforms;
    private Vector3 _frozenParticleAnchor;
    public Matrix4x4[] ParticleBoneTransforms => _frozenParticleTransforms ?? Model.AbsoluteBoneTransforms;
    public Vector3 ParticleAnchor() => _frozenParticleTransforms == null ? Model.GetWorldMatrix().Translation : _frozenParticleAnchor;

    public readonly ModelInstance Model;

    // Bone indices in Model that match any condition state's WeaponMuzzleFlash BoneName (skeleton
    // bones and sub-object meshes). Resolved once at creation (MuzzleFlashBones.ResolveBoneIndices) and
    // reused by UpdateConditionState so the per-frame muzzle-flash toggle is O(M'), not
    // O(conditionStates * muzzleFlashes * (bones + subObjects)).
    public int[] MuzzleFlashBoneIndices = Array.Empty<int>();

    public W3dModelDrawConditionState(
        ModelInstance modelInstance,
        IEnumerable<ParticleSystem> particleSystems,
        IGameEngine gameEngine,
        ProjectileModelInstancePool pool = null)
    {
        Model = modelInstance;
        _pool = pool;

        _particleSystems = particleSystems;
        _gameEngine = gameEngine;

        AddDisposeAction(() =>
        {
            Deactivate();
            if (_pool == null)
            {
                modelInstance.Dispose();
                return;
            }

            _frozenParticleTransforms = (Matrix4x4[])modelInstance.AbsoluteBoneTransforms.Clone();
            _frozenParticleAnchor = modelInstance.GetWorldMatrix().Translation;
            _pool.TryRelease(modelInstance);
        });
    }

    public void SetParticleSystems(IEnumerable<ParticleSystem> particleSystems) => _particleSystems = particleSystems;

    public bool StillActive() => Model.AnimationInstances.Any(x => x.IsPlaying);

    public void Deactivate()
    {
        foreach (var particleSystem in _particleSystems)
        {
            particleSystem.Finish();
        }
    }

    public void Update(in TimeInterval gameTime)
    {
        Model.Update(gameTime);
    }

    public void SetWorldMatrix(in Matrix4x4 worldMatrix)
    {
        Model.SetWorldMatrix(worldMatrix);
    }

    public void BuildRenderList(
        RenderList renderList,
        Camera camera,
        bool castsShadow,
        MeshShaderResources.RenderItemConstantsPS renderItemConstantsPS,
        Dictionary<string, bool> shownSubObjects = null,
        Dictionary<string, bool> hiddenSubObjects = null,
        float visualScale = 1f)
    {
        Model.BuildRenderList(
            renderList,
            camera,
            castsShadow,
            renderItemConstantsPS,
            shownSubObjects,
            hiddenSubObjects,
            visualScale);
    }
}

public class W3dModelDrawModuleData : DrawModuleData, IParseCallbacks
{
    internal static W3dModelDrawModuleData ParseModel(IniParser parser) => parser.ParseBlock(FieldParseTable);

    internal static readonly IniParseTable<W3dModelDrawModuleData> FieldParseTable = new IniParseTable<W3dModelDrawModuleData>
    {
        { "DefaultConditionState", (parser, x) => x.ParseConditionStateGenerals(parser, ParseConditionStateType.Default) },
        { "ConditionState", (parser, x) => x.ParseConditionStateGenerals(parser, ParseConditionStateType.Normal) },

        { "DefaultModelConditionState", (parser, x) => x.ParseConditionState(parser, ParseConditionStateType.Default) },
        { "ModelConditionState", (parser, x) => x.ParseConditionState(parser, ParseConditionStateType.Normal) },

        { "IgnoreConditionStates", (parser, x) => x.IgnoreConditionStates = parser.ParseEnumBitArray<ModelConditionFlag>() },
        { "AliasConditionState", (parser, x) => x.ParseAliasConditionState(parser) },

        { "TransitionState", (parser, x) => x.ParseTransitionState(parser) },

        { "OkToChangeModelColor", (parser, x) => x.OkToChangeModelColor = parser.ParseBoolean() },
        { "ReceivesDynamicLights", (parser, x) => x.ReceivesDynamicLights = parser.ParseBoolean() },
        { "ProjectileBoneFeedbackEnabledSlots", (parser, x) => x.ProjectileBoneFeedbackEnabledSlots = parser.ParseEnumBitArray<WeaponSlot>() },
        { "AnimationsRequirePower", (parser, x) => x.AnimationsRequirePower = parser.ParseBoolean() },
        { "ParticlesAttachedToAnimatedBones", (parser, x) => x.ParticlesAttachedToAnimatedBones = parser.ParseBoolean() },
        { "MinLODRequired", (parser, x) => x.MinLodRequired = parser.ParseEnum<ModelLevelOfDetail>() },
        { "ExtraPublicBone", (parser, x) => x.ExtraPublicBones.Add(parser.ParseBoneName()) },
        { "AttachToBoneInAnotherModule", (parser, x) => x.AttachToBoneInAnotherModule = parser.ParseBoneName() },
        { "TrackMarks", (parser, x) => x.TrackMarks = parser.ParseTextureReference() },
        { "TrackMarksLeftBone", (parser, x) => x.TrackMarksLeftBone = parser.ParseAssetReference() },
        { "TrackMarksRightBone", (parser, x) => x.TrackMarksRightBone = parser.ParseAssetReference() },
        { "InitialRecoilSpeed", (parser, x) => x.InitialRecoilSpeed = parser.ParseDistanceFloat() },
        { "MaxRecoilDistance", (parser, x) => x.MaxRecoilDistance = parser.ParseDistanceFloat() },
        { "RecoilSettleSpeed", (parser, x) => x.RecoilSettleSpeed = parser.ParseDistanceFloat() },

        { "IdleAnimationState", (parser, x) => { var animationState = AnimationState.Parse(parser, ParseConditionStateType.Normal); animationState.IsIdleAnimation = true; x.AnimationStates.Add(animationState); } },
        { "AnimationState", (parser, x) => x.AnimationStates.Add(AnimationState.Parse(parser, ParseConditionStateType.Normal)) },
    };

    private readonly List<ModelConditionStateGenerals> _conditionStatesGenerals = new();
    private readonly List<TransitionStateGenerals> _transitionStatesGenerals = new();

    public BitArray<ModelConditionFlag> IgnoreConditionStates { get; private set; }
    public List<ModelConditionState> ConditionStates { get; } = new List<ModelConditionState>();
    public List<AnimationState> TransitionStates { get; } = new List<AnimationState>();

    public bool OkToChangeModelColor { get; private set; }

    [AddedIn(SageGame.CncGeneralsZeroHour)]
    public bool ReceivesDynamicLights { get; private set; }

    public BitArray<WeaponSlot> ProjectileBoneFeedbackEnabledSlots { get; private set; }
    public bool AnimationsRequirePower { get; private set; }

    [AddedIn(SageGame.CncGeneralsZeroHour)]
    public bool ParticlesAttachedToAnimatedBones { get; private set; }

    /// <summary>
    /// Minimum level of detail required before this object appears in the game.
    /// </summary>
    public ModelLevelOfDetail MinLodRequired { get; private set; }

    public List<string> ExtraPublicBones { get; } = new List<string>();
    public string AttachToBoneInAnotherModule { get; private set; }

    public LazyAssetReference<TextureAsset> TrackMarks { get; private set; }

    [AddedIn(SageGame.Bfme)]
    public string TrackMarksLeftBone { get; private set; }
    [AddedIn(SageGame.Bfme)]
    public string TrackMarksRightBone { get; private set; }

    public float InitialRecoilSpeed { get; private set; } = 2.0f * (float)UnitConversionPolicy.GeneralsFeetToMeters;
    public float MaxRecoilDistance { get; private set; } = 3.0f * (float)UnitConversionPolicy.GeneralsFeetToMeters;
    public float RecoilSettleSpeed { get; private set; } = 0.065f * (float)UnitConversionPolicy.GeneralsFeetToMeters;

    public List<AnimationState> AnimationStates { get; } = new List<AnimationState>();

    private void ParseConditionStateGenerals(IniParser parser, ParseConditionStateType type)
    {
        ModelConditionStateGenerals modelConditionState;

        switch (type)
        {
            case ParseConditionStateType.Default:
                modelConditionState = new ModelConditionStateGenerals();
                modelConditionState.ConditionFlags.Add(new BitArray<ModelConditionFlag>());
                break;

            case ParseConditionStateType.Normal:
                modelConditionState = _conditionStatesGenerals.Count > 0
                    ? _conditionStatesGenerals[0].Clone() // TODO: This isn't right, it should only clone a Default state.
                    : new ModelConditionStateGenerals();
                modelConditionState.ConditionFlags.Clear();
                modelConditionState.ConditionFlags.Add(parser.ParseEnumBitArray<ModelConditionFlag>());
                break;

            default:
                throw new ArgumentOutOfRangeException(nameof(type));
        }

        ModelConditionStateGenerals.Parse(parser, modelConditionState);
        _conditionStatesGenerals.Add(modelConditionState);
        parser.Temp = modelConditionState;
    }

    private void ParseAliasConditionState(IniParser parser)
    {
        if (parser.Temp is not ModelConditionStateGenerals lastConditionState)
        {
            throw new IniParseException("Cannot use AliasConditionState if there are no preceding ConditionStates", parser.CurrentPosition);
        }

        var conditionFlags = parser.ParseEnumBitArray<ModelConditionFlag>();

        lastConditionState.ConditionFlags.Add(conditionFlags);
    }

    private void ParseConditionState(IniParser parser, ParseConditionStateType type)
    {
        ModelConditionState modelConditionState;

        switch (type)
        {
            case ParseConditionStateType.Default:
                modelConditionState = new ModelConditionState();
                modelConditionState.ConditionFlags.Add(new BitArray<ModelConditionFlag>());
                break;

            case ParseConditionStateType.Normal:
                modelConditionState = ConditionStates.Count > 0
                    ? ConditionStates[0].Clone() // TODO: This isn't right, it should only clone a Default state.
                    : new ModelConditionState();
                modelConditionState.ConditionFlags.Clear();
                modelConditionState.ConditionFlags.Add(parser.ParseEnumBitArray<ModelConditionFlag>());
                break;

            default:
                throw new ArgumentOutOfRangeException(nameof(type));
        }

        ModelConditionState.Parse(parser, modelConditionState);
        ConditionStates.Add(modelConditionState);
        parser.Temp = modelConditionState;
    }

    /// <summary>
    /// In Generals, transition states were defined like this:
    ///
    /// ```
    /// ConditionState = FIRING_A
    ///         Animation         = NICNSC_SKL.NICNSC_ATA
    ///         AnimationMode = LOOP
    ///     TransitionKey     = TRANS_Firing
    /// End
    ///
    /// ConditionState = FIRING_A REALLYDAMAGED
    ///     Animation         = NICNSC_SKL.NICNSC_ATC
    ///     AnimationMode = LOOP
    ///     TransitionKey     = TRANS_FiringDamaged
    /// End
    ///
    /// TransitionState = TRANS_Firing TRANS_FiringDamaged
    ///     Animation       = NICNSC_SKL.NICNSC_AA2AC
    ///     AnimationMode = ONCE
    /// End
    /// ```
    ///
    /// but BFME and later games defined transition states like this:
    ///
    /// ```
    /// AnimationState = FIRING_A
    ///     StateName = FIRING_A
    ///     Animation = ATA
    ///         AnimationName = NICNSC_SKL.NICNSC_ATA
    ///         AnimationMode = LOOP
    ///     End
    /// End
    ///
    /// AnimationState = FIRING_A REALLYDAMAGED
    ///     StateName = FIRING_A_REALLYDAMAGED
    ///     Animation = ATC
    ///         AnimationName = NICNSC_SKL.NICNSC_ATC
    ///         AnimationMode = LOOP
    ///     End
    ///     BeginScript
    ///         Prev = CurDrawablePrevAnimationState()
    ///         if Prev == "FIRING_A" then CurDrawableSetTransitionAnimState("TransitionFiringToFiringDamaged") end
    ///     EndScript
    /// End
    ///
    /// TransitionState = TRANS_Firing_TRANS_FiringDamaged
    ///     Animation = AA2AC
    ///         AnimationName = NICNSC_SKL.NICNSC_AA2AC
    ///         AnimationMode = ONCE
    ///     End
    /// End
    /// ```
    ///
    /// We only want to deal with one way of doing it, so here we translate Generals style
    /// into BFME style.
    /// </summary>
    private void ParseTransitionState(IniParser parser)
    {
        if (parser.SageGame == SageGame.CncGenerals || parser.SageGame == SageGame.CncGeneralsZeroHour)
        {
            var transitionState = new TransitionStateGenerals
            {
                From = parser.ParseIdentifier(),
                To = parser.ParseIdentifier(),
            };

            ModelConditionStateGenerals.Parse(parser, transitionState);

            _transitionStatesGenerals.Add(transitionState);
        }
        else
        {
            TransitionStates.Add(AnimationState.Parse(parser, ParseConditionStateType.Transition));
        }
    }

    public void OnParsed()
    {
        ModelConditionState defaultState = null;

        foreach (var conditionState in _conditionStatesGenerals)
        {
            // A state with only animations looks like the default state. It still has to take part in
            // the lookup, or its flags would match an unrelated state with a different model.
            if (conditionState.NonAnimationPropertySet || defaultState != null)
            {
                var modelConditionState = new ModelConditionState();
                conditionState.CopyTo(modelConditionState);
                modelConditionState.DrawsAs = conditionState.NonAnimationPropertySet ? null : defaultState;
                ConditionStates.Add(modelConditionState);

                if (ConditionStates.Count == 1 && !conditionState.ConditionFlags[0].AnyBitSet)
                {
                    defaultState = modelConditionState;
                }
            }

            if (conditionState.AnimationPropertySet)
            {
                var animationState = new AnimationState
                {
                    StateName = conditionState.TransitionKey,
                    Script = $"Prev = CurDrawablePrevAnimationState{Environment.NewLine}",
                };

                conditionState.CopyTo(animationState);

                if (conditionState.WaitForStateToFinishIfPossible != null)
                {
                    animationState.Script += $"if Prev == \"{conditionState.WaitForStateToFinishIfPossible}\" then CurDrawableAllowToContinue() end{Environment.NewLine}";
                }

                foreach (var subObject in conditionState.HideSubObject)
                {
                    animationState.Script += $"CurDrawableHideSubObject(\"{subObject}\"){Environment.NewLine}";
                }

                foreach (var subObject in conditionState.ShowSubObject)
                {
                    animationState.Script += $"CurDrawableShowSubObject(\"{subObject}\"){Environment.NewLine}";
                }

                AnimationStates.Add(animationState);
            }
        }

        foreach (var transitionStateOld in _transitionStatesGenerals)
        {
            var transitionName = $"{transitionStateOld.From}_{transitionStateOld.To}";

            var transitionStateNew = new AnimationState
            {
                StateName = transitionName,
            };

            transitionStateOld.CopyTo(transitionStateNew);

            TransitionStates.Add(transitionStateNew);

            foreach (var toAnimationState in AnimationStates.Where(x => x.StateName == transitionStateOld.To))
            {
                toAnimationState.Script += $"if Prev == \"{transitionStateOld.From}\" then CurDrawableSetTransitionAnimState(\"{transitionName}\") end{Environment.NewLine}";
            }
        }

        _conditionStatesGenerals.Clear();
        _transitionStatesGenerals.Clear();
    }

    internal override DrawModule CreateDrawModule(Drawable drawable, IGameEngine gameEngine)
    {
        return new W3dModelDraw(this, drawable, gameEngine);
    }
}

public enum ModelLevelOfDetail
{
    [IniEnum("LOW")]
    Low,

    [IniEnum("MEDIUM")]
    Medium,

    [IniEnum("HIGH")]
    High,
}

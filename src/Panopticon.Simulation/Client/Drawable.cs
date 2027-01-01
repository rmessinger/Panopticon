#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;
using ImGuiNET;
using Panopticon.Content.Importing.Units.Materialization;
using Panopticon.Graphics;
using Panopticon.Graphics.Cameras;
using Panopticon.Graphics.Rendering;
using Panopticon.Graphics.Shaders;
using Panopticon.Logic;
using Panopticon.Logic.Object;
using Panopticon.Mathematics;

namespace Panopticon.Client;

public sealed class Drawable : Entity, IPersistableObject, IGameObjectClient
{
    private const float JetGroundClearance = 0.002f;
    private const float JetGroundClearanceTolerance = 0.0005f;
    private JetContactSurface? _jetContactSurface;
    private Matrix4x4 _jetContactSurfaceMatrix;
    private float _jetContactSurfaceMinHeight = float.NaN;
    private readonly List<JetAirframeMesh> _jetContactSurfaceMeshes = new();
    private readonly List<JetAirframeMesh> _jetAirframeMeshes = new();
    private float _jetAirframeObjectRadius;
    private JetPoseScratch? _jetPoseScratch;
    private JetPoseMemo? _jetLiftMemo;
    private JetPoseMemo? _jetConstrainMemo;

    private static readonly ConditionalWeakTable<ModelMesh, StrongBox<float>> JetMeshLocalRadii = new();

    /// <summary>
    /// Number of airframe mesh collections and vertex walks on this drawable since it was created.
    /// </summary>
    internal int JetMeshCollections { get; private set; }

    /// <summary>
    /// Number of airframe vertex walks on this drawable since it was created.
    /// </summary>
    internal int JetVertexPasses { get; private set; }

    /// <summary>
    /// Falsification toggle for the jet pose memo: false recomputes every jet pose.
    /// Test-only; always true in shipped builds.
    /// </summary>
    internal static bool JetPoseMemoEnabled = true;

    private readonly record struct JetAirframeMesh(ModelMesh Mesh, Matrix4x4 BoneToModel);

    private enum JetClearanceScan
    {
        NoVertices,
        AllClear,
        Violated,
    }

    private sealed class JetPoseScratch
    {
        public int CoverX0;
        public int CoverX1;
        public int CoverY0;
        public int CoverY1;
        public int CoverCount;
        public float CoverMaximum;
        public float[] Cover = Array.Empty<float>();
    }

    private sealed class JetPoseMemo
    {
        public bool Valid;
        public Matrix4x4 PoseA;
        public Matrix4x4 PoseB;
        public PhysicsTransformInfo Physics;
        public float MinHeight;
        public JetContactSurface? Surface;
        public readonly List<JetAirframeMesh> Items = new();
        public int CoverX0;
        public int CoverX1;
        public int CoverY0;
        public int CoverY1;
        public int CoverCount;
        public float[] Cover = Array.Empty<float>();
        public float Lift;
        public bool Success;
        public Matrix4x4 Result;
    }

    private readonly Dictionary<string, ModuleBase> _tagToModuleLookup = new();

    private ModuleBase GetModuleByTag(string tag)
    {
        return _tagToModuleLookup[tag];
    }

    private readonly IGameEngine _gameEngine;

    private readonly List<string> _hiddenDrawModules;
    private readonly Dictionary<string, bool> _hiddenSubObjects;
    private readonly Dictionary<string, bool> _shownSubObjects;
    internal float LastJetUnconstrainedPitch { get; private set; }

    public override Transform Transform => GameObject?.Transform ?? base.Transform;

    public Dictionary<string, bool> ShownSubObjects => _shownSubObjects;
    public Dictionary<string, bool> HiddenSubObjects => _hiddenSubObjects;

    public readonly GameObject GameObject;
    public readonly ObjectDefinition Definition;

    public readonly IEnumerable<BitArray<ModelConditionFlag>> ModelConditionStates;

    private readonly BitArray<ModelConditionFlag> _fallbackModelConditionFlags = new();

    public BitArray<ModelConditionFlag> ModelConditionFlags => GameObject?.ModelConditionFlags ?? _fallbackModelConditionFlags;

    public ReadOnlySpan<DrawModule> DrawModules
    {
        get
        {
            if (ModelConditionFlags.BitsChanged)
            {
                foreach (var drawModule in _drawModules)
                {
                    drawModule.UpdateConditionState(ModelConditionFlags, _gameEngine.GameClient.Random);
                }

                ModelConditionFlags.BitsChanged = false;
            }

            return _drawModules;
        }
    }

    private readonly DrawModule[] _drawModules;

    private readonly ClientUpdateModule[] _clientUpdateModules;

    private uint _id;

    public uint ID
    {
        get => _id;
        internal set
        {
            var oldDrawableId = _id;

            _id = value;

            _gameEngine.GameClient.OnDrawableIdChanged(this, oldDrawableId);
        }
    }

    public ObjectId GameObjectID => GameObject?.Id ?? ObjectId.Invalid;

    /// <summary>
    /// For limiting tree sway, etc to visible objects.
    /// </summary>
    public bool IsVisible
    {
        get
        {
            foreach (var drawModule in _drawModules)
            {
                if (drawModule.IsVisible)
                {
                    return true;
                }
            }

            return false;
        }
    }

    internal bool TryGetModelSpaceBounds(out AxisAlignedBoundingBox bounds)
    {
        bounds = default;

        var foundBounds = false;
        foreach (var drawModule in DrawModules)
        {
            if (!drawModule.TryGetModelSpaceBounds(out var drawBounds))
            {
                continue;
            }

            bounds = foundBounds
                ? AxisAlignedBoundingBox.CreateMerged(bounds, drawBounds)
                : drawBounds;
            foundBounds = true;
        }

        return foundBounds;
    }

    // TODO(Port): Unify this, Drawable._transformMatrix, and GameObject.ModelTransform.
    public Matrix4x4 InstanceMatrix = Matrix4x4.Identity;

    public Vector3 UnitDirectionVector2D
    {
        get
        {
            // TODO: Move this to Entity base class and share with GameObject.
            var angle = Transform.Yaw;
            return new Vector3(
                MathF.Cos(angle),
                MathF.Sin(angle),
                0.0f);
        }
    }

    public Geometry DrawableGeometryInfo => GameObject?.Geometry ?? Definition.Geometry;

    internal ObjectShadowType EffectiveShadow(out string texture, out float sizeX, out float sizeY, out Vector2 offset)
    {
        texture = Definition.ShadowTexture;
        sizeX = Definition.ShadowSizeX;
        sizeY = Definition.ShadowSizeY;
        offset = new Vector2(Definition.ShadowOffsetX, Definition.ShadowOffsetY);
        foreach (var module in DrawModules)
        {
            if (module is not W3dModelDraw modelDraw || modelDraw.ActiveConditionState == null)
            {
                continue;
            }

            var state = modelDraw.ActiveConditionState;
            if (state.Shadow != ObjectShadowType.None)
            {
                texture = string.IsNullOrEmpty(state.ShadowTexture) ? texture : state.ShadowTexture;
                sizeX = state.ShadowSizeX == 0 ? sizeX : state.ShadowSizeX;
                sizeY = state.ShadowSizeY == 0 ? sizeY : state.ShadowSizeY;
                return state.Shadow;
            }
        }

        return Definition.Shadow;
    }

    internal bool HasRenderableModelForShadowDecal
    {
        get
        {
            if (GameObject.Hidden || GameObject.ModelConditionFlags.Get(ModelConditionFlag.Sold) || !IsVisible)
            {
                return false;
            }

            foreach (var drawModule in DrawModules)
            {
                if (!_hiddenDrawModules.Contains(drawModule.Tag)
                    && drawModule.IsVisible
                    && drawModule is W3dModelDraw modelDraw
                    && modelDraw.ActiveModelInstanceOrNull != null)
                {
                    if (HasVisibleRenderableMesh(modelDraw.ActiveModelInstanceOrNull))
                    {
                        return true;
                    }
                }
            }

            return false;
        }
    }

    private bool HasVisibleRenderableMesh(ModelInstance instance)
    {
        for (var index = 0; index < instance.Model.SubObjects.Length; index++)
        {
            var subObject = instance.Model.SubObjects[index];
            if (instance.MeshInstances[index] != null
                && !IsSubObjectHidden(_hiddenSubObjects, subObject)
                && !IsSubObjectHidden(_shownSubObjects, subObject, invert: true)
                && instance.PropertyState.IsSubObjectVisible(index))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsSubObjectHidden(Dictionary<string, bool> visibility, ModelSubObject subObject, bool invert = false)
    {
        if (visibility == null)
        {
            return false;
        }

        var value = visibility.TryGetValue(subObject.Name, out var byName)
            || (subObject.Bone?.Name != null && visibility.TryGetValue(subObject.Bone.Name, out byName));
        return value && (invert ? !byName : byName);
    }

    // TODO(Port): Implement this.
    public bool ShadowsEnabled { get; set; }

    private Matrix4x3 _transformMatrix;

    private ColorFlashHelper? _selectionFlashHelper;
    private ColorFlashHelper? _scriptedFlashHelper;

    private ObjectDecalType _terrainDecalType;

    private float _explicitOpacity;
    private float _stealthOpacity;
    private float _effectiveStealthOpacity;
    private float _decalOpacityFadeTarget;
    private float _decalOpacityFadeRate;
    private float _decalOpacity;

    private DrawableStatus _status;
    private TintStatus _tintStatus;
    private TintStatus _previousTintStatus;
    private FadingMode _fadeMode;
    private uint _timeElapsedFade;
    private uint _timeToFade;

    private DrawableLocomotorInfo? _locomotorInfo;

    private WheelContactPoints? _wheelContacts;
    private readonly Vector3[] _wheelPoseContacts = new Vector3[4];
    private readonly Vector3[] _wheelPoseWorld = new Vector3[4];
    private readonly Vector3[] _wheelPoseSupports = new Vector3[4];
    private readonly Vector2[] _wheelPoseSamples = new Vector2[4];

    private StealthLookType _stealthLook;

    private uint _flashCount;
    private ColorRgba _flashColor;

    private bool _hidden;
    private bool _hiddenByStealth;

    private float _secondMaterialPassOpacity;

    private bool _instanceMatrixIsIdentity;
    private Matrix4x3 _instanceMatrix;
    private float _instanceScale;

    private readonly DrawableInfo _drawableInfo = new();

    private uint _expirationDate;

    private List<Animation> _animations = [];
    public IReadOnlyList<Animation> Animations => _animations;
    private readonly Dictionary<AnimationType, Animation> _animationMap = [];

    private bool _ambientSoundEnabled;
    private bool _ambientSoundEnabledFromScript;

    private Vector3? _selectionFlashColor;
    private Vector3 SelectionFlashColor => _selectionFlashColor ??=
        _gameEngine.AssetLoadContext.AssetStore.GameData.Current.SelectionFlashHouseColor
            ? GameObject.Owner.Color.ToVector3()
            : new Vector3( // the ini comments say "zero leaves color unaffected, 4.0 is purely saturated", however the value in the ini is 0.5 and value in sav files is 0.25, so either it's hardcoded or the comments are wrong and I choose configurability
                Math.Clamp(_gameEngine.AssetLoadContext.AssetStore.GameData.Current.SelectionFlashSaturationFactor / 2f, 0, 1),
                Math.Clamp(_gameEngine.AssetLoadContext.AssetStore.GameData.Current.SelectionFlashSaturationFactor / 2f, 0, 1),
                Math.Clamp(_gameEngine.AssetLoadContext.AssetStore.GameData.Current.SelectionFlashSaturationFactor / 2f, 0, 1));

    internal Drawable(ObjectDefinition objectDefinition, IGameEngine gameEngine, GameObject gameObject)
    {
        Definition = objectDefinition;
        _gameEngine = gameEngine;
        GameObject = gameObject;

        // the casing on the object names doesn't always match
        _hiddenSubObjects = new Dictionary<string, bool>(StringComparer.InvariantCultureIgnoreCase);
        _shownSubObjects = new Dictionary<string, bool>(StringComparer.InvariantCultureIgnoreCase);

        var drawModules = new List<DrawModule>();
        foreach (var drawDataContainer in objectDefinition.Draws.Values)
        {
            var drawModuleData = (DrawModuleData)drawDataContainer.Data;
            var drawModule = AddDisposable(drawModuleData.CreateDrawModule(this, gameEngine));
            if (drawModule != null)
            {
                // TODO: This will never be null once we've implemented all the draw modules.
                drawModule.Tag = drawDataContainer.Tag;
                drawModules.Add(drawModule);
                _tagToModuleLookup.Add(drawDataContainer.Tag, drawModule);
                AddDisposable(drawModule);
            }
        }

        _drawModules = drawModules.ToArray();

        ModelConditionStates = _drawModules
            .SelectMany(x => x.ModelConditionStates)
            .Distinct()
            .OrderBy(x => x.NumBitsSet)
            .ToList();

        _hiddenDrawModules = new List<string>();

        var clientUpdateModules = new List<ClientUpdateModule>();
        foreach (var clientUpdateModuleDataContainer in objectDefinition.ClientUpdates.Values)
        {
            var clientUpdateModuleData = (ClientUpdateModuleData)clientUpdateModuleDataContainer.Data;
            var clientUpdateModule = AddDisposable(clientUpdateModuleData.CreateModule(this, gameEngine));
            if (clientUpdateModule != null)
            {
                // TODO: This will never be null once we've implemented all the draw modules.
                clientUpdateModule.Tag = clientUpdateModuleDataContainer.Tag;
                clientUpdateModules.Add(clientUpdateModule);
                _tagToModuleLookup.Add(clientUpdateModuleDataContainer.Tag, clientUpdateModule);
            }
        }

        _clientUpdateModules = clientUpdateModules.ToArray();
    }

    // as far as I can tell nothing like this is stored in the actual game, so I'm not sure how this was handled for network games where logic ticks weren't linked to fps (if at all - you can't save a network game, after all)
    private LogicFrame _lastSelectionFlashFrame;

    public void LogicTick(in TimeInterval gameTime)
    {
        var currentFrame = _gameEngine.GameLogic.CurrentFrame;
        if (currentFrame > _lastSelectionFlashFrame)
        {
            _lastSelectionFlashFrame = currentFrame;
            _selectionFlashHelper?.StepFrame();
        }

        foreach (var clientUpdateModule in _clientUpdateModules)
        {
            clientUpdateModule.ClientUpdate(gameTime);
        }
    }

    public void TriggerSelection()
    {
        _selectionFlashHelper ??= new ColorFlashHelper(); // this is dynamically created in generals - units don't get one until they have been selected
        _selectionFlashHelper.StartSelection(SelectionFlashColor);
    }

    public void AddAnimation(AnimationType animationName)
    {
        if (_animationMap.ContainsKey(animationName))
        {
            return;
        }

        var animationTemplate = _gameEngine.Game.AssetStore.Animations.GetByName(Animation.AnimationTypeToName(animationName));
        var animation = new Animation(animationTemplate, _gameEngine.LogicFramesPerSecond);

        _animations.Add(animation);
        _animationMap[animationName] = animation;
    }

    public void RemoveAnimation(AnimationType animationType)
    {
        if (_animationMap.Remove(animationType))
        {
            // todo: this can result in a lot of allocations
            _animations = _animations.Where(a => a.AnimationType != animationType).ToList();
        }
    }

    internal void CopyModelConditionFlags(BitArray<ModelConditionFlag> newFlags)
    {
        ModelConditionFlags.CopyFrom(newFlags);
    }

    // TODO: This probably shouldn't be here.
    public Matrix4x4? GetWeaponFireFXBoneTransform(WeaponSlot slot, int index)
    {
        foreach (var drawModule in DrawModules)
        {
            var fireFXBone = drawModule.GetWeaponFireFXBone(slot);
            if (fireFXBone != null)
            {
                var (modelInstance, bone) = FindWeaponBone(drawModule, fireFXBone, index);
                if (bone != null)
                {
                    return modelInstance!.AbsoluteBoneTransforms[bone.Index];
                }

                break;
            }
        }

        return null;
    }

    // TODO: This probably shouldn't be here.
    public Matrix4x4? GetWeaponLaunchBoneTransform(WeaponSlot slot, int index)
    {
        foreach (var drawModule in DrawModules)
        {
            var launchBone = drawModule.GetWeaponLaunchBone(slot);
            if (launchBone != null)
            {
                var (modelInstance, bone) = FindWeaponBone(drawModule, launchBone, index);
                if (bone != null)
                {
                    // Compose the bone's root-relative transform with the object's current
                    // transform: this is called from logic (projectile launch), which cannot
                    // depend on render-time AbsoluteBoneTransforms having been refreshed.
                    return modelInstance!.RelativeBoneTransforms[bone.Index]
                        * GameObject.ModelTransform.Matrix
                        * GameObject.Transform.Matrix;
                }

                break;
            }
        }

        return null;
    }

    /// <summary>
    /// Weapon bones are named <c>BoneNN</c> where NN enumerates the weapons on the slot. A
    /// single-weapon slot has only the 01 bone regardless of which slot it is (the Humvee's
    /// secondary TOW launcher bone is WEAPONB01), so the exact index falls back to 01.
    /// </summary>
    private static (ModelInstance? modelInstance, ModelBone? bone) FindWeaponBone(
        DrawModule drawModule,
        string boneName,
        int index)
    {
        var (modelInstance, bone) = drawModule.FindBone(boneName + (index + 1).ToString("D2"));
        if (bone == null && index != 0)
        {
            (modelInstance, bone) = drawModule.FindBone(boneName + "01");
        }

        return (modelInstance, bone);
    }

    public (ModelInstance? modelInstance, ModelBone? bone) FindBone(string boneName)
    {
        foreach (var drawModule in DrawModules)
        {
            var (modelInstance, bone) = drawModule.FindBone(boneName);
            if (bone != null)
            {
                return (modelInstance, bone);
            }
        }

        return (null, null);
    }

    private readonly List<AxisAlignedBoundingBox> _partBoundsScratch = [];

    internal bool TryGetModelSpacePartBounds(out IReadOnlyList<AxisAlignedBoundingBox> partBounds)
    {
        // Scratch reuse: callers consume the list synchronously (damage-effect contact only).
        _partBoundsScratch.Clear();
        foreach (var drawModule in DrawModules)
        {
            drawModule.TryGetModelSpacePartBounds(_partBoundsScratch);
        }

        if (_partBoundsScratch.Count == 0)
        {
            partBounds = [];
            return false;
        }

        partBounds = _partBoundsScratch;
        return true;
    }

    // TODO: Cache this.
    public T? FindClientUpdateModule<T>()
        where T : ClientUpdateModule
    {
        foreach (var clientUpdateModule in _clientUpdateModules)
        {
            if (clientUpdateModule is T t)
            {
                return t;
            }
        }

        return null;
    }

    internal void BuildRenderList(RenderList renderList, Camera camera, in TimeInterval gameTime, in Matrix4x4 worldMatrix, in MeshShaderResources.RenderItemConstantsPS renderItemConstantsPS)
    {
        var castsShadow = false;
        switch (Definition.Shadow)
        {
            case ObjectShadowType.ShadowVolume:
            case ObjectShadowType.ShadowVolumeNew:
                castsShadow = true;
                break;
        }

        var finalMatrix = BuildPosedRenderMatrix(worldMatrix);

        // Update all draw modules
        foreach (var drawModule in DrawModules)
        {
            if (_hiddenDrawModules.Contains(drawModule.Tag))
            {
                continue;
            }

            var pitchShift = renderItemConstantsPS;
            if (_selectionFlashHelper?.IsActive == true)
            {
                pitchShift = pitchShift with
                {
                    TintColor = pitchShift.TintColor + _selectionFlashHelper.CurrentColor,
                };
            }

            drawModule.Update(gameTime);

            drawModule.SetWorldMatrix(finalMatrix);

            drawModule.BuildRenderList(
                renderList,
                camera,
                castsShadow,
                pitchShift,
                _shownSubObjects,
                _hiddenSubObjects);
        }
    }

    internal Matrix4x4 BuildRenderMatrix(in Matrix4x4 worldMatrix)
    {
        var finalMatrix = InstanceMatrix * worldMatrix;
        if (GameObject?.AIUpdate is JetAIUpdate jetAIUpdate)
        {
            if (jetAIUpdate.ModuleData.KeepsParkingSpaceWhenAirborne
                && !jetAIUpdate.ModuleData.ImportedMinHeightIsCruisingHeight)
            {
                var terrainHeight = _gameEngine.Terrain.HeightMap.GetHeight(finalMatrix.M41, finalMatrix.M42);
                if (finalMatrix.M43 - terrainHeight <= 10)
                {
                    var lift = GetJetRenderLift(finalMatrix, jetAIUpdate.ModuleData.MinHeight);
                    if (lift > 0)
                    {
                        finalMatrix.M43 += lift;
                    }
                }
            }
        }

        return finalMatrix;
    }

    private JetContactSurface? GetJetBaseSurface()
    {
        if (GameObject?.AIUpdate is not JetAIUpdate update
            || update.Base?.Client is not Drawable baseDrawable
            || ReferenceEquals(baseDrawable, this)
            || !baseDrawable.TryGetJetContactSurface(update.ModuleData.MinHeight, out var surface))
        {
            return null;
        }

        return surface;
    }

    private float? GetJetPadHeight(
        JetContactSurface? surface,
        float minHeight,
        float x,
        float y,
        bool includeAboveCeiling)
    {
        return surface?.GetHeight(
            x,
            y,
            _gameEngine.Terrain.HeightMap.GetHeight(x, y) + minHeight,
            includeAboveCeiling);
    }

    private bool TryGetJetRequiredLift(
        in Matrix4x4 levelPose,
        float lowestContactVertex,
        JetContactSurface? surface,
        float minHeight,
        out float requiredLift)
    {
        requiredLift = 0;
        JetVertexPasses++;
        var foundVertex = false;
        foreach (var item in _jetAirframeMeshes)
        {
            var meshToWorld = item.BoneToModel * levelPose;
            foreach (var vertex in item.Mesh.RigidVertexPositions)
            {
                var point = Vector3.Transform(vertex, meshToWorld);
                var terrain = _gameEngine.Terrain.HeightMap.GetHeight(point.X, point.Y);
                requiredLift = MathF.Max(requiredLift, terrain + JetGroundClearance - point.Z);
                var isContact = point.Z - lowestContactVertex <= 0.02f;
                var pad = GetJetPadHeight(surface, minHeight, point.X, point.Y, isContact);
                if (pad.HasValue)
                {
                    requiredLift = MathF.Max(requiredLift, pad.Value + JetGroundClearance - point.Z);
                }

                foundVertex = true;
            }
        }

        requiredLift = MathF.Max(0, requiredLift);
        return foundVertex;
    }

    /// <summary>
    /// Fills the reusable list with the visible rigid airframe meshes and their bone-to-model transforms.
    /// Callers read the list before any other walk on this instance.
    /// </summary>
    private void CollectJetAirframeMeshes(bool excludeBurnerFx)
    {
        JetMeshCollections++;
        _jetAirframeMeshes.Clear();
        var objectRadius = 0f;
        foreach (var drawModule in DrawModules)
        {
            if (_hiddenDrawModules.Contains(drawModule.Tag)
                || !drawModule.IsVisible
                || drawModule is not W3dModelDraw modelDraw
                || modelDraw.ActiveModelInstanceOrNull is not { } instance)
            {
                continue;
            }

            for (var index = 0; index < instance.Model.SubObjects.Length; index++)
            {
                var subObject = instance.Model.SubObjects[index];
                if (instance.MeshInstances[index] == null
                    || !instance.PropertyState.IsSubObjectVisible(index)
                    || !instance.BoneFrameVisibilities[subObject.Bone.Index]
                    || IsSubObjectHidden(_hiddenSubObjects, subObject)
                    || IsSubObjectHidden(_shownSubObjects, subObject, invert: true)
                    || (excludeBurnerFx && subObject.Name.StartsWith("BURNERFX", StringComparison.OrdinalIgnoreCase))
                    || subObject.RenderObject is not ModelMesh mesh
                    || mesh.Hidden
                    || mesh.Skinned)
                {
                    continue;
                }

                var boneToModel = instance.RelativeBoneTransforms[subObject.Bone.Index];
                _jetAirframeMeshes.Add(new JetAirframeMesh(mesh, boneToModel));
                objectRadius = MathF.Max(objectRadius, GetJetBoneSpaceRadius(mesh, boneToModel));
            }
        }

        _jetAirframeObjectRadius = objectRadius;
    }

    private float GetLowestJetVertexZ(in Matrix4x4 pose)
    {
        JetVertexPasses++;
        var lowest = float.PositiveInfinity;
        foreach (var item in _jetAirframeMeshes)
        {
            var meshToWorld = item.BoneToModel * pose;
            foreach (var vertex in item.Mesh.RigidVertexPositions)
            {
                lowest = MathF.Min(lowest, Vector3.Transform(vertex, meshToWorld).Z);
            }
        }

        return lowest;
    }

    private bool TryGetJetContactSurface(float minHeight, out JetContactSurface surface)
    {
        var matrix = InstanceMatrix * GameObject.ModelTransform.Matrix * GameObject.Transform.Matrix;
        // The visible mesh list and its bone transforms carry sub-object and bone visibility, show/hide and animation.
        CollectJetAirframeMeshes(excludeBurnerFx: false);
        if (_jetContactSurface != null
            && _jetContactSurfaceMatrix == matrix
            && _jetContactSurfaceMinHeight == minHeight
            && SameAirframeMeshes(_jetContactSurfaceMeshes, _jetAirframeMeshes))
        {
            surface = _jetContactSurface;
            return true;
        }

        var next = new JetContactSurface();
        JetVertexPasses++;
        foreach (var item in _jetAirframeMeshes)
        {
            var mesh = item.Mesh;
            var meshToWorld = item.BoneToModel * matrix;
            for (var triangle = 0; triangle < mesh.RigidTriangleIndices.Length; triangle += 3)
            {
                var a = Vector3.Transform(mesh.RigidVertexPositions[mesh.RigidTriangleIndices[triangle]], meshToWorld);
                var b = Vector3.Transform(mesh.RigidVertexPositions[mesh.RigidTriangleIndices[triangle + 1]], meshToWorld);
                var c = Vector3.Transform(mesh.RigidVertexPositions[mesh.RigidTriangleIndices[triangle + 2]], meshToWorld);
                next.Add(a, b, c);
            }
        }

        var originZ = Vector3.Transform(Vector3.Zero, matrix).Z;
        var ceiling = float.NegativeInfinity;
        foreach (var waypoint in GetJetWaypointBones())
        {
            if (!TryGetBonePose(waypoint, out var bonePose))
            {
                continue;
            }

            var point = Vector3.Transform(Vector3.Zero, bonePose * matrix);
            var terrain = _gameEngine.Terrain.HeightMap.GetHeight(point.X, point.Y);
            var pavement = next.GetHeight(point.X, point.Y, terrain + minHeight, includeAboveCeiling: true);
            if (pavement.HasValue)
            {
                ceiling = MathF.Max(ceiling, pavement.Value - originZ);
            }
        }

        next.SetPavementCeiling(ceiling, originZ);
        _jetContactSurface = next;
        _jetContactSurfaceMatrix = matrix;
        _jetContactSurfaceMinHeight = minHeight;
        _jetContactSurfaceMeshes.Clear();
        _jetContactSurfaceMeshes.AddRange(_jetAirframeMeshes);
        surface = next;
        return true;
    }

    private static IEnumerable<string> GetJetWaypointBones()
    {
        for (var runway = 1; runway <= 2; runway++)
        {
            yield return $"RUNWAYSTART{runway}";
            yield return $"RUNWAYEND{runway}";
            for (var parking = 1; parking <= 2; parking++)
            {
                yield return $"RUNWAY{runway}PARKING{parking}";
                yield return $"RUNWAY{runway}PREP{parking}";
                yield return $"RUNWAY{runway}PARK{parking}HAN";
            }
        }
    }

    internal Matrix4x4 BuildPosedRenderMatrix(in Matrix4x4 worldMatrix)
    {
        var finalMatrix = BuildRenderMatrix(worldMatrix);
        ApplyPhysicsTransform(ref finalMatrix);
        return finalMatrix;
    }

    /// <summary>
    /// Render entry point for an object-backed drawable: reads logic state (sold/placement
    /// status, owner color, transforms) and delegates to the draw modules.
    /// </summary>
    public void BuildObjectRenderList(RenderList renderList, Camera camera, in TimeInterval gameTime)
    {
        var gameObject = GameObject;

        if (gameObject.ModelConditionFlags.Get(ModelConditionFlag.Sold) || gameObject.Hidden)
        {
            return;
        }

        var renderItemConstantsPS = new MeshShaderResources.RenderItemConstantsPS
        {
            HouseColor = gameObject.Owner.Color.ToVector3(),
            Opacity = gameObject.IsPlacementPreview ? 0.7f : 1.0f,
            TintColor = gameObject.IsPlacementInvalid ? new Vector3(1, 0.3f, 0.3f) : Vector3.One,
        };

        // This must be done after processing anything that might update this object's transform.
        var worldMatrix = gameObject.ModelTransform.Matrix * gameObject.Transform.Matrix;
        BuildRenderList(renderList, camera, gameTime, worldMatrix, renderItemConstantsPS);
    }

    private void ApplyPhysicsTransform(ref Matrix4x4 matrix)
    {
        var obj = GameObject;

        if (obj == null || obj.IsDisabledByType(DisabledType.Held))
        {
            return;
        }

        // TODO(Port): Port more checks.
        var frozen = // _gameEngine.Scene3D.TacticalView.IsTimeFrozen ||
            !_gameEngine.Scene3D.TacticalView.IsCameraMovementFinished;
        //_gameEngine.Game.Scripting.IsTimeFrozenDebug ||
        //_gameEngine.Game.Scripting.IsTimeFrozenScript;

        if (frozen)
        {
            return;
        }

        if (CalculatePhysicsTransform(out var info))
        {
            var unposedMatrix = matrix;
            var unconstrainedMatrix = Matrix4x4.CreateRotationZ(info.TotalYaw)
                * Matrix4x4.CreateRotationX(-info.TotalRoll)
                * Matrix4x4.CreateRotationY(info.TotalPitch)
                * Matrix4x4.CreateTranslation(0, 0, info.TotalZ)
                * unposedMatrix;

            if (GameObject.AIUpdate?.CurrentLocomotor?.Appearance == LocomotorAppearance.FourWheels)
            {
                ApplyBridgeWheelPose(ref unconstrainedMatrix);
            }

            if (GameObject.AIUpdate is JetAIUpdate jetAIUpdate
                && jetAIUpdate.ModuleData.KeepsParkingSpaceWhenAirborne
                && !jetAIUpdate.ModuleData.ImportedMinHeightIsCruisingHeight
                && !GameObject.IsEffectivelyDead)
            {
                LastJetUnconstrainedPitch = GetNoseUpPitch(unconstrainedMatrix);
                if (TryConstrainJetPose(unposedMatrix, info, unconstrainedMatrix, jetAIUpdate.ModuleData.MinHeight, out var constrainedMatrix))
                {
                    matrix = constrainedMatrix;
                    return;
                }
            }

            matrix = unconstrainedMatrix;
        }
    }

    private static float GetNoseUpPitch(in Matrix4x4 matrix)
    {
        var nose = Vector3.TransformNormal(Vector3.UnitX, matrix);
        return MathF.Asin(Math.Clamp(nose.Z, -1, 1));
    }

    private bool TryConstrainJetPose(
        in Matrix4x4 unposedMatrix,
        in PhysicsTransformInfo physics,
        in Matrix4x4 unconstrainedMatrix,
        float minHeight,
        out Matrix4x4 constrainedMatrix)
    {
        constrainedMatrix = unconstrainedMatrix;
        CollectJetAirframeMeshes(excludeBurnerFx: true);
        var scratch = GetJetPoseScratch();
        var radius = GetJetAirframeRadius(unposedMatrix);
        ComputeJetTerrainCover(scratch, unconstrainedMatrix.M41, unconstrainedMatrix.M42, radius);
        if (unconstrainedMatrix.M43 - radius >= scratch.CoverMaximum + MathF.Max(minHeight, 0) + JetGroundClearance)
        {
            return false;
        }

        var surface = GetJetBaseSurface();
        var memo = _jetConstrainMemo ??= new JetPoseMemo();
        if (JetPoseMemoEnabled && MatchesJetPoseMemo(memo, scratch, surface, minHeight, unposedMatrix, unconstrainedMatrix, physics))
        {
            constrainedMatrix = memo.Result;
            return memo.Success;
        }

        var success = ComputeJetConstrainedPose(unposedMatrix, physics, unconstrainedMatrix, surface, minHeight, out constrainedMatrix);
        StoreJetPoseMemo(memo, scratch, surface, minHeight, unposedMatrix, unconstrainedMatrix, physics);
        memo.Success = success;
        memo.Result = constrainedMatrix;
        return success;
    }

    private static Matrix4x4 ComposeJetPose(
        in Matrix4x4 unposedMatrix,
        in PhysicsTransformInfo physics,
        float pitchFraction,
        in Matrix4x4 originMatrix)
    {
        var result = Matrix4x4.CreateRotationZ(physics.TotalYaw)
            * Matrix4x4.CreateRotationX(-physics.TotalRoll)
            * Matrix4x4.CreateRotationY(physics.TotalPitch * pitchFraction)
            * Matrix4x4.CreateTranslation(0, 0, physics.TotalZ)
            * unposedMatrix;
        result.M41 = originMatrix.M41;
        result.M42 = originMatrix.M42;
        result.M43 = originMatrix.M43;
        return result;
    }

    private bool TryGetJetRestingGround(
        in Matrix4x4 levelPose,
        JetContactSurface? surface,
        float minHeight,
        out float restingGround)
    {
        restingGround = float.NegativeInfinity;
        var lowestContactVertex = GetLowestJetVertexZ(levelPose);
        if (float.IsPositiveInfinity(lowestContactVertex))
        {
            return false;
        }

        JetVertexPasses++;
        var foundContact = false;
        foreach (var item in _jetAirframeMeshes)
        {
            var meshToWorld = item.BoneToModel * levelPose;
            foreach (var vertex in item.Mesh.RigidVertexPositions)
            {
                var point = Vector3.Transform(vertex, meshToWorld);
                if (point.Z - lowestContactVertex > 0.02f)
                {
                    continue;
                }

                var pad = GetJetPadHeight(surface, minHeight, point.X, point.Y, includeAboveCeiling: true);
                if (pad.HasValue)
                {
                    restingGround = MathF.Max(restingGround, pad.Value);
                }

                foundContact = true;
            }
        }

        return foundContact;
    }

    private bool TryGetJetMinimumClearance(
        in Matrix4x4 pose,
        JetContactSurface? surface,
        float minHeight,
        float restingGround,
        out float minimumClearance)
    {
        minimumClearance = float.PositiveInfinity;
        var lowestVertex = GetLowestJetVertexZ(pose);
        JetVertexPasses++;
        var foundVertex = false;
        foreach (var item in _jetAirframeMeshes)
        {
            var meshToWorld = item.BoneToModel * pose;
            foreach (var vertex in item.Mesh.RigidVertexPositions)
            {
                var point = Vector3.Transform(vertex, meshToWorld);
                var terrain = _gameEngine.Terrain.HeightMap.GetHeight(point.X, point.Y);
                var isContact = point.Z - lowestVertex <= 0.02f;
                var pad = GetJetPadHeight(surface, minHeight, point.X, point.Y, isContact);
                var ground = MathF.Max(terrain, restingGround);
                if (pad.HasValue)
                {
                    ground = MathF.Max(ground, pad.Value);
                }

                minimumClearance = MathF.Min(minimumClearance, point.Z - ground);
                foundVertex = true;
            }
        }

        return foundVertex;
    }

    /// <summary>
    /// Checks whether every airframe vertex clears threshold above the ground. Stops at the first vertex that does not.
    /// </summary>
    private JetClearanceScan ScanJetClearance(
        in Matrix4x4 pose,
        float restingGround,
        JetContactSurface? surface,
        float minHeight,
        float threshold)
    {
        JetVertexPasses++;
        var lowestVertex = float.PositiveInfinity;
        var anyVertex = false;
        foreach (var item in _jetAirframeMeshes)
        {
            var meshToWorld = item.BoneToModel * pose;
            foreach (var vertex in item.Mesh.RigidVertexPositions)
            {
                lowestVertex = MathF.Min(lowestVertex, Vector3.Transform(vertex, meshToWorld).Z);
                anyVertex = true;
            }
        }

        if (!anyVertex)
        {
            return JetClearanceScan.NoVertices;
        }

        JetVertexPasses++;
        foreach (var item in _jetAirframeMeshes)
        {
            var meshToWorld = item.BoneToModel * pose;
            foreach (var vertex in item.Mesh.RigidVertexPositions)
            {
                var point = Vector3.Transform(vertex, meshToWorld);
                var terrain = _gameEngine.Terrain.HeightMap.GetHeight(point.X, point.Y);
                var isContact = point.Z - lowestVertex <= 0.02f;
                var pad = GetJetPadHeight(surface, minHeight, point.X, point.Y, isContact);
                var ground = MathF.Max(terrain, restingGround);
                if (pad.HasValue)
                {
                    ground = MathF.Max(ground, pad.Value);
                }

                // Written as a negated comparison so a NaN clearance counts as a failure.
                if (!(point.Z - ground >= threshold))
                {
                    return JetClearanceScan.Violated;
                }
            }
        }

        return JetClearanceScan.AllClear;
    }

    private bool ComputeJetConstrainedPose(
        in Matrix4x4 unposedMatrix,
        in PhysicsTransformInfo physics,
        in Matrix4x4 unconstrainedMatrix,
        JetContactSurface? surface,
        float minHeight,
        out Matrix4x4 constrainedMatrix)
    {
        constrainedMatrix = unconstrainedMatrix;
        var levelMatrix = ComposeJetPose(unposedMatrix, physics, 0, unconstrainedMatrix);
        if (!TryGetJetRestingGround(levelMatrix, surface, minHeight, out var restingGround))
        {
            return false;
        }

        var threshold = JetGroundClearance - JetGroundClearanceTolerance;
        if (ScanJetClearance(unconstrainedMatrix, restingGround, surface, minHeight, threshold) != JetClearanceScan.Violated)
        {
            return false;
        }

        if (!TryGetJetMinimumClearance(levelMatrix, surface, minHeight, restingGround, out var levelClearance)
            || levelClearance < threshold)
        {
            if (float.IsFinite(levelClearance))
            {
                levelMatrix.M43 += JetGroundClearance - levelClearance;
            }

            constrainedMatrix = levelMatrix;
            return true;
        }

        var low = 0f;
        var high = 1f;
        for (var iteration = 0; iteration < 16; iteration++)
        {
            var fraction = (low + high) * 0.5f;
            var candidate = ComposeJetPose(unposedMatrix, physics, fraction, unconstrainedMatrix);
            if (ScanJetClearance(candidate, restingGround, surface, minHeight, threshold) == JetClearanceScan.AllClear)
            {
                low = fraction;
            }
            else
            {
                high = fraction;
            }
        }

        constrainedMatrix = ComposeJetPose(unposedMatrix, physics, low, unconstrainedMatrix);
        return true;
    }

    private float GetJetRenderLift(in Matrix4x4 pose, float minHeight)
    {
        CollectJetAirframeMeshes(excludeBurnerFx: true);
        var scratch = GetJetPoseScratch();
        var radius = GetJetAirframeRadius(pose);
        ComputeJetTerrainCover(scratch, pose.M41, pose.M42, radius);
        if (pose.M43 - radius >= scratch.CoverMaximum + MathF.Max(minHeight, 0) + JetGroundClearance)
        {
            return 0;
        }

        var surface = GetJetBaseSurface();
        var memo = _jetLiftMemo ??= new JetPoseMemo();
        if (JetPoseMemoEnabled && MatchesJetPoseMemo(memo, scratch, surface, minHeight, pose, Matrix4x4.Identity, default))
        {
            return memo.Lift;
        }

        var lift = ComputeJetRenderLift(pose, surface, minHeight);
        StoreJetPoseMemo(memo, scratch, surface, minHeight, pose, Matrix4x4.Identity, default);
        memo.Lift = lift;
        return lift;
    }

    private float ComputeJetRenderLift(in Matrix4x4 pose, JetContactSurface? surface, float minHeight)
    {
        var lowestContactVertex = GetLowestJetVertexZ(pose);
        if (float.IsPositiveInfinity(lowestContactVertex))
        {
            return 0;
        }

        return TryGetJetRequiredLift(pose, lowestContactVertex, surface, minHeight, out var requiredLift) && requiredLift > 0
            ? requiredLift
            : 0;
    }

    private JetPoseScratch GetJetPoseScratch()
    {
        return _jetPoseScratch ??= new JetPoseScratch();
    }

    /// <summary>
    /// Upper bound on the distance from the pose origin to any airframe vertex under any rotation or pitch of the pose.
    /// The margin absorbs float rounding only.
    /// </summary>
    private float GetJetAirframeRadius(in Matrix4x4 pose)
    {
        return _jetAirframeObjectRadius * GetJetLinearNormBound(pose) * JetBoundMargin;
    }

    private const float JetBoundMargin = 1.0001f;

    private static float GetJetBoneSpaceRadius(ModelMesh mesh, in Matrix4x4 boneToModel)
    {
        var localRadius = JetMeshLocalRadii.GetValue(mesh, static m => new StrongBox<float>(ComputeJetLocalRadius(m))).Value;
        var offset = MathF.Sqrt(
            boneToModel.M41 * boneToModel.M41 + boneToModel.M42 * boneToModel.M42 + boneToModel.M43 * boneToModel.M43);
        return localRadius * GetJetLinearNormBound(boneToModel) + offset;
    }

    private static float ComputeJetLocalRadius(ModelMesh mesh)
    {
        var largestSquared = 0f;
        foreach (var vertex in mesh.RigidVertexPositions)
        {
            largestSquared = MathF.Max(largestSquared, vertex.LengthSquared());
        }

        return MathF.Sqrt(largestSquared) * JetBoundMargin;
    }

    /// <summary>
    /// Upper bound on the spectral norm of the linear part of <paramref name="matrix"/>. For a row vector v,
    /// |v L| is at most |v| times the largest singular value of L, whose square is the largest eigenvalue of
    /// L Lᵀ. That eigenvalue is at most the largest absolute row sum of the symmetric matrix L Lᵀ (Gershgorin).
    /// Exact for a rotation times a uniform scale s (the bound is s).
    /// </summary>
    private static float GetJetLinearNormBound(in Matrix4x4 matrix)
    {
        var r0 = new Vector3(matrix.M11, matrix.M12, matrix.M13);
        var r1 = new Vector3(matrix.M21, matrix.M22, matrix.M23);
        var r2 = new Vector3(matrix.M31, matrix.M32, matrix.M33);
        var sum0 = MathF.Abs(Vector3.Dot(r0, r0)) + MathF.Abs(Vector3.Dot(r0, r1)) + MathF.Abs(Vector3.Dot(r0, r2));
        var sum1 = MathF.Abs(Vector3.Dot(r1, r0)) + MathF.Abs(Vector3.Dot(r1, r1)) + MathF.Abs(Vector3.Dot(r1, r2));
        var sum2 = MathF.Abs(Vector3.Dot(r2, r0)) + MathF.Abs(Vector3.Dot(r2, r1)) + MathF.Abs(Vector3.Dot(r2, r2));
        return MathF.Sqrt(MathF.Max(sum0, MathF.Max(sum1, sum2)));
    }

    /// <summary>
    /// Fills the scratch cover with every height-map cell the radius can reach around (x, y), plus one cell of margin.
    /// </summary>
    private void ComputeJetTerrainCover(JetPoseScratch scratch, float x, float y, float radius)
    {
        var heightMap = _gameEngine.Terrain.HeightMap;
        var border = heightMap.BorderWidth;
        scratch.CoverX0 = GetJetCoverIndex(x - radius, heightMap.Width, border, -1);
        scratch.CoverX1 = GetJetCoverIndex(x + radius, heightMap.Width, border, 2);
        scratch.CoverY0 = GetJetCoverIndex(y - radius, heightMap.Height, border, -1);
        scratch.CoverY1 = GetJetCoverIndex(y + radius, heightMap.Height, border, 2);
        var count = (scratch.CoverX1 - scratch.CoverX0 + 1) * (scratch.CoverY1 - scratch.CoverY0 + 1);
        if (scratch.Cover.Length < count)
        {
            scratch.Cover = new float[count];
        }

        var maximum = float.NegativeInfinity;
        var index = 0;
        for (var cellX = scratch.CoverX0; cellX <= scratch.CoverX1; cellX++)
        {
            for (var cellY = scratch.CoverY0; cellY <= scratch.CoverY1; cellY++)
            {
                var height = heightMap.GetHeight(cellX, cellY);
                scratch.Cover[index++] = height;
                maximum = MathF.Max(maximum, height);
            }
        }

        scratch.CoverCount = count;
        scratch.CoverMaximum = maximum;
    }

    private static int GetJetCoverIndex(float world, int cellCount, int border, int margin)
    {
        var position = Math.Clamp(world / Panopticon.Terrain.HeightMap.HorizontalScale + border, 0f, cellCount - 1);
        return Math.Clamp((int)MathF.Floor(position) + margin, 0, cellCount - 1);
    }

    private bool MatchesJetPoseMemo(
        JetPoseMemo memo,
        JetPoseScratch scratch,
        JetContactSurface? surface,
        float minHeight,
        in Matrix4x4 poseA,
        in Matrix4x4 poseB,
        in PhysicsTransformInfo physics)
    {
        if (!memo.Valid
            || !ReferenceEquals(memo.Surface, surface)
            || !SameFloatBits(memo.MinHeight, minHeight)
            || !SameMatrixBits(memo.PoseA, poseA)
            || !SameMatrixBits(memo.PoseB, poseB)
            || !SameFloatBits(memo.Physics.TotalYaw, physics.TotalYaw)
            || !SameFloatBits(memo.Physics.TotalRoll, physics.TotalRoll)
            || !SameFloatBits(memo.Physics.TotalPitch, physics.TotalPitch)
            || !SameFloatBits(memo.Physics.TotalZ, physics.TotalZ)
            || memo.CoverX0 != scratch.CoverX0
            || memo.CoverX1 != scratch.CoverX1
            || memo.CoverY0 != scratch.CoverY0
            || memo.CoverY1 != scratch.CoverY1
            || memo.CoverCount != scratch.CoverCount
            || memo.Items.Count != _jetAirframeMeshes.Count)
        {
            return false;
        }

        for (var i = 0; i < scratch.CoverCount; i++)
        {
            if (!SameFloatBits(memo.Cover[i], scratch.Cover[i]))
            {
                return false;
            }
        }

        for (var i = 0; i < memo.Items.Count; i++)
        {
            if (!ReferenceEquals(memo.Items[i].Mesh, _jetAirframeMeshes[i].Mesh)
                || !SameMatrixBits(memo.Items[i].BoneToModel, _jetAirframeMeshes[i].BoneToModel))
            {
                return false;
            }
        }

        return true;
    }

    private void StoreJetPoseMemo(
        JetPoseMemo memo,
        JetPoseScratch scratch,
        JetContactSurface? surface,
        float minHeight,
        in Matrix4x4 poseA,
        in Matrix4x4 poseB,
        in PhysicsTransformInfo physics)
    {
        memo.Valid = true;
        memo.PoseA = poseA;
        memo.PoseB = poseB;
        memo.Physics = physics;
        memo.MinHeight = minHeight;
        memo.Surface = surface;
        memo.Items.Clear();
        memo.Items.AddRange(_jetAirframeMeshes);
        memo.CoverX0 = scratch.CoverX0;
        memo.CoverX1 = scratch.CoverX1;
        memo.CoverY0 = scratch.CoverY0;
        memo.CoverY1 = scratch.CoverY1;
        memo.CoverCount = scratch.CoverCount;
        if (memo.Cover.Length < scratch.CoverCount)
        {
            memo.Cover = new float[scratch.CoverCount];
        }

        Array.Copy(scratch.Cover, memo.Cover, scratch.CoverCount);
    }

    private static bool SameFloatBits(float a, float b)
    {
        return BitConverter.SingleToInt32Bits(a) == BitConverter.SingleToInt32Bits(b);
    }

    private static bool SameAirframeMeshes(List<JetAirframeMesh> cached, List<JetAirframeMesh> current)
    {
        if (cached.Count != current.Count)
        {
            return false;
        }

        for (var i = 0; i < current.Count; i++)
        {
            if (!ReferenceEquals(cached[i].Mesh, current[i].Mesh)
                || !SameMatrixBits(cached[i].BoneToModel, current[i].BoneToModel))
            {
                return false;
            }
        }

        return true;
    }

    private static bool SameMatrixBits(in Matrix4x4 a, in Matrix4x4 b)
    {
        return SameFloatBits(a.M11, b.M11) && SameFloatBits(a.M12, b.M12) && SameFloatBits(a.M13, b.M13) && SameFloatBits(a.M14, b.M14)
            && SameFloatBits(a.M21, b.M21) && SameFloatBits(a.M22, b.M22) && SameFloatBits(a.M23, b.M23) && SameFloatBits(a.M24, b.M24)
            && SameFloatBits(a.M31, b.M31) && SameFloatBits(a.M32, b.M32) && SameFloatBits(a.M33, b.M33) && SameFloatBits(a.M34, b.M34)
            && SameFloatBits(a.M41, b.M41) && SameFloatBits(a.M42, b.M42) && SameFloatBits(a.M43, b.M43) && SameFloatBits(a.M44, b.M44);
    }

    /// <summary>
    /// Falsification toggle for the corridor tyre pose: false keeps every vehicle's pose exactly
    /// as before the corridor pose existed. Test-only; always true in shipped builds.
    /// </summary>
    internal static bool BridgeWheelPoseEnabled = true;

    /// <summary>
    /// Render-only tyre pose for four-wheel vehicles on generated-bridge corridors: the
    /// body's current tyre plane is rotated onto the support under the four tyres and
    /// lifted clear of it, eased in and out by the corridor weight. Nothing here reads or
    /// writes logic state; no corridor, no four-tyre model or a zero weight leaves the
    /// pose exactly as before.
    /// </summary>
    private void ApplyBridgeWheelPose(ref Matrix4x4 matrix)
    {
        if (!BridgeWheelPoseEnabled)
        {
            return;
        }

        var terrainLogic = _gameEngine.Game.TerrainLogic;

        if (!terrainLogic.HasBridgeCorridors)
        {
            return;
        }

        // The first W3dModelDraw whose active instance exists carries the body mesh; a
        // drawable with none keeps its existing pose.
        ModelInstance? instance = null;

        foreach (var drawModule in DrawModules)
        {
            if (drawModule is W3dModelDraw candidate && candidate.ActiveModelInstanceOrNull != null)
            {
                instance = candidate.ActiveModelInstanceOrNull;
                break;
            }
        }

        if (instance == null)
        {
            return;
        }

        // Gate before any tyre lookup, import or allocation. A model that has never been imported
        // has no bounds yet and falls through, which imports it.
        if (WheelTyreModel.TryGetCached(instance.Model) is { } cached)
        {
            // TryGetContacts can only succeed with exactly four tyres, so other models keep their pose.
            if (cached.Tyres.Count != WheelContactPoints.TyreCount)
            {
                return;
            }

            if (TryGetTyreFootprint(instance, cached, matrix, out var footprintCentre, out var footprintRadius) && !terrainLogic.CanReachBridgeCorridorPose(footprintCentre, footprintRadius))
            {
                return;
            }
        }

        _wheelContacts ??= new WheelContactPoints();
        CorridorTyrePoseEvaluations++;

        if (!_wheelContacts.TryGetContacts(instance, _gameEngine.AssetLoadContext, _wheelPoseContacts))
        {
            return;
        }

        var position = Translation;
        var referenceZ = position.Z + (5f * MetersPerLegacyUnit);

        for (var index = 0; index < _wheelPoseContacts.Length; index++)
        {
            _wheelPoseWorld[index] = Vector3.Transform(_wheelPoseContacts[index], matrix);
            _wheelPoseSamples[index] = new Vector2(_wheelPoseWorld[index].X, _wheelPoseWorld[index].Y);
            _wheelPoseSupports[index] = new Vector3(_wheelPoseWorld[index].X, _wheelPoseWorld[index].Y, SampleSupport(terrainLogic, _wheelPoseWorld[index].X, _wheelPoseWorld[index].Y, referenceZ));
        }

        var weight = terrainLogic.GetBridgeCorridorPoseWeight(_wheelPoseSamples);

        if (weight <= 0f)
        {
            return;
        }

        if (BridgeWheelPose.TrySolve(_wheelPoseWorld, _wheelPoseSupports, position, weight, out var adjustment))
        {
            matrix *= adjustment;
        }
    }

    /// <summary>Test observation: counts how often the corridor tyre pose reaches the contact resolver. Not read by rendering.</summary>
    internal int CorridorTyrePoseEvaluations { get; private set; }

    private const float MetersPerLegacyUnit = (float)UnitConversionPolicy.GeneralsFeetToMeters;

    /// <summary>
    /// Rounding slack added to the tyre footprint radius, 0.01 legacy units in meters. The footprint bound is exact in
    /// real arithmetic; this absorbs the float error of the transforms that the bound is evaluated with.
    /// </summary>
    private const double WheelFootprintRoundingMargin = 1e-2 * UnitConversionPolicy.GeneralsFeetToMeters;

    /// <summary>
    /// Conservative world-XY disc (centre, radius) that contains the four posed tyre contacts. Returns
    /// false when a tyre has no valid bone or any value is not finite; the caller then does not gate.
    /// Proof: a tyre vertex v lies within its bound sphere (c, r). Its posed position v*B satisfies
    /// |v*B - c*B| = |(v - c)*B3| <= r * ||B3||_F, since the translation cancels and the Frobenius
    /// norm bounds the operator norm of the 3x3 part B3. So every posed vertex lies within
    /// |c*B| + r * ||B3||_F of the instance origin, and rho, the largest of these values over the
    /// tyres, bounds the norm of every contact (a mean of posed vertices). The world contact is
    /// contact * M, and its XY depends on the contact only through the first two columns of M3, so by
    /// Cauchy-Schwarz its XY distance from (M41, M42) is at most |contact| * F, where F is the
    /// Frobenius norm of those two columns. Hence every contact's XY lies within rho * F of the
    /// centre, and the margin covers rounding.
    /// </summary>
    internal static bool TryGetTyreFootprint(ModelInstance instance, WheelTyreModel tyres, in Matrix4x4 matrix, out Vector2 centre, out double radius)
    {
        var bones = instance.RelativeBoneTransforms;
        var reach = 0f;

        // An index loop: a foreach over the interface would box an enumerator on every call.
        for (var index = 0; index < tyres.Tyres.Count; index++)
        {
            var tyre = tyres.Tyres[index];

            if (tyre.BoneIndex < 0 || tyre.BoneIndex >= bones.Length)
            {
                centre = default;
                radius = 0d;
                return false;
            }

            var bone = bones[tyre.BoneIndex];
            var posedCentre = Vector3.Transform(tyre.Bound.Centre, bone);
            reach = MathF.Max(reach, posedCentre.Length() + (tyre.Bound.Radius * BoneLinearFrobenius(bone)));
        }

        centre = new Vector2(matrix.M41, matrix.M42);
        radius = (reach * PoseLinearColumnsFrobenius(matrix)) + WheelFootprintRoundingMargin;

        return float.IsFinite(centre.X) && float.IsFinite(centre.Y) && double.IsFinite(radius);
    }

    /// <summary>Frobenius norm of the upper-left 3x3 of a bone matrix.</summary>
    private static float BoneLinearFrobenius(in Matrix4x4 m)
    {
        return MathF.Sqrt((m.M11 * m.M11) + (m.M12 * m.M12) + (m.M13 * m.M13) + (m.M21 * m.M21) + (m.M22 * m.M22) + (m.M23 * m.M23) + (m.M31 * m.M31) + (m.M32 * m.M32) + (m.M33 * m.M33));
    }

    /// <summary>Frobenius norm of the first two columns of the upper-left 3x3 of a pose matrix (the columns that set world X and Y).</summary>
    private static float PoseLinearColumnsFrobenius(in Matrix4x4 m)
    {
        return MathF.Sqrt((m.M11 * m.M11) + (m.M21 * m.M21) + (m.M31 * m.M31) + (m.M12 * m.M12) + (m.M22 * m.M22) + (m.M32 * m.M32));
    }

    private static float SampleSupport(Panopticon.Terrain.TerrainLogic terrainLogic, float x, float y, float referenceZ)
    {
        var height = terrainLogic.HeightMap.GetHeight(x, y);

        return terrainLogic.GetGeneratedBridgeSurfaceHeight(x, y, referenceZ) is { } deck ? MathF.Max(height, deck) : height;
    }

    private bool CalculatePhysicsTransform(out PhysicsTransformInfo info)
    {
        var locomotor = GameObject.AIUpdate?.CurrentLocomotor;

        var hasPhysicsTransform = false;
        info = new PhysicsTransformInfo();

        if (locomotor != null)
        {
            switch (locomotor.Appearance)
            {
                case LocomotorAppearance.FourWheels:
                    CalculatePhysicsTransformWheels(locomotor, ref info);
                    hasPhysicsTransform = true;
                    break;

                case LocomotorAppearance.Motorcycle:
                    CalculatePhysicsTransformMotorcycle(locomotor, ref info);
                    hasPhysicsTransform = true;
                    break;

                case LocomotorAppearance.Treads:
                    CalculatePhysicsTransformTreads(locomotor, ref info);
                    hasPhysicsTransform = true;
                    break;

                case LocomotorAppearance.Hover:
                case LocomotorAppearance.Wings:
                    CalculatePhysicsTransformHoverOrWings(locomotor, ref info);
                    hasPhysicsTransform = true;
                    break;

                case LocomotorAppearance.Thrust:
                    CalculatePhysicsTransformThrust(locomotor, ref info);
                    hasPhysicsTransform = true;
                    break;
            }
        }

        if (hasPhysicsTransform)
        {
            // Original comment:
            // HOTFIX: Ensure that we are not passing denormalized values back to caller
            // @todo remove hotfix
            if (info.TotalPitch > -1e-20f && info.TotalPitch < 1e-20f)
            {
                info.TotalPitch = 0.0f;
            }

            if (info.TotalRoll > -1e-20f && info.TotalRoll < 1e-20f)
            {
                info.TotalRoll = 0.0f;
            }

            if (info.TotalYaw > -1e-20f && info.TotalYaw < 1e-20f)
            {
                info.TotalYaw = 0.0f;
            }

            if (info.TotalZ > -1e-20f && info.TotalZ < 1e-20f)
            {
                info.TotalZ = 0.0f;
            }
        }

        return hasPhysicsTransform;
    }

    private void CalculatePhysicsTransformWheels(Locomotor locomotor, ref PhysicsTransformInfo info)
    {
        EnsureDrawableLocomotorInfo();

        var accelerationPitchLimit = locomotor.LocomotorTemplate.AccelerationPitchLimit;
        var decelerationPitchLimit = locomotor.LocomotorTemplate.DecelerationPitchLimit;
        var bounceAmount = locomotor.LocomotorTemplate.BounceAmount;
        var pitchStiffness = locomotor.LocomotorTemplate.PitchStiffness;
        var rollStiffness = locomotor.LocomotorTemplate.RollStiffness;
        var pitchDamping = locomotor.LocomotorTemplate.PitchDamping;
        var rollDamping = locomotor.LocomotorTemplate.RollDamping;
        var forwardAccelerationCoefficient = locomotor.LocomotorTemplate.ForwardAccelerationPitchFactor;
        var lateralAccelerationCoefficient = locomotor.LocomotorTemplate.LateralAccelerationRollFactor;
        var uniformAxialDamping = locomotor.LocomotorTemplate.UniformAxialDamping;
        var maxSuspensionExtension = locomotor.LocomotorTemplate.MaximumWheelExtension;
        var wheelAngle = locomotor.LocomotorTemplate.FrontWheelTurnAngle;
        var hasSuspension = locomotor.LocomotorTemplate.HasSuspension;

        // get object from logic
        var obj = GameObject;
        if (obj == null)
        {
            return;
        }

        var ai = obj.AIUpdate;
        if (ai == null)
        {
            return;
        }

        // get object physics state
        var physics = obj.Physics;
        if (physics == null)
        {
            return;
        }

        // get our position and direction vector
        var pos = Translation;
        var dir = UnitDirectionVector2D;
        var accel = physics.Acceleration;

        // compute perpendicular (2d)
        var perp = new Vector3(
            -dir.Y,
            dir.X,
            0.0f);

        // find pitch and roll of terrain under chassis
        var hheight = _gameEngine.Game.TerrainLogic.GetLayerHeight(pos.X, pos.Y, obj.Layer, out var normal);

        var dot = normal.X * dir.X + normal.Y * dir.Y;
        var groundPitch = dot * (MathF.PI / 2.0f);

        dot = normal.X * perp.X + normal.Y * perp.Y;
        var groundRoll = dot * (MathF.PI / 2.0f);

        var airborne = obj.IsSignificantlyAboveTerrain;

        if (airborne)
        {
            if (hasSuspension)
            {
                // Wheels extend when airborne.
                _locomotorInfo.WheelInfo.FramesAirborne = 0;
                _locomotorInfo.WheelInfo.FramesAirborneCounter++;
                if (pos.Z - hheight > -maxSuspensionExtension)
                {
                    _locomotorInfo.WheelInfo.RearLeftHeightOffset += (maxSuspensionExtension - _locomotorInfo.WheelInfo.RearLeftHeightOffset) / 2.0f;
                    _locomotorInfo.WheelInfo.RearRightHeightOffset += (maxSuspensionExtension - _locomotorInfo.WheelInfo.RearRightHeightOffset) / 2.0f;
                }
                else
                {
                    _locomotorInfo.WheelInfo.RearLeftHeightOffset += (0 - _locomotorInfo.WheelInfo.RearLeftHeightOffset) / 2.0f;
                    _locomotorInfo.WheelInfo.RearRightHeightOffset += (0 - _locomotorInfo.WheelInfo.RearRightHeightOffset) / 2.0f;
                }
            }

            // Calculate suspension info.
            var length2 = obj.Geometry.MajorRadius;
            var width2 = obj.Geometry.MinorRadius;
            var pitchHeight2 = length2 * MathF.Sin(_locomotorInfo.Pitch + _locomotorInfo.AccelerationPitch - groundPitch);
            var rollHeight2 = width2 * MathF.Sin(_locomotorInfo.Roll + _locomotorInfo.AccelerationRoll - groundRoll);
            info.TotalZ = MathF.Abs(pitchHeight2) / 4 + MathF.Abs(rollHeight2) / 4;
            return; // maintain the same orientation while we fly through the air.
        }

        // Bouncy.
        var curSpeed = physics.VelocityMagnitude;

        var maxSpeed = ai.CurrentLocomotorSpeed;
        if (!airborne && curSpeed > maxSpeed / 10)
        {
            var factor = curSpeed / maxSpeed;
            if (MathF.Abs(_locomotorInfo.PitchRate) < factor * bounceAmount / 4 && MathF.Abs(_locomotorInfo.RollRate) < factor * bounceAmount / 8)
            {
                // do the bouncy. 
                switch (_gameEngine.GameClient.Random.Next(0, 3))
                {
                    case 0:
                        _locomotorInfo.PitchRate -= bounceAmount * factor;
                        _locomotorInfo.RollRate -= bounceAmount * factor / 2;
                        break;
                    case 1:
                        _locomotorInfo.PitchRate += bounceAmount * factor;
                        _locomotorInfo.RollRate -= bounceAmount * factor / 2;
                        break;
                    case 2:
                        _locomotorInfo.PitchRate -= bounceAmount * factor;
                        _locomotorInfo.RollRate += bounceAmount * factor / 2;
                        break;
                    case 3:
                        _locomotorInfo.PitchRate += bounceAmount * factor;
                        _locomotorInfo.RollRate += bounceAmount * factor / 2;
                        break;
                }
            }
        }

        // process chassis suspension dynamics - damp back towards groundPitch

        // the ground can only push back if we're touching it
        if (!airborne)
        {
            _locomotorInfo.PitchRate += ((-pitchStiffness * (_locomotorInfo.Pitch - groundPitch)) + (-pitchDamping * _locomotorInfo.PitchRate));     // spring/damper
            if (_locomotorInfo.PitchRate > 0.0f)
                _locomotorInfo.PitchRate *= 0.5f;

            _locomotorInfo.RollRate += ((-rollStiffness * (_locomotorInfo.Roll - groundRoll)) + (-rollDamping * _locomotorInfo.RollRate));       // spring/damper
        }

        _locomotorInfo.Pitch += _locomotorInfo.PitchRate * uniformAxialDamping;
        _locomotorInfo.Roll += _locomotorInfo.RollRate * uniformAxialDamping;

        // process chassis acceleration dynamics - damp back towards zero

        _locomotorInfo.AccelerationPitchRate += ((-pitchStiffness * (_locomotorInfo.AccelerationPitch)) + (-pitchDamping * _locomotorInfo.AccelerationPitchRate));       // spring/damper
        _locomotorInfo.AccelerationPitch += _locomotorInfo.AccelerationPitchRate;

        _locomotorInfo.AccelerationRollRate += ((-rollStiffness * _locomotorInfo.AccelerationRoll) + (-rollDamping * _locomotorInfo.AccelerationRollRate));      // spring/damper
        _locomotorInfo.AccelerationRoll += _locomotorInfo.AccelerationRollRate;

        // compute total pitch and roll of tank
        info.TotalPitch = _locomotorInfo.Pitch + _locomotorInfo.AccelerationPitch;
        info.TotalRoll = _locomotorInfo.Roll + _locomotorInfo.AccelerationRoll;

        if (physics.IsMotive)
        {
            // cause the chassis to pitch & roll in reaction to acceleration/deceleration
            var forwardAccel = dir.X * accel.X + dir.Y * accel.Y;
            _locomotorInfo.AccelerationPitchRate += -(forwardAccelerationCoefficient * forwardAccel);

            var lateralAccel = -dir.Y * accel.X + dir.X * accel.Y;
            _locomotorInfo.AccelerationRollRate += -(lateralAccelerationCoefficient * lateralAccel);
        }

        // limit acceleration pitch and roll

        if (_locomotorInfo.AccelerationPitch > decelerationPitchLimit)
            _locomotorInfo.AccelerationPitch = decelerationPitchLimit;
        else if (_locomotorInfo.AccelerationPitch < -accelerationPitchLimit)
            _locomotorInfo.AccelerationPitch = -accelerationPitchLimit;

        if (_locomotorInfo.AccelerationRoll > decelerationPitchLimit)
            _locomotorInfo.AccelerationRoll = decelerationPitchLimit;
        else if (_locomotorInfo.AccelerationRoll < -accelerationPitchLimit)
            _locomotorInfo.AccelerationRoll = -accelerationPitchLimit;

        info.TotalZ = 0;

        // Calculate suspension info.
        var length = obj.Geometry.MajorRadius;
        var width = obj.Geometry.MinorRadius;
        var pitchHeight = length * MathF.Sin(info.TotalPitch - groundPitch);
        var rollHeight = width * MathF.Sin(info.TotalRoll - groundRoll);
        if (hasSuspension)
        {
            // calculate each wheel position
            _locomotorInfo.WheelInfo.FramesAirborne = _locomotorInfo.WheelInfo.FramesAirborneCounter;
            _locomotorInfo.WheelInfo.FramesAirborneCounter = 0;
            var newInfo = _locomotorInfo.WheelInfo;
            var rotation = physics.Turning;
            if (rotation == PhysicsTurningType.Negative)
            {
                newInfo.WheelAngle = -wheelAngle;
            }
            else if (rotation == PhysicsTurningType.Positive)
            {
                newInfo.WheelAngle = wheelAngle;
            }
            else
            {
                newInfo.WheelAngle = 0;
            }

            if (physics.GetForwardSpeed2D() < 0.0f)
            {
                // if we're moving backwards, the wheels rotate in the opposite direction.
                newInfo.WheelAngle = -newInfo.WheelAngle;
            }

            //
            ///@todo Steven/John ... please review this and make sure it makes sense (CBD)
            // we're going to add the angle to the current wheel rotation ... but we're going to 
            // divide that number to add small angles.  This allows for "smoother" wheel turning
            // transitions ... and when the AI has things move in a straight line, since it's
            // constantly telling the object to go left, go straight, go right, go straight,
            // etc, this smaller angle we'll be adding covers the constant wheel shifting 
            // left and right when moving in a relatively straight line
            //
            const float wheelSmoothness = 10.0f; // higher numbers add smaller angles, make it more "smooth"
            _locomotorInfo.WheelInfo.WheelAngle += (newInfo.WheelAngle - _locomotorInfo.WheelInfo.WheelAngle) / wheelSmoothness;

            const float springFactor = 0.9f;
            if (pitchHeight < 0)
            {
                // Front raising up.
                newInfo.FrontLeftHeightOffset = springFactor * (pitchHeight / 3 + pitchHeight / 2);
                newInfo.FrontRightHeightOffset = springFactor * (pitchHeight / 3 + pitchHeight / 2);
                newInfo.RearLeftHeightOffset = -pitchHeight / 2 + pitchHeight / 4;
                newInfo.RearRightHeightOffset = -pitchHeight / 2 + pitchHeight / 4;
            }
            else
            {   // Back raising up.
                newInfo.FrontLeftHeightOffset = (-pitchHeight / 4 + pitchHeight / 2);
                newInfo.FrontRightHeightOffset = (-pitchHeight / 4 + pitchHeight / 2);
                newInfo.RearLeftHeightOffset = springFactor * (-pitchHeight / 2 + -pitchHeight / 3);
                newInfo.RearRightHeightOffset = springFactor * (-pitchHeight / 2 + -pitchHeight / 3);
            }

            if (rollHeight > 0)
            {
                // Right raising up.
                newInfo.FrontRightHeightOffset += -springFactor * (rollHeight / 3 + rollHeight / 2);
                newInfo.RearRightHeightOffset += -springFactor * (rollHeight / 3 + rollHeight / 2);
                newInfo.RearLeftHeightOffset += rollHeight / 2 - rollHeight / 4;
                newInfo.FrontLeftHeightOffset += rollHeight / 2 - rollHeight / 4;
            }
            else
            {
                // Left raising up.
                newInfo.FrontRightHeightOffset += -rollHeight / 2 + rollHeight / 4;
                newInfo.RearRightHeightOffset += -rollHeight / 2 + rollHeight / 4;
                newInfo.RearLeftHeightOffset += springFactor * (rollHeight / 3 + rollHeight / 2);
                newInfo.FrontLeftHeightOffset += springFactor * (rollHeight / 3 + rollHeight / 2);
            }

            if (newInfo.FrontLeftHeightOffset < _locomotorInfo.WheelInfo.FrontLeftHeightOffset)
            {
                // If it's going down, dampen the movement a bit
                _locomotorInfo.WheelInfo.FrontLeftHeightOffset += (newInfo.FrontLeftHeightOffset - _locomotorInfo.WheelInfo.FrontLeftHeightOffset) / 2.0f;
            }
            else
            {
                _locomotorInfo.WheelInfo.FrontLeftHeightOffset = newInfo.FrontLeftHeightOffset;
            }

            if (newInfo.FrontRightHeightOffset < _locomotorInfo.WheelInfo.FrontRightHeightOffset)
            {
                // If it's going down, dampen the movement a bit
                _locomotorInfo.WheelInfo.FrontRightHeightOffset += (newInfo.FrontRightHeightOffset - _locomotorInfo.WheelInfo.FrontRightHeightOffset) / 2.0f;
            }
            else
            {
                _locomotorInfo.WheelInfo.FrontRightHeightOffset = newInfo.FrontRightHeightOffset;
            }

            if (newInfo.RearLeftHeightOffset < _locomotorInfo.WheelInfo.RearLeftHeightOffset)
            {
                // If it's going down, dampen the movement a bit
                _locomotorInfo.WheelInfo.RearLeftHeightOffset += (newInfo.RearLeftHeightOffset - _locomotorInfo.WheelInfo.RearLeftHeightOffset) / 2.0f;
            }
            else
            {
                _locomotorInfo.WheelInfo.RearLeftHeightOffset = newInfo.RearLeftHeightOffset;
            }

            if (newInfo.RearRightHeightOffset < _locomotorInfo.WheelInfo.RearRightHeightOffset)
            {
                // If it's going down, dampen the movement a bit
                _locomotorInfo.WheelInfo.RearRightHeightOffset += (newInfo.RearRightHeightOffset - _locomotorInfo.WheelInfo.RearRightHeightOffset) / 2.0f;
            }
            else
            {
                _locomotorInfo.WheelInfo.RearRightHeightOffset = newInfo.RearRightHeightOffset;
            }

            //_locomotorInfo.WheelInfo = newInfo;
            if (_locomotorInfo.WheelInfo.FrontLeftHeightOffset < maxSuspensionExtension)
            {
                _locomotorInfo.WheelInfo.FrontLeftHeightOffset = maxSuspensionExtension;
            }

            if (_locomotorInfo.WheelInfo.FrontRightHeightOffset < maxSuspensionExtension)
            {
                _locomotorInfo.WheelInfo.FrontRightHeightOffset = maxSuspensionExtension;
            }

            if (_locomotorInfo.WheelInfo.RearLeftHeightOffset < maxSuspensionExtension)
            {
                _locomotorInfo.WheelInfo.RearLeftHeightOffset = maxSuspensionExtension;
            }

            if (_locomotorInfo.WheelInfo.RearRightHeightOffset < maxSuspensionExtension)
            {
                _locomotorInfo.WheelInfo.RearRightHeightOffset = maxSuspensionExtension;
            }
        }

        // If we are > 22 degrees, need to raise height;
        var divisor = 4.0f;
        var pitch = MathF.Abs(info.TotalPitch - groundPitch);

        if (pitch > MathF.PI / 8)
        {
            divisor = ((4 * MathF.PI / 8) + (1 * (pitch - MathF.PI / 8))) / pitch;
        }

        info.TotalZ += MathF.Abs(pitchHeight) / divisor;
        info.TotalZ += MathF.Abs(rollHeight) / divisor;
    }

    private void CalculatePhysicsTransformMotorcycle(Locomotor locomotor, ref PhysicsTransformInfo info)
    {
        EnsureDrawableLocomotorInfo();

        var accelerationPitchLimit = locomotor.LocomotorTemplate.AccelerationPitchLimit;
        var decelerationPitchLimit = locomotor.LocomotorTemplate.DecelerationPitchLimit;
        var bounceAmount = locomotor.LocomotorTemplate.BounceAmount;
        var pitchStiffness = locomotor.LocomotorTemplate.PitchStiffness;
        var rollStiffness = locomotor.LocomotorTemplate.RollStiffness;
        var pitchDamping = locomotor.LocomotorTemplate.PitchDamping;
        var rollDamping = locomotor.LocomotorTemplate.RollDamping;
        var forwardAccelerationCoefficient = locomotor.LocomotorTemplate.ForwardAccelerationPitchFactor;
        var lateralAccelerationCoefficient = locomotor.LocomotorTemplate.LateralAccelerationRollFactor;
        var uniformAxialDamping = locomotor.LocomotorTemplate.UniformAxialDamping;
        var maxSuspensionExtension = locomotor.LocomotorTemplate.MaximumWheelExtension;
        var wheelAngle = locomotor.LocomotorTemplate.FrontWheelTurnAngle;
        var hasSuspension = locomotor.LocomotorTemplate.HasSuspension;

        // get object from logic
        var obj = GameObject;

        var ai = obj.AIUpdate;
        if (ai == null)
        {
            return;
        }

        // get object physics state
        var physics = obj.Physics;
        if (physics == null)
        {
            return;
        }

        // get our position and direction vector
        var pos = Translation;
        var dir = UnitDirectionVector2D;
        var accel = physics.Acceleration;

        // compute perpendicular (2d)
        var perp = new Vector3(
            -dir.Y,
            dir.X,
            0.0f);

        // find pitch and roll of terrain under chassis
        var hheight = _gameEngine.Game.TerrainLogic.GetLayerHeight(pos.X, pos.Y, obj.Layer, out var normal);

        var dot = normal.X * dir.X + normal.Y * dir.Y;
        var groundPitch = dot * (MathF.PI / 2.0f);

        dot = normal.X * perp.X + normal.Y * perp.Y;
        var groundRoll = dot * (MathF.PI / 2.0f);

        var airborne = obj.IsSignificantlyAboveTerrain;

        if (airborne)
        {
            if (hasSuspension)
            {
                // Wheels extend when airborne.
                _locomotorInfo.WheelInfo.FramesAirborne = 0;
                _locomotorInfo.WheelInfo.FramesAirborneCounter++;
                if (pos.Z - hheight > -maxSuspensionExtension)
                {
                    _locomotorInfo.WheelInfo.RearLeftHeightOffset += (maxSuspensionExtension - _locomotorInfo.WheelInfo.RearLeftHeightOffset) / 2.0f;
                    _locomotorInfo.WheelInfo.RearRightHeightOffset = _locomotorInfo.WheelInfo.RearLeftHeightOffset;
                }
                else
                {
                    _locomotorInfo.WheelInfo.RearLeftHeightOffset += (0 - _locomotorInfo.WheelInfo.RearLeftHeightOffset) / 2.0f;
                    _locomotorInfo.WheelInfo.RearRightHeightOffset = _locomotorInfo.WheelInfo.RearLeftHeightOffset;
                }
            }

            // Calculate suspension info.
            var length2 = obj.Geometry.MajorRadius;
            //Real width = obj->getGeometryInfo().getMinorRadius();
            var pitchHeight2 = length2 * MathF.Sin(_locomotorInfo.Pitch + _locomotorInfo.AccelerationPitch - groundPitch);
            //Real rollHeight = width*Sin(_locomotorInfo.Roll + _locomotorInfo.AccelerationRoll - groundRoll);
            info.TotalZ = MathF.Abs(pitchHeight2) / 4;// + MathF.Abs(rollHeight)/4;
            //return; // maintain the same orientation while we fly through the air.
        }

        // Bouncy.
        var curSpeed = physics.VelocityMagnitude;
        var maxSpeed = ai.CurrentLocomotorSpeed;
        if (!airborne && curSpeed > maxSpeed / 10)
        {
            var factor = curSpeed / maxSpeed;
            if (MathF.Abs(_locomotorInfo.PitchRate) < factor * bounceAmount / 4 && MathF.Abs(_locomotorInfo.RollRate) < factor * bounceAmount / 8)
            {
                // do the bouncy. 
                switch (_gameEngine.GameClient.Random.Next(0, 3))
                {
                    case 0:
                        _locomotorInfo.PitchRate -= bounceAmount * factor;
                        _locomotorInfo.RollRate -= bounceAmount * factor / 2;
                        break;
                    case 1:
                        _locomotorInfo.PitchRate += bounceAmount * factor;
                        _locomotorInfo.RollRate -= bounceAmount * factor / 2;
                        break;
                    case 2:
                        _locomotorInfo.PitchRate -= bounceAmount * factor;
                        _locomotorInfo.RollRate += bounceAmount * factor / 2;
                        break;
                    case 3:
                        _locomotorInfo.PitchRate += bounceAmount * factor;
                        _locomotorInfo.RollRate += bounceAmount * factor / 2;
                        break;
                }
            }
        }

        // process chassis suspension dynamics - damp back towards groundPitch

        // the ground can only push back if we're touching it
        if (!airborne)
        {
            _locomotorInfo.PitchRate += ((-pitchStiffness * (_locomotorInfo.Pitch - groundPitch)) + (-pitchDamping * _locomotorInfo.PitchRate));     // spring/damper
            _locomotorInfo.RollRate += ((-rollStiffness * (_locomotorInfo.Roll - groundRoll)) + (-rollDamping * _locomotorInfo.RollRate));       // spring/damper
        }
        else
        {
            //Autolevel
            _locomotorInfo.PitchRate += ((-pitchStiffness * _locomotorInfo.Pitch) + (-pitchDamping * _locomotorInfo.PitchRate));     // spring/damper
            _locomotorInfo.RollRate += ((-rollStiffness * _locomotorInfo.Roll) + (-rollDamping * _locomotorInfo.RollRate));      // spring/damper
        }

        _locomotorInfo.Pitch += _locomotorInfo.PitchRate * uniformAxialDamping;
        _locomotorInfo.Roll += _locomotorInfo.RollRate * uniformAxialDamping;

        // process chassis acceleration dynamics - damp back towards zero

        _locomotorInfo.AccelerationPitchRate += ((-pitchStiffness * (_locomotorInfo.AccelerationPitch)) + (-pitchDamping * _locomotorInfo.AccelerationPitchRate));       // spring/damper
        _locomotorInfo.AccelerationPitch += _locomotorInfo.AccelerationPitchRate;

        _locomotorInfo.AccelerationRollRate += ((-rollStiffness * _locomotorInfo.AccelerationRoll) + (-rollDamping * _locomotorInfo.AccelerationRollRate));      // spring/damper
        _locomotorInfo.AccelerationRoll += _locomotorInfo.AccelerationRollRate;

        // compute total pitch and roll of tank
        info.TotalPitch = _locomotorInfo.Pitch + _locomotorInfo.AccelerationPitch;

        // THis logic had recently been added to Drawable::applyPhysicsXform(), which was naughty, since it clamped the roll in every drawable in the game
        // Now only motorcycles enjoy this constraint
        var unclampedRoll = _locomotorInfo.Roll + _locomotorInfo.AccelerationRoll;
        // This looks like a bug, but it was in the original code. I don't think this comparison will ever be true?
        info.TotalRoll = (unclampedRoll > 0.5f && unclampedRoll < -0.5f ? unclampedRoll : 0.0f);

        if (physics.IsMotive)
        {
            // cause the chassis to pitch & roll in reaction to acceleration/deceleration
            var forwardAccel = dir.X * accel.X + dir.Y * accel.Y;
            _locomotorInfo.AccelerationPitchRate += -(forwardAccelerationCoefficient * forwardAccel);

            var lateralAccel = -dir.Y * accel.X + dir.X * accel.Y;
            _locomotorInfo.AccelerationRollRate += -(lateralAccelerationCoefficient * lateralAccel);
        }

        // limit acceleration pitch and roll

        if (_locomotorInfo.AccelerationPitch > decelerationPitchLimit)
            _locomotorInfo.AccelerationPitch = decelerationPitchLimit;
        else if (_locomotorInfo.AccelerationPitch < -accelerationPitchLimit)
            _locomotorInfo.AccelerationPitch = -accelerationPitchLimit;

        if (_locomotorInfo.AccelerationRoll > decelerationPitchLimit)
            _locomotorInfo.AccelerationRoll = decelerationPitchLimit;
        else if (_locomotorInfo.AccelerationRoll < -accelerationPitchLimit)
            _locomotorInfo.AccelerationRoll = -accelerationPitchLimit;

        info.TotalZ = 0;

        // Calculate suspension info.
        var length = obj.Geometry.MajorRadius;
        var width = obj.Geometry.MinorRadius;
        var pitchHeight = length * MathF.Sin(info.TotalPitch - groundPitch);
        var rollHeight = width * MathF.Sin(info.TotalRoll - groundRoll);
        if (hasSuspension)
        {
            // calculate each wheel position
            _locomotorInfo.WheelInfo.FramesAirborne = _locomotorInfo.WheelInfo.FramesAirborneCounter;
            _locomotorInfo.WheelInfo.FramesAirborneCounter = 0;
            var newInfo = _locomotorInfo.WheelInfo;
            PhysicsTurningType rotation = physics.Turning;
            if (rotation == PhysicsTurningType.Negative)
            {
                newInfo.WheelAngle = -wheelAngle;
            }
            else if (rotation == PhysicsTurningType.Positive)
            {
                newInfo.WheelAngle = wheelAngle;
            }
            else
            {
                newInfo.WheelAngle = 0;
            }

            if (physics.GetForwardSpeed2D() < 0.0f)
            {
                // if we're moving backwards, the wheels rotate in the opposite direction.
                newInfo.WheelAngle = -newInfo.WheelAngle;
            }

            //
            ///@todo Steven/John ... please review this and make sure it makes sense (CBD)
            // we're going to add the angle to the current wheel rotation ... but we're going to 
            // divide that number to add small angles.  This allows for "smoother" wheel turning
            // transitions ... and when the AI has things move in a straight line, since it's
            // constantly telling the object to go left, go straight, go right, go straight,
            // etc, this smaller angle we'll be adding covers the constant wheel shifting 
            // left and right when moving in a relatively straight line
            //
            const float wheelSmoothness = 10.0f; // higher numbers add smaller angles, make it more "smooth"
            _locomotorInfo.WheelInfo.WheelAngle += (newInfo.WheelAngle - _locomotorInfo.WheelInfo.WheelAngle) / wheelSmoothness;

            const float springFactor = 0.9f;
            if (pitchHeight < 0)
            {
                // Front raising up.
                newInfo.FrontLeftHeightOffset = springFactor * (pitchHeight / 3 + pitchHeight / 2);
                newInfo.RearLeftHeightOffset = -pitchHeight / 2 + pitchHeight / 4;
                newInfo.FrontRightHeightOffset = newInfo.FrontLeftHeightOffset;
                newInfo.RearRightHeightOffset = newInfo.RearLeftHeightOffset;
            }
            else
            {
                // Back raising up.
                newInfo.FrontLeftHeightOffset = (-pitchHeight / 4 + pitchHeight / 2);
                newInfo.RearLeftHeightOffset = springFactor * (-pitchHeight / 2 + -pitchHeight / 3);
                newInfo.FrontRightHeightOffset = newInfo.FrontLeftHeightOffset;
                newInfo.RearRightHeightOffset = newInfo.RearLeftHeightOffset;
            }

            if (newInfo.FrontLeftHeightOffset < _locomotorInfo.WheelInfo.FrontLeftHeightOffset)
            {
                // If it's going down, dampen the movement a bit
                _locomotorInfo.WheelInfo.FrontLeftHeightOffset += (newInfo.FrontLeftHeightOffset - _locomotorInfo.WheelInfo.FrontLeftHeightOffset) / 2.0f;
                _locomotorInfo.WheelInfo.FrontRightHeightOffset = _locomotorInfo.WheelInfo.FrontLeftHeightOffset;
            }
            else
            {
                _locomotorInfo.WheelInfo.FrontLeftHeightOffset = newInfo.FrontLeftHeightOffset;
                _locomotorInfo.WheelInfo.FrontRightHeightOffset = newInfo.FrontLeftHeightOffset;
            }

            if (newInfo.RearLeftHeightOffset < _locomotorInfo.WheelInfo.RearLeftHeightOffset)
            {
                // If it's going down, dampen the movement a bit
                _locomotorInfo.WheelInfo.RearLeftHeightOffset += (newInfo.RearLeftHeightOffset - _locomotorInfo.WheelInfo.RearLeftHeightOffset) / 2.0f;
                _locomotorInfo.WheelInfo.RearRightHeightOffset = _locomotorInfo.WheelInfo.RearLeftHeightOffset;
            }
            else
            {
                _locomotorInfo.WheelInfo.RearLeftHeightOffset = newInfo.RearLeftHeightOffset;
                _locomotorInfo.WheelInfo.RearRightHeightOffset = newInfo.RearLeftHeightOffset;
            }

            if (_locomotorInfo.WheelInfo.FrontLeftHeightOffset < maxSuspensionExtension)
            {
                _locomotorInfo.WheelInfo.FrontLeftHeightOffset = maxSuspensionExtension;
                _locomotorInfo.WheelInfo.FrontRightHeightOffset = maxSuspensionExtension;
            }

            if (_locomotorInfo.WheelInfo.RearLeftHeightOffset < maxSuspensionExtension)
            {
                _locomotorInfo.WheelInfo.RearLeftHeightOffset = maxSuspensionExtension;
                _locomotorInfo.WheelInfo.RearRightHeightOffset = maxSuspensionExtension;
            }
        }

        // If we are > 22 degrees, need to raise height;
        var divisor = 4.0f;
        var pitch = MathF.Abs(info.TotalPitch - groundPitch);

        if (pitch > MathF.PI / 8)
        {
            divisor = ((4 * MathF.PI / 8) + (1 * (pitch - MathF.PI / 8))) / pitch;
        }

        if (!airborne)
        {
            info.TotalZ += MathF.Abs(pitchHeight) / divisor;
            info.TotalZ += MathF.Abs(rollHeight) / divisor;
        }
    }

    private void CalculatePhysicsTransformTreads(Locomotor locomotor, ref PhysicsTransformInfo info)
    {
        EnsureDrawableLocomotorInfo();

        var overlapShrinkFactor = 0.8f;
        var flattenedObjectHeight = 0.5f;
        var leaveOverlapPitchKick = MathF.PI / 128;
        var overlapRoughVibrationFactor = 5.0f;
        var maxRoughVibration = 0.5f;
        var accelerationPitchLimit = locomotor.LocomotorTemplate.AccelerationPitchLimit;
        var decelerationPitchLimit = locomotor.LocomotorTemplate.DecelerationPitchLimit;
        var pitchStiffness = locomotor.LocomotorTemplate.PitchStiffness;
        var rollStiffness = locomotor.LocomotorTemplate.RollStiffness;
        var pitchDamping = locomotor.LocomotorTemplate.PitchDamping;
        var rollDamping = locomotor.LocomotorTemplate.RollDamping;
        var forwardAccelerationCoefficient = locomotor.LocomotorTemplate.ForwardAccelerationPitchFactor;
        var lateralAccelerationCoefficient = locomotor.LocomotorTemplate.LateralAccelerationRollFactor;
        var uniformAxialDamping = locomotor.LocomotorTemplate.UniformAxialDamping;

        // get object from logic
        var obj = GameObject;
        if (obj == null)
        {
            return;
        }

        var ai = obj.AIUpdate;
        if (ai == null)
        {
            return;
        }

        // get object physics state
        var physics = obj.Physics;
        if (physics == null)
        {
            return;
        }

        // get our position and direction vector
        var pos = Translation;
        var dir = UnitDirectionVector2D;
        var accel = physics.Acceleration;
        var vel = physics.Velocity;

        // compute perpendicular (2d)
        var perp = new Vector3(
            -dir.Y,
            dir.X,
            0.0f);

        // find pitch and roll of terrain under chassis
        /*	Real hheight = */
        _gameEngine.Game.TerrainLogic.GetLayerHeight(pos.X, pos.Y, obj.Layer, out var normal);

        // override surface normal if we are overlapping another object - crushing it
        var overlapZ = 0.0f;

        // get object we are currently overlapping, if any
        var overlapped = _gameEngine.GameLogic.GetObjectById(physics.CurrentOverlap);
        if (overlapped != null && overlapped.IsKindOf(ObjectKinds.Shrubbery))
        {
            overlapped = null; // We just smash through shrubbery.  jba.
        }

        if (overlapped != null)
        {
            var overPos = overlapped.Translation;
            var dx = overPos.X - pos.X;
            var dy = overPos.Y - pos.Y;
            var centerDistSqr = MathUtility.Square(dx) + MathUtility.Square(dy);

            // compute maximum distance between objects, if their edges just touched
            var ourSize = DrawableGeometryInfo.BoundingCircleRadius;
            var otherSize = overlapped.Geometry.BoundingCircleRadius;
            var maxCenterDist = otherSize + ourSize;

            // shrink the overlap distance a bit to avoid floating
            maxCenterDist *= overlapShrinkFactor;
            if (centerDistSqr < MathUtility.Square(maxCenterDist))
            {
                var centerDist = MathF.Sqrt(centerDistSqr);
                var amount = 1.0f - centerDist / maxCenterDist;
                if (amount < 0.0f)
                    amount = 0.0f;
                else if (amount > 1.0f)
                    amount = 1.0f;

                // rough vibrations proportional to speed when we drive over something
                var rough = (vel.X * vel.X + vel.Y * vel.Y) * overlapRoughVibrationFactor;
                if (rough > maxRoughVibration)
                    rough = maxRoughVibration;

                var height = overlapped.Geometry.MaxZ;

                // do not "go up" flattened crushed things
                var flat = false;
                if (overlapped.IsKindOf(ObjectKinds.LowOverlappable)
                    || overlapped.IsKindOf(ObjectKinds.Infantry)
                    || (overlapped.BodyModule.FrontCrushed && overlapped.BodyModule.BackCrushed))
                {
                    flat = true;
                    height = flattenedObjectHeight;
                }

                if (amount < flattenedObjectHeight && flat == false)
                {
                    overlapZ = height * 2.0f * amount;

                    // compute vector along "surface"
                    // not proportional to actual geometry to avoid overlay steep inclines, etc
                    var v = new Vector3(
                        dx / centerDist,
                        dy / centerDist,
                        0.2f); // 0.25

                    var up = new Vector3(
                        _gameEngine.GameClient.Random.NextSingle(-rough, rough),
                        _gameEngine.GameClient.Random.NextSingle(-rough, rough),
                        1.0f);
                    up = Vector3.Normalize(up);

                    // TODO: Check these arguments are the right way round.
                    var prp = Vector3.Cross(v, up);
                    normal = Vector3.Cross(prp, v);

                    // compute unit normal
                    normal = Vector3.Normalize(normal);
                }
                else
                {
                    // sitting on top of object
                    overlapZ = height;

                    normal = new Vector3(
                        _gameEngine.GameClient.Random.NextSingle(-rough, rough),
                        _gameEngine.GameClient.Random.NextSingle(-rough, rough),
                        1.0f);
                    normal = Vector3.Normalize(normal);
                }
            }
        }
        else // no overlap this frame
        {
            // if we had an overlap last frame, and we're now in the air, give a
            // kick to the pitch for effect
            if (physics.PreviousOverlap.IsValid && _locomotorInfo.OverlapZ > 0.0f)
            {
                _locomotorInfo.PitchRate += leaveOverlapPitchKick;
            }
        }

        var dot = normal.X * dir.X + normal.Y * dir.Y;
        var groundPitch = dot * (MathF.PI / 2.0f);

        dot = normal.X * perp.X + normal.Y * perp.Y;
        var groundRoll = dot * (MathF.PI / 2.0f);

        // process chassis suspension dynamics - damp back towards groundPitch

        // the ground can only push back if we're touching it
        if (overlapped != null || _locomotorInfo.OverlapZ <= 0.0f)
        {
            _locomotorInfo.PitchRate += ((-pitchStiffness * (_locomotorInfo.Pitch - groundPitch)) + (-pitchDamping * _locomotorInfo.PitchRate));     // spring/damper
            if (_locomotorInfo.PitchRate > 0.0f)
                _locomotorInfo.PitchRate *= 0.5f;

            _locomotorInfo.RollRate += ((-rollStiffness * (_locomotorInfo.Roll - groundRoll)) + (-rollDamping * _locomotorInfo.RollRate));       // spring/damper
        }

        _locomotorInfo.Pitch += _locomotorInfo.PitchRate * uniformAxialDamping;
        _locomotorInfo.Roll += _locomotorInfo.RollRate * uniformAxialDamping;

        // process chassis recoil dynamics - damp back towards zero

        _locomotorInfo.AccelerationPitchRate += ((-pitchStiffness * (_locomotorInfo.AccelerationPitch)) + (-pitchDamping * _locomotorInfo.AccelerationPitchRate));       // spring/damper
        _locomotorInfo.AccelerationPitch += _locomotorInfo.AccelerationPitchRate;

        _locomotorInfo.AccelerationRollRate += ((-rollStiffness * _locomotorInfo.AccelerationRoll) + (-rollDamping * _locomotorInfo.AccelerationRollRate));      // spring/damper
        _locomotorInfo.AccelerationRoll += _locomotorInfo.AccelerationRollRate;

        // compute total pitch and roll of tank
        info.TotalPitch = _locomotorInfo.Pitch + _locomotorInfo.AccelerationPitch;
        info.TotalRoll = _locomotorInfo.Roll + _locomotorInfo.AccelerationRoll;

        if (physics.IsMotive)
        {
            // cause the chassis to pitch & roll in reaction to acceleration/deceleration
            var forwardAccel = dir.X * accel.X + dir.Y * accel.Y;
            _locomotorInfo.AccelerationPitchRate += -(forwardAccelerationCoefficient * forwardAccel);

            var lateralAccel = -dir.Y * accel.X + dir.X * accel.Y;
            _locomotorInfo.AccelerationRollRate += -(lateralAccelerationCoefficient * lateralAccel);
        }

        // There's a section of #ifdef'd-out code in the original, for recoiling from being damaged.

        // limit recoil pitch and roll

        if (_locomotorInfo.AccelerationPitch > decelerationPitchLimit)
            _locomotorInfo.AccelerationPitch = decelerationPitchLimit;
        else if (_locomotorInfo.AccelerationPitch < -accelerationPitchLimit)
            _locomotorInfo.AccelerationPitch = -accelerationPitchLimit;

        if (_locomotorInfo.AccelerationRoll > decelerationPitchLimit)
            _locomotorInfo.AccelerationRoll = decelerationPitchLimit;
        else if (_locomotorInfo.AccelerationRoll < -accelerationPitchLimit)
            _locomotorInfo.AccelerationRoll = -accelerationPitchLimit;

        // adjust z
        if (overlapZ > _locomotorInfo.OverlapZ)
        {
            _locomotorInfo.OverlapZ = overlapZ;
            /// @todo Z needs to accelerate/decelerate, not be directly set (MSB)
            // _locomotorInfo.OverlapZ += 0.4f;
            _locomotorInfo.OverlapZVelocity = 0.0f;
        }

        var ztmp = _locomotorInfo.OverlapZ / 2.0f;

        // do fake Z physics
        if (_locomotorInfo.OverlapZ > 0.0f)
        {
            _locomotorInfo.OverlapZVelocity -= 0.2f;
            _locomotorInfo.OverlapZ += _locomotorInfo.OverlapZVelocity;
        }

        if (_locomotorInfo.OverlapZ <= 0.0f)
        {
            _locomotorInfo.OverlapZ = 0.0f;
            _locomotorInfo.OverlapZVelocity = 0.0f;
        }

        info.TotalZ = ztmp;
    }

    private void CalculatePhysicsTransformHoverOrWings(Locomotor locomotor, ref PhysicsTransformInfo info)
    {
        EnsureDrawableLocomotorInfo();

        var accelerationPitchLimit = locomotor.LocomotorTemplate.AccelerationPitchLimit;
        var decelerationPitchLimit = locomotor.LocomotorTemplate.DecelerationPitchLimit;
        var pitchStiffness = locomotor.LocomotorTemplate.PitchStiffness;
        var rollStiffness = locomotor.LocomotorTemplate.RollStiffness;
        var pitchDamping = locomotor.LocomotorTemplate.PitchDamping;
        var rollDamping = locomotor.LocomotorTemplate.RollDamping;
        var zVelocityPitchCoefficient = locomotor.LocomotorTemplate.PitchInDirectionOfZVelFactor;
        var forwardVelocityCoefficient = locomotor.LocomotorTemplate.ForwardVelocityPitchFactor;
        var lateralVelocityCoefficient = locomotor.LocomotorTemplate.LateralVelocityRollFactor;
        var forwardAccelerationCoefficient = locomotor.LocomotorTemplate.ForwardAccelerationPitchFactor;
        var lateralAccelerationCoefficient = locomotor.LocomotorTemplate.LateralAccelerationRollFactor;
        var uniformAxialDamping = locomotor.LocomotorTemplate.UniformAxialDamping;

        // get object from logic
        var physics = GameObject?.Physics;
        if (physics == null)
        {
            return;
        }

        var dir = UnitDirectionVector2D;
        var accel = physics.Acceleration;
        var vel = physics.Velocity;

        _locomotorInfo.PitchRate += ((-pitchStiffness * _locomotorInfo.Pitch) + (-pitchDamping * _locomotorInfo.PitchRate)); // Spring/damper
        _locomotorInfo.Pitch += _locomotorInfo.PitchRate * uniformAxialDamping;

        _locomotorInfo.RollRate += ((-rollStiffness * _locomotorInfo.Roll) + (-rollDamping * _locomotorInfo.RollRate)); // Spring/damper
        _locomotorInfo.Roll += _locomotorInfo.RollRate * uniformAxialDamping;

        // Process chassis acceleration dynamics - damp back towards zero.

        _locomotorInfo.AccelerationPitchRate += ((-pitchStiffness * (_locomotorInfo.AccelerationPitch)) + (-pitchDamping * _locomotorInfo.AccelerationPitchRate)); // Spring/damper
        _locomotorInfo.AccelerationPitch += _locomotorInfo.AccelerationPitchRate;

        _locomotorInfo.AccelerationRollRate += ((-rollStiffness * _locomotorInfo.AccelerationRoll) + (-rollDamping * _locomotorInfo.AccelerationRollRate)); // Spring/damper
        _locomotorInfo.AccelerationRoll += _locomotorInfo.AccelerationRollRate;

        // Compute total pitch and roll of tank.
        info.TotalPitch = _locomotorInfo.Pitch + _locomotorInfo.AccelerationPitch;
        info.TotalRoll = _locomotorInfo.Roll + _locomotorInfo.AccelerationRoll;

        if (physics.IsMotive)
        {
            if (zVelocityPitchCoefficient != 0.0f)
            {
                const float tinyDeltaZ = 0.001f;
                if (MathF.Abs(vel.Z) > tinyDeltaZ)
                {
                    var pitch = MathF.Atan2(vel.Z, MathF.Sqrt(MathUtility.Square(vel.X) + MathUtility.Square(vel.Y)));
                    _locomotorInfo.Pitch -= zVelocityPitchCoefficient * pitch;
                }
            }

            // Cause the chassis to pitch & roll in reaction to current speed.
            var forwardVel = dir.X * vel.X + dir.Y * vel.Y;
            _locomotorInfo.Pitch += -(forwardVelocityCoefficient * forwardVel);

            var lateralVel = -dir.Y * vel.X + dir.X * vel.Y;
            _locomotorInfo.Roll += -(lateralVelocityCoefficient * lateralVel);

            // Cause the chassis to pitch & roll in reaction to acceleration/deceleration.
            var forwardAccel = dir.X * accel.X + dir.Y * accel.Y;
            _locomotorInfo.AccelerationPitchRate += -(forwardAccelerationCoefficient * forwardAccel);

            var lateralAccel = -dir.Y * accel.X + dir.X * accel.Y;
            _locomotorInfo.AccelerationRollRate += -(lateralAccelerationCoefficient * lateralAccel);
        }

        // limit acceleration pitch and roll

        if (_locomotorInfo.AccelerationPitch > decelerationPitchLimit)
        {
            _locomotorInfo.AccelerationPitch = decelerationPitchLimit;
        }
        else if (_locomotorInfo.AccelerationPitch < -accelerationPitchLimit)
        {
            _locomotorInfo.AccelerationPitch = -accelerationPitchLimit;
        }

        if (_locomotorInfo.AccelerationRoll > decelerationPitchLimit)
        {
            _locomotorInfo.AccelerationRoll = decelerationPitchLimit;
        }
        else if (_locomotorInfo.AccelerationRoll < -accelerationPitchLimit)
        {
            _locomotorInfo.AccelerationRoll = -accelerationPitchLimit;
        }

        var rudderCorrectionDegree = locomotor.LocomotorTemplate.RudderCorrectionDegree;
        var rudderCorrectionRate = locomotor.LocomotorTemplate.RudderCorrectionRate;
        var elevatorCorrectionDegree = locomotor.LocomotorTemplate.ElevatorCorrectionDegree;
        var elevatorCorrectionRate = locomotor.LocomotorTemplate.ElevatorCorrectionRate;

        info.TotalYaw = rudderCorrectionDegree * MathF.Sin(_locomotorInfo.YawModulator += rudderCorrectionRate);
        info.TotalPitch += elevatorCorrectionDegree * MathF.Cos(_locomotorInfo.PitchModulator += elevatorCorrectionRate);

        info.TotalZ = 0.0f;
    }

    private void CalculatePhysicsTransformThrust(Locomotor locomotor, ref PhysicsTransformInfo info)
    {
        EnsureDrawableLocomotorInfo();

        // TODO(Port): These values should be scaled by deltaTime.
        var thrustRoll = locomotor.LocomotorTemplate.ThrustRoll;
        var wobbleRate = locomotor.LocomotorTemplate.ThrustWobbleRate;
        var maxWobble = locomotor.LocomotorTemplate.ThrustMaxWobble;
        var minWobble = locomotor.LocomotorTemplate.ThrustMinWobble;

        // Original comment:
        // this is a kind of quick thrust implementation cause we need scud missiles to wobble *now*,
        // we deal with just adjusting pitch, yaw, and roll just a little bit

        if (wobbleRate != 0)
        {
            // Wobble is either 0 or 1.
            // If it's 0, we're wobbling in one direction.
            // If it's 1, we're wobbling in the other direction.
            if (_locomotorInfo.Wobble >= 1.0f)
            {
                // Near centre, increase pitch and yaw faster, then when we get near max wobble,
                // slow down the rate of increase.
                if (_locomotorInfo.Pitch < maxWobble - wobbleRate * 2)
                {
                    _locomotorInfo.Pitch += wobbleRate;
                    _locomotorInfo.Yaw += wobbleRate;
                }
                else
                {
                    _locomotorInfo.Pitch += (wobbleRate / 2.0f);
                    _locomotorInfo.Yaw += (wobbleRate / 2.0f);
                }

                if (_locomotorInfo.Pitch >= maxWobble)
                {
                    _locomotorInfo.Wobble = -1.0f;
                }
            }
            else
            {
                if (_locomotorInfo.Pitch >= minWobble + wobbleRate * 2.0f)
                {
                    _locomotorInfo.Pitch -= wobbleRate;
                    _locomotorInfo.Yaw -= wobbleRate;
                }
                else
                {
                    _locomotorInfo.Pitch -= (wobbleRate / 2.0f);
                    _locomotorInfo.Yaw -= (wobbleRate / 2.0f);
                }

                if (_locomotorInfo.Pitch <= minWobble)
                {
                    _locomotorInfo.Wobble = 1.0f;
                }
            }

            info.TotalPitch = _locomotorInfo.Pitch;
            info.TotalYaw = _locomotorInfo.Yaw;
        }

        if (thrustRoll != 0)
        {
            _locomotorInfo.Roll += thrustRoll;
            info.TotalRoll = _locomotorInfo.Roll;
        }
    }

    [MemberNotNull(nameof(_locomotorInfo))]
    private void EnsureDrawableLocomotorInfo()
    {
        if (_locomotorInfo == null)
        {
            _locomotorInfo = new DrawableLocomotorInfo();
        }
    }

    public void HideDrawModule(string module)
    {
        if (!_hiddenDrawModules.Contains(module))
        {
            _hiddenDrawModules.Add(module);
        }
    }

    public void ShowDrawModule(string module)
    {
        _hiddenDrawModules.Remove(module);
    }

    public void HideSubObject(string subObject)
    {
        if (subObject == null) return;

        if (!_hiddenSubObjects.ContainsKey(subObject))
        {
            _hiddenSubObjects.Add(subObject, false);
        }

        _shownSubObjects.Remove(subObject);
    }

    public void HideSubObjectPermanently(string subObject)
    {
        if (subObject == null) return;

        if (!_hiddenSubObjects.ContainsKey(subObject))
        {
            _hiddenSubObjects.Add(subObject, true);
        }
        else
        {
            _hiddenSubObjects[subObject] = true;
        }

        _shownSubObjects.Remove(subObject);
    }

    public void ShowSubObject(string subObject)
    {
        if (subObject == null) return;

        if (!_shownSubObjects.ContainsKey(subObject))
        {
            _shownSubObjects.Add(subObject, false);
        }

        _hiddenSubObjects.Remove(subObject);
    }

    public void ShowSubObjectPermanently(string subObject)
    {
        if (subObject == null) return;

        if (!_shownSubObjects.ContainsKey(subObject))
        {
            _shownSubObjects.Add(subObject, true);
        }
        else
        {
            _shownSubObjects[subObject] = true;
        }

        _hiddenSubObjects.Remove(subObject);
    }

    public void SetAnimationDuration(LogicFrameSpan frames)
    {
        foreach (var drawModule in DrawModules)
        {
            drawModule.SetAnimationDuration(frames);
        }
    }

    public void SetSupplyBoxesRemaining(float boxPercentage)
    {
        foreach (var drawModule in DrawModules)
        {
            drawModule.SetSupplyBoxesRemaining(boxPercentage);
        }
    }

    public void SetTerrainDecal(ObjectDecalType decalType)
    {
        if (_terrainDecalType == decalType)
        {
            return;
        }

        _terrainDecalType = decalType;
        GameObject?.HordeUpdate?.InvalidateHordeEffects();

        foreach (var drawModule in DrawModules)
        {
            // Only the first draw module gets a decal to prevent stacking.
            // Should be okay as long as we keep the primary object in the
            // first module.
            drawModule.SetTerrainDecal(decalType);
            break;
        }
    }

    // C++: Drawable::clientOnly_getFirstRenderObjInfo
    // This doesn't return the position separately, because Transform already has that.
    public bool GetFirstRenderObjInfo(
        [MaybeNullWhen(false)] out float boundingSphereRadius,
        [MaybeNullWhen(false)] out Transform transform)
    {
        var drawModule = _drawModules.FirstOrDefault();

        if (drawModule == null || drawModule.BoundingSphere == null)
        {
            boundingSphereRadius = 0.0f;
            transform = null;
            return false;
        }

        boundingSphereRadius = drawModule.BoundingSphere.Value.Radius;
        // TODO: Is this correct? Generals seems to have a separate Transform field for each draw module,
        // not just the Drawable as a whole.
        transform = Transform;
        return true;
    }

    internal void Destroy()
    {
        foreach (var drawModule in DrawModules)
        {
            drawModule.Dispose();
        }
    }

    void IGameObjectClient.Destroy() => Destroy();

    uint IGameObjectClient.ClientObjectId
    {
        get => ID;
        set => ID = value;
    }

    bool IGameObjectClient.TryGetModelSpaceBounds(out AxisAlignedBoundingBox bounds) => TryGetModelSpaceBounds(out bounds);

    bool IGameObjectClient.TryGetModelSpacePartBounds(out IReadOnlyList<AxisAlignedBoundingBox> partBounds) =>
        TryGetModelSpacePartBounds(out partBounds);

    public void StopSway()
    {
        FindClientUpdateModule<SwayClientUpdate>()?.StopSway();
    }

    public void SetDebrisModel(string modelName)
    {
        foreach (var drawModule in DrawModules)
        {
            if (drawModule is W3dDebrisDraw debrisDraw)
            {
                debrisDraw.SetModelName(modelName);
                break;
            }
        }
    }

    public bool TryGetBoneTransform(string boneName, [MaybeNullWhen(false)] out Transform boneTransform)
    {
        var (_, bone) = FindBone(boneName);
        boneTransform = bone?.Transform;
        return bone != null;
    }

    public bool TryGetBonePose(string boneName, out Matrix4x4 pose)
    {
        var (modelInstance, bone) = FindBone(boneName);
        if (modelInstance == null || bone == null)
        {
            pose = default;
            return false;
        }

        pose = modelInstance.RelativeBoneTransforms[bone.Index];
        return true;
    }

    public void DrawInspector()
    {
        foreach (var drawModule in _drawModules)
        {
            if (ImGui.CollapsingHeader($"{drawModule.GetType().Name} {drawModule.Tag}", ImGuiTreeNodeFlags.DefaultOpen))
            {
                drawModule.DrawInspector();
            }
        }
    }

    public void Persist(StatePersister reader)
    {
        var version = reader.PersistVersion(7);

        var id = ID;
        reader.PersistUInt32(ref id);
        if (reader.Mode == StatePersistMode.Read)
        {
            ID = id;
        }

        var modelConditionFlags = ModelConditionFlags.Clone();
        reader.PersistBitArray(ref modelConditionFlags);
        if (reader.Mode == StatePersistMode.Read)
        {
            CopyModelConditionFlags(modelConditionFlags);
        }

        reader.PersistMatrix4x3(ref _transformMatrix);

        var hasSelectionFlashHelper = _selectionFlashHelper != null;
        reader.PersistBoolean(ref hasSelectionFlashHelper);
        if (hasSelectionFlashHelper)
        {
            _selectionFlashHelper ??= new ColorFlashHelper();
            reader.PersistObject(_selectionFlashHelper);
        }

        var hasScriptedFlashHelper = _scriptedFlashHelper != null;
        reader.PersistBoolean(ref hasScriptedFlashHelper);
        if (hasScriptedFlashHelper)
        {
            _scriptedFlashHelper ??= new ColorFlashHelper();
            reader.PersistObject(_scriptedFlashHelper);
        }

        var decalType = _terrainDecalType;
        reader.PersistEnum(ref decalType);
        if (reader.SageGame == SageGame.CncGenerals && (int)decalType == 6)
        {
            // The existing enum value for "None" was changed between Generals and ZH.
            // In Generals, "None" == 6.
            decalType = ObjectDecalType.None;
        }

        if (reader.Mode == StatePersistMode.Read)
        {
            SetTerrainDecal(decalType);
        }

        reader.PersistSingle(ref _explicitOpacity);
        reader.PersistSingle(ref _stealthOpacity);
        reader.PersistSingle(ref _effectiveStealthOpacity);
        reader.PersistSingle(ref _decalOpacityFadeTarget);
        reader.PersistSingle(ref _decalOpacityFadeRate);
        reader.PersistSingle(ref _decalOpacity);

        var objectId = GameObjectID;
        reader.PersistObjectId(ref objectId);
        if (objectId != GameObjectID)
        {
            throw new InvalidStateException();
        }

        reader.PersistEnumFlags(ref _status);
        reader.PersistEnumFlags(ref _tintStatus);
        reader.PersistEnumFlags(ref _previousTintStatus);
        reader.PersistEnum(ref _fadeMode);
        reader.PersistUInt32(ref _timeElapsedFade);
        reader.PersistUInt32(ref _timeToFade);

        var hasLocomotorInfo = _locomotorInfo != null;
        reader.PersistBoolean(ref hasLocomotorInfo);
        if (hasLocomotorInfo)
        {
            if (reader.Mode == StatePersistMode.Read && _locomotorInfo == null)
            {
                _locomotorInfo = new DrawableLocomotorInfo();
            }

            reader.PersistObject(_locomotorInfo);
        }

        PersistModules(reader);

        reader.PersistEnum(ref _stealthLook);

        reader.PersistUInt32(ref _flashCount);
        reader.PersistColorRgba(ref _flashColor);

        reader.PersistBoolean(ref _hidden);
        reader.PersistBoolean(ref _hiddenByStealth);

        reader.PersistSingle(ref _secondMaterialPassOpacity);

        reader.PersistBoolean(ref _instanceMatrixIsIdentity);
        reader.PersistMatrix4x3(ref _instanceMatrix, false);
        reader.PersistSingle(ref _instanceScale);

        reader.PersistObjectId(ref _drawableInfo.ShroudStatusObjectId);

        reader.PersistUInt32(ref _expirationDate);

        var animation2DCount = (byte)_animations.Count;
        reader.PersistByte(ref animation2DCount);

        reader.BeginArray("Animations");

        if (reader.Mode == StatePersistMode.Read)
        {
            _animations = [];
        }

        for (var i = 0; i < animation2DCount; i++)
        {
            reader.BeginObject();
            var animation = reader.Mode == StatePersistMode.Read ? null : _animations[i];
            var animation2DName = animation?.Template.Name;
            reader.PersistAsciiString(ref animation2DName);

            var keepTillFrame = 0;
            reader.PersistInt32(ref keepTillFrame);

            var animation2DName2 = animation2DName;
            reader.PersistAsciiString(ref animation2DName2);
            if (animation2DName2 != animation2DName)
            {
                throw new InvalidStateException();
            }

            if (reader.Mode == StatePersistMode.Read)
            {
                var animationTemplate = reader.AssetStore.Animations.GetByName(animation2DName);
                animation = new Animation(animationTemplate, _gameEngine.LogicFramesPerSecond);
                _animations.Add(animation);
            }

            reader.PersistObject(animation);

            reader.EndObject();
        }

        reader.EndArray();

        reader.PersistBoolean(ref _ambientSoundEnabled);

        if (version >= 6)
        {
            reader.PersistBoolean(ref _ambientSoundEnabledFromScript);
        }

        if (version >= 7)
        {
            var customized = false;
            reader.PersistBoolean(ref customized);

            if (customized)
            {
                // TODO(Port): Implement this.
                throw new NotImplementedException();
            }
        }
    }

    private void PersistModules(StatePersister reader)
    {
        reader.BeginObject("ModuleGroups");

        reader.PersistVersion(1);

        ushort numModuleGroups = 2;
        reader.PersistUInt16(ref numModuleGroups);

        if (numModuleGroups != 2)
        {
            throw new InvalidStateException();
        }

        PersistModuleGroup(reader, "DrawModules", DrawModules);
        PersistModuleGroup(reader, "ClientUpdateModules", new ReadOnlySpan<ClientUpdateModule>(_clientUpdateModules));

        reader.EndObject();
    }

    private void PersistModuleGroup<T>(StatePersister reader, string groupName, ReadOnlySpan<T> modules)
        where T : ModuleBase
    {
        reader.BeginObject(groupName);

        var numModules = (ushort)modules.Length;
        reader.PersistUInt16(ref numModules);

        reader.BeginArray("Modules");
        for (var moduleIndex = 0; moduleIndex < numModules; moduleIndex++)
        {
            reader.BeginObject();

            ModuleBase module;
            if (reader.Mode == StatePersistMode.Read)
            {
                var moduleTag = "";
                reader.PersistAsciiString(ref moduleTag);
                module = GetModuleByTag(moduleTag);
            }
            else
            {
                module = modules[moduleIndex];
                var moduleTag = module.Tag;
                reader.PersistAsciiString(ref moduleTag);
            }

            reader.BeginSegment($"{module.GetType().Name} module in game object {Definition.Name}");

            reader.PersistObject(module);

            reader.EndSegment();

            reader.EndObject();
        }

        reader.EndArray();

        reader.EndObject();
    }

    [Flags]
    private enum DrawableStatus
    {
        /// <summary>
        /// No status.
        /// </summary>
        None = 0,

        /// <summary>
        /// Drawable can reflect.
        /// </summary>
        DrawsInMirror = 0x1,

        /// <summary>
        /// Use SetShadowsEnabled access method.
        /// </summary>
        Shadows = 0x2,

        /// <summary>
        /// Drawable tint color is "locked" and won't fade to normal.
        /// </summary>
        TintColorLocked = 0x4,

        /// <summary>
        /// Do _not_ auto-create particle systems based on model condition.
        /// </summary>
        NoStateParticles = 0x8,

        /// <summary>
        /// Do _not_ save this drawable (UI fluff only).
        /// Ignored (error, actually) if attached to an object.
        /// </summary>
        NoSave = 0x10,
    }

    [Flags]
    private enum TintStatus
    {
        None = 0,

        /// <summary>
        /// Drawable tint color is deathly dark grey.
        /// </summary>
        Disabled = 0x1,

        /// <summary>
        /// Drawable tint color is sickly green.
        /// </summary>
        Irradiated = 0x2,

        /// <summary>
        /// Drawable tint color is open-sore red.
        /// </summary>
        Poisoned = 0x4,

        /// <summary>
        /// When gaining subdual damage, we tint SUBDUAL_DAMAGE_COLOR.
        /// </summary>
        GainingSubdualDamage = 0x8,

        /// <summary>
        /// When frenzied, we tint FRENZY_COLOR.
        /// </summary>
        Frenzy = 0x10,
    }

    private enum FadingMode
    {
        None = 0,
        In = 1,
        Out = 2,
    }

    private class DrawableLocomotorInfo : IPersistableObject
    {
        /// <summary>
        /// Pitch of the entire drawable.
        /// </summary>
        public float Pitch = 0.0f;

        /// <summary>
        /// Rate of change of pitch.
        /// </summary>
        public float PitchRate = 0.0f;

        /// <summary>
        /// Roll of the entire drawable.
        /// </summary>
        public float Roll = 0.0f;

        /// <summary>
        /// Rate of change of roll.
        /// </summary>
        public float RollRate = 0.0f;

        /// <summary>
        /// Yaw for the entire drawable.
        /// </summary>
        public float Yaw = 0.0f;

        /// <summary>
        /// Pitch of the drawable due to impact/acceleration.
        /// </summary>
        public float AccelerationPitch = 0.0f;

        /// <summary>
        /// Rate of change of pitch.
        /// </summary>
        public float AccelerationPitchRate = 0.0f;

        /// <summary>
        /// Roll of the entire drawable.
        /// </summary>
        public float AccelerationRoll = 0.0f;

        /// <summary>
        /// Rate of change of roll.
        /// </summary>
        public float AccelerationRollRate = 0.0f;

        /// <summary>
        /// Fake Z velocity.
        /// </summary>
        public float OverlapZVelocity = 0.0f;

        /// <summary>
        /// Current height (additional).
        /// </summary>
        public float OverlapZ = 0.0f;

        /// <summary>
        /// For wobbling.
        /// </summary>
        public float Wobble = 1.0f;

        /// <summary>
        /// For the swimmy soft hover of a helicopter.
        /// </summary>
        public float YawModulator = 0.0f;

        /// <summary>
        /// For the swimmy soft hover of a helicopter.
        /// </summary>
        public float PitchModulator = 0.0f;

        /// <summary>
        /// Wheel offset and angle info for a wheeled type locomotor.
        /// </summary>
        public readonly WheelInfo WheelInfo = new();

        public void Persist(StatePersister persister)
        {
            persister.PersistSingle(ref Pitch);
            persister.PersistSingle(ref PitchRate);
            persister.PersistSingle(ref Roll);
            persister.PersistSingle(ref RollRate);
            persister.PersistSingle(ref Yaw);
            persister.PersistSingle(ref AccelerationPitch);
            persister.PersistSingle(ref AccelerationPitchRate);
            persister.PersistSingle(ref AccelerationRoll);
            persister.PersistSingle(ref AccelerationRollRate);
            persister.PersistSingle(ref OverlapZVelocity);
            persister.PersistSingle(ref OverlapZ);
            persister.PersistSingle(ref Wobble);

            persister.PersistObject(WheelInfo);
        }
    }

    private class WheelInfo : IPersistableObject
    {
        // Height offsets for tires due to suspension sway.
        public float FrontLeftHeightOffset = 0.0f;
        public float FrontRightHeightOffset = 0.0f;
        public float RearLeftHeightOffset = 0.0f;
        public float RearRightHeightOffset = 0.0f;

        /// <summary>
        /// Wheel angle. 0 = straight, > 0 = left, < 0 = right.
        /// </summary>
        public float WheelAngle = 0.0f;

        public int FramesAirborneCounter = 0;

        /// <summary>
        /// How many frames it was in the ir.
        /// </summary>
        public int FramesAirborne;

        public void Persist(StatePersister persister)
        {
            persister.PersistSingle(ref FrontLeftHeightOffset);
            persister.PersistSingle(ref FrontRightHeightOffset);
            persister.PersistSingle(ref RearLeftHeightOffset);
            persister.PersistSingle(ref RearRightHeightOffset);
            persister.PersistSingle(ref WheelAngle);
            persister.PersistInt32(ref FramesAirborneCounter);
            persister.PersistInt32(ref FramesAirborne);
        }
    }

    private struct PhysicsTransformInfo
    {
        public float TotalPitch;
        public float TotalRoll;
        public float TotalYaw;
        public float TotalZ;
    }
}

public enum StealthLookType
{
    /// <summary>
    /// Unit is not stealthed at all.
    /// </summary>
    None = 0,

    /// <summary>
    /// Unit is stealthed-but-visible due to friendly status.
    /// </summary>
    VisibleFriendly = 1,

    /// <summary>
    /// We can have units that are disguised (instead of invisible).
    /// </summary>
    DisguisedEnemy = 2,

    /// <summary>
    /// Unit is stealthed and invisible, but a second material pass
    /// is added to reveal the invisible unit as with heat vision.
    /// </summary>
    VisibleDetected = 3,

    /// <summary>
    /// Unit is stealthed-but-visible due to being detected,
    /// and rendered in heatvision effect second material pass.
    /// </summary>
    VisibleFriendlyDetected = 4,

    /// <summary>
    /// Unit is stealthed-and-invisible.
    /// </summary>
    Invisible = 5,
}

/// <summary>
/// Simple structure used to bind W3D render objects to our own Drawables.
/// </summary>
public class DrawableInfo
{
    [Flags]
    public enum ExtraRenderFlags
    {
        None = 0,
        IsOccluded = 0x1,
        PotentialOccluder = 0x2,
        PotentialOccludee = 0x4,
        IsTranslucent = 0x8,
        IsNonOccluderOrOccludee = 0x10,

        // TODO(Port):
        // Original has this enum value, but we'll instead do it with an extension method.
        //DelayedRender = IsTranslucent | PotentialOccludee,
    }

    /// <summary>
    /// Since we sometimes have drawables without objects, this points to a
    /// parent object from which we pull shroud status.
    /// </summary>
    public ObjectId ShroudStatusObjectId;

    /// <summary>
    /// Pointer back to drawable containing this <see cref="DrawableInfo"/>.
    /// </summary>
    public Drawable? Drawable;

    /// <summary>
    /// Pointer to ghost object for this drawable used for fogged versions.
    /// </summary>
    public GhostObject? GhostObject;

    /// <summary>
    /// Extra render settings flags that are tied to render objects with drawables.
    /// </summary>
    public ExtraRenderFlags Flags;
}

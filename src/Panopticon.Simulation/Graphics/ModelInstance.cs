using System;
using System.Collections.Generic;
using System.Numerics;
using ImGuiNET;
using Panopticon.Content.Loaders;
using Panopticon.Graphics.Animation;
using Panopticon.Graphics.Cameras;
using Panopticon.Graphics.Rendering;
using Panopticon.Graphics.Shaders;
using Panopticon.Logic.Object;
using Panopticon.Mathematics;
using Panopticon.Utilities;
using Veldrid;

namespace Panopticon.Graphics;

public sealed class ModelInstance : DisposableBase
{
    private readonly GraphicsDevice _graphicsDevice;
    internal bool IsDisposedForReuseTests => IsDisposed;

    internal readonly ModelMeshInstance[] MeshInstances;

    /// <summary>
    /// Bone transforms relative to root bone.
    /// </summary>
    internal readonly Matrix4x4[] RelativeBoneTransforms;

    /// <summary>
    /// Bone transforms in world space.
    /// </summary>
    internal readonly Matrix4x4[] AbsoluteBoneTransforms;

    private Matrix4x4 _worldMatrix;

    /// <summary>
    /// Calculated bone visibilities. Child bones will be hidden
    /// if their parent bones are hidden.
    /// </summary>
    internal readonly bool[] BoneVisibilities;

    /// <summary>
    /// Calculated bone visibilities for the current frame. Child bones will be hidden
    /// if their parent bones are hidden.
    /// </summary>
    internal readonly bool[] BoneFrameVisibilities;

    private readonly Matrix4x4[] _skinningBones;

    private int _poseVersion;

    private readonly DeviceBuffer _skinningBuffer;

    public readonly Model Model;

    public readonly ModelBoneInstance[] ModelBoneInstances;

    public readonly List<AnimationInstance> AnimationInstances;

    public readonly DeviceBuffer SkinningBuffer;

    // TODO: Use this.
    public ColorRgba HouseColor;

    public readonly bool[] UnknownBools;

    /// <summary>
    /// Mesh instances paired with their sub-object names, for callers that address meshes by
    /// name (e.g. W3dTankDraw's tread meshes). Entries without a renderable mesh are skipped.
    /// </summary>
    internal IEnumerable<(string Name, ModelMeshInstance Instance)> NamedMeshInstances
    {
        get
        {
            for (var i = 0; i < Model.SubObjects.Length; i++)
            {
                if (MeshInstances[i] != null)
                {
                    yield return (Model.SubObjects[i].Name, MeshInstances[i]);
                }
            }
        }
    }

    internal readonly ConstantBuffer<MeshShaderResources.RenderItemConstantsPS> RenderItemConstantsBufferPS;

    /// <summary>Animated sub-object visibility and material-slot state, written by animation instances.</summary>
    internal readonly ModelPropertyAnimationState PropertyState;

    internal ModelInstance(Model model, AssetLoadContext loadContext)
    {
        Model = model;

        _graphicsDevice = loadContext.GraphicsDevice;

        ModelBoneInstances = new ModelBoneInstance[model.BoneHierarchy.Bones.Length];
        for (var i = 0; i < model.BoneHierarchy.Bones.Length; i++)
        {
            ModelBoneInstances[i] = new ModelBoneInstance(model.BoneHierarchy.Bones[i]);
        }

        RelativeBoneTransforms = new Matrix4x4[model.BoneHierarchy.Bones.Length];
        AbsoluteBoneTransforms = new Matrix4x4[model.BoneHierarchy.Bones.Length];

        // Seed the bind pose so bone transforms are valid before the first render (logic-side
        // queries like weapon launch bones read AbsoluteBoneTransforms, and headless runs
        // never render). Bones are ordered parents-before-children, matching Update().
        for (var i = 0; i < model.BoneHierarchy.Bones.Length; i++)
        {
            var bone = model.BoneHierarchy.Bones[i];
            var parentTransform = bone.Parent != null
                ? RelativeBoneTransforms[bone.Parent.Index]
                : Matrix4x4.Identity;
            RelativeBoneTransforms[i] = ModelBoneInstances[i].Matrix * parentTransform;
            AbsoluteBoneTransforms[i] = RelativeBoneTransforms[i];
        }

        BoneVisibilities = new bool[model.BoneHierarchy.Bones.Length];
        BoneFrameVisibilities = new bool[model.BoneHierarchy.Bones.Length];

        for (var i = 0; i < model.BoneHierarchy.Bones.Length; i++)
        {
            BoneVisibilities[i] = true;
            BoneFrameVisibilities[i] = true;
        }

        if (model.HasSkinnedMeshes)
        {
            _skinningBuffer = SkinningBuffer = AddDisposable(_graphicsDevice.ResourceFactory.CreateBuffer(
                new BufferDescription(
                    (uint)(64 * model.BoneHierarchy.Bones.Length),
                    BufferUsage.StructuredBufferReadOnly | BufferUsage.Dynamic,
                    64,
                    true)));

            _skinningBones = new Matrix4x4[model.BoneHierarchy.Bones.Length];
        }
        else
        {
            SkinningBuffer = loadContext.StandardGraphicsResources.GetNullStructuredBuffer(64);
        }

        AnimationInstances = new List<AnimationInstance>();

        RenderItemConstantsBufferPS = AddDisposable(new ConstantBuffer<MeshShaderResources.RenderItemConstantsPS>(_graphicsDevice, "RenderItemConstantsPS"));

        RenderItemConstantsBufferPS.Value = new MeshShaderResources.RenderItemConstantsPS
        {
            HouseColor = Vector3.One,
            Opacity = 1.0f,
            TintColor = Vector3.One
        };
        RenderItemConstantsBufferPS.Update(_graphicsDevice);

        MeshInstances = new ModelMeshInstance[model.SubObjects.Length];

        PropertyState = new ModelPropertyAnimationState(model);

        for (var i = 0; i < model.SubObjects.Length; i++)
        {
            var renderObject = model.SubObjects[i].RenderObject;

            if (!(renderObject is ModelMesh mesh))
            {
                continue;
            }

            MeshInstances[i] = AddDisposable(
                new ModelMeshInstance(
                    mesh,
                    this,
                    loadContext,
                    i));
        }

        UnknownBools = new bool[model.SubObjects.Length];
    }

    internal void ResetForReuse()
    {
        AnimationInstances.Clear();
        PropertyState.Reset();
        Array.Clear(UnknownBools);
        Array.Fill(BoneVisibilities, true);
        Array.Fill(BoneFrameVisibilities, true);
        foreach (var bone in ModelBoneInstances)
        {
            bone.ResetForReuse();
        }

        HouseColor = default;
        RenderItemConstantsBufferPS.Value = new MeshShaderResources.RenderItemConstantsPS
        {
            HouseColor = Vector3.One,
            Opacity = 1f,
            TintColor = Vector3.One
        };
        RenderItemConstantsBufferPS.Update(_graphicsDevice);
        _worldMatrix = Matrix4x4.Identity;
        for (var i = 0; i < Model.BoneHierarchy.Bones.Length; i++)
        {
            var bone = Model.BoneHierarchy.Bones[i];
            var parent = bone.Parent != null ? RelativeBoneTransforms[bone.Parent.Index] : Matrix4x4.Identity;
            RelativeBoneTransforms[i] = ModelBoneInstances[i].Matrix * parent;
            AbsoluteBoneTransforms[i] = RelativeBoneTransforms[i];
            ModelBoneInstances[i].ResetDirty();
        }

        foreach (var mesh in MeshInstances)
        {
            if (mesh != null)
            {
                mesh.ResetForReuse();
            }
        }
    }

    /// <summary>
    /// Creates a playing-capable animation instance by binding the animation against this
    /// instance's model. Bone channels resolve against the hierarchy; sub-object and
    /// material-slot channels resolve against the model's sub-objects, so every target is
    /// validated here, before playback.
    /// </summary>
    public AnimationInstance CreateAnimationInstance(
        ModelAnimation animation,
        AnimationMode mode,
        AnimationFlags flags,
        GameObject gameObject,
        IRandom random)
    {
        var bound = animation.Bind(Model);

        return new AnimationInstance(ModelBoneInstances, bound, mode, flags, gameObject, random, PropertyState, MeshInstances);
    }

    public void Update(in TimeInterval gameTime)
    {
        // TODO: Don't update animations if model isn't visible.

        // Update animations.
        foreach (var animationInstance in AnimationInstances)
        {
            animationInstance.Update(gameTime);
        }

        // Check if any model bone transform has changed.
        var isAnyModelBoneInstanceDirty = false;
        foreach (var modelBoneInstance in ModelBoneInstances)
        {
            if (modelBoneInstance.IsDirty)
            {
                isAnyModelBoneInstanceDirty = true;
                break;
            }
        }

        if (isAnyModelBoneInstanceDirty)
        {
            // Calculate (animated) bone transforms relative to root bone.
            for (var i = 0; i < Model.BoneHierarchy.Bones.Length; i++)
            {
                var bone = Model.BoneHierarchy.Bones[i];

                var parentTransform = bone.Parent != null
                    ? RelativeBoneTransforms[bone.Parent.Index]
                    : Matrix4x4.Identity;

                RelativeBoneTransforms[i] = ModelBoneInstances[i].Matrix * parentTransform;
            }
        }

        // Refresh per-frame bone visibility unconditionally. Render visibility is
        // driven by BoneVisibilities[] (e.g. muzzle-flash toggling in W3dModelDraw)
        // and ModelBoneInstance.Visible, neither of which dirties a bone transform.
        // Gating this on isAnyModelBoneInstanceDirty left stale visibility in effect:
        // a muzzle flash revealed while firing stayed rendered after firing stopped
        // whenever no bone transform changed that frame.
        for (var i = 0; i < Model.BoneHierarchy.Bones.Length; i++)
        {
            var bone = Model.BoneHierarchy.Bones[i];

            var parentVisible = bone.Parent == null || (BoneVisibilities[bone.Parent.Index] && BoneFrameVisibilities[bone.Parent.Index]);

            BoneFrameVisibilities[i] = BoneVisibilities[i] && parentVisible && ModelBoneInstances[i].Visible;
        }

        foreach (var modelBoneInstance in ModelBoneInstances)
        {
            modelBoneInstance.ResetDirty();
        }

        if (!Model.HasSkinnedMeshes)
        {
            return;
        }

        var poseChanged = _poseVersion == 0;
        for (var i = 0; i < Model.BoneHierarchy.Bones.Length; i++)
        {
            var skinning = ComputeSkinningMatrix(Model.BoneHierarchy.Bones[i], RelativeBoneTransforms[i]);
            if (skinning != _skinningBones[i])
            {
                poseChanged = true;
            }

            _skinningBones[i] = skinning;
        }

        if (poseChanged && ++_poseVersion == 0)
        {
            _poseVersion = 1;
        }

        _graphicsDevice.UpdateBuffer(_skinningBuffer, 0, _skinningBones);
    }

    /// <summary>
    /// Changes whenever the uploaded skinning matrices change. Zero until the first skinning update.
    /// Posed bounds cache against this value.
    /// </summary>
    internal int PoseVersion => _poseVersion;

    /// <summary>Skinning matrices last computed by <see cref="Update"/>; empty for models without skinned meshes.</summary>
    internal ReadOnlySpan<Matrix4x4> SkinningMatrices => _skinningBones;

    /// <summary>
    /// Row-vector skinning matrix for one bone: inverse bind followed by the animated
    /// relative transform. W3D bones carry identity inverse binds, matching the previous
    /// upload of the bare relative transform.
    /// </summary>
    internal static Matrix4x4 ComputeSkinningMatrix(ModelBone bone, in Matrix4x4 relativeBoneTransform)
    {
        return bone.InverseBindMatrix * relativeBoneTransform;
    }

    public ref readonly Matrix4x4 GetWorldMatrix() => ref _worldMatrix;

    public void SetWorldMatrix(in Matrix4x4 worldMatrix)
    {
        _worldMatrix = worldMatrix;

        for (var i = 0; i < Model.BoneHierarchy.Bones.Length; i++)
        {
            AbsoluteBoneTransforms[i] = RelativeBoneTransforms[i] * worldMatrix;
        }
    }

    // A visibility dictionary entry applies to a sub-object when it is keyed by either the
    // sub-object's own name or its bone's name. With invert, the entry's meaning flips
    // (shown-dictionary entries with value false hide the sub-object).
    private static bool IsHidden(Dictionary<string, bool> visibility, ModelSubObject subObject, bool invert = false)
    {
        if (visibility == null)
        {
            return false;
        }

        var value = visibility.TryGetValue(subObject.Name, out var byName)
            || (subObject.Bone?.Name != null && visibility.TryGetValue(subObject.Bone.Name, out byName));
        if (!value)
        {
            return false;
        }

        return invert ? !byName : byName;
    }

    internal void BuildRenderList(
        RenderList renderList,
        Camera camera,
        bool castsShadow,
        MeshShaderResources.RenderItemConstantsPS renderItemConstantsPS,
        Dictionary<string, bool> shownSubObjects = null,
        Dictionary<string, bool> hiddenSubObjects = null,
        float visualScale = 1f)
    {
        if (RenderItemConstantsBufferPS.Value != renderItemConstantsPS)
        {
            RenderItemConstantsBufferPS.Value = renderItemConstantsPS;
            RenderItemConstantsBufferPS.Update(_graphicsDevice);
        }

        for (var i = 0; i < Model.SubObjects.Length; i++)
        {
            var subObject = Model.SubObjects[i];

            // Sub-object visibility is controlled by name: forced-hidden (WeaponHideShowBone
            // projectile feedback, e.g. the SCUD's stowed missile) or forced-shown
            // (SubObjectsUpgrade) entries override the model default. Entries are keyed by
            // bone name, so match the sub-object's bone as well as its own name.
            if (IsHidden(hiddenSubObjects, subObject) || IsHidden(shownSubObjects, subObject, invert: true))
            {
                continue;
            }

            if (!PropertyState.IsSubObjectVisible(i))
            {
                continue;
            }

            subObject.RenderObject.BuildRenderList(
                renderList,
                camera,
                this,
                MeshInstances[i],
                subObject.Bone,
                _worldMatrix,
                castsShadow,
                renderItemConstantsPS,
                visualScale);
        }
    }

    internal void DrawInspector()
    {
        ImGui.LabelText("Model", Model.Name ?? "<null>");

        if (ImGui.TreeNodeEx("Animations", ImGuiTreeNodeFlags.DefaultOpen))
        {
            foreach (var animationInstance in AnimationInstances)
            {
                animationInstance.DrawInspector();
            }

            ImGui.TreePop();
        }
    }
}

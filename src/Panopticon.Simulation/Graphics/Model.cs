using System.Diagnostics;
using Panopticon.Content.Loaders;

namespace Panopticon.Graphics;

[DebuggerDisplay("Model '{Name}'")]
public sealed class Model : BaseAsset
{
    public readonly ModelBoneHierarchy BoneHierarchy;
    public readonly ModelSubObject[] SubObjects;

    public readonly bool HasSkinnedMeshes;

    /// <summary>
    /// Classified reason the model cannot play animations (static-only import over the skin
    /// blend limit), null when the model animates normally; set by the materializer from the
    /// imported model. <see cref="Animation.ModelAnimation.Bind(Model)"/> refuses when set.
    /// </summary>
    internal string? AnimationUnsupportedReason { get; set; }

    internal Model(
        string name,
        ModelBoneHierarchy boneHierarchy,
        ModelSubObject[] subObjects)
        : this(boneHierarchy, subObjects)
    {
        SetNameAndInstanceId("W3DContainer", name);
    }

    private Model(
        ModelBoneHierarchy boneHierarchy,
        ModelSubObject[] subObjects)
    {
        BoneHierarchy = boneHierarchy;
        SubObjects = subObjects;

        foreach (var subObject in subObjects)
        {
            if (subObject.RenderObject is ModelMesh modelMesh && modelMesh.Skinned)
            {
                HasSkinnedMeshes = true;
                break;
            }
        }
    }

    internal ModelInstance CreateInstance(AssetLoadContext loadContext)
    {
        return new ModelInstance(this, loadContext);
    }
}

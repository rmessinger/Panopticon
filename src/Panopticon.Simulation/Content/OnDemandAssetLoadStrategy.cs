using System;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.W3d;
using Panopticon.Content.Loaders;
using Panopticon.Graphics;

namespace Panopticon.Content;

public sealed class OnDemandAssetLoadStrategy
{
    private readonly bool _allowTextureLoading;
    private readonly bool _allowW3dLoading;
    private readonly bool _allowAudioLoading;
    private readonly IPathResolver _texturePathResolver;
    private readonly IModelImporter _modelImporter;
    private readonly IAnimationImporter _animationImporter;

    public static readonly OnDemandAssetLoadStrategy None = new OnDemandAssetLoadStrategy(false);

    /// <summary>
    /// Selects the shipped W3D importers for model, hierarchy, and animation loading. Mod
    /// assemblies use this factory so importer contracts stay internal to Panopticon.Simulation.
    /// </summary>
    public static OnDemandAssetLoadStrategy CreateW3d(IPathResolver w3dPathResolver, IPathResolver texturePathResolver)
    {
        return new OnDemandAssetLoadStrategy(
            new W3dModelImporter(w3dPathResolver),
            new W3dAnimationImporter(w3dPathResolver),
            texturePathResolver);
    }

    /// <summary>
    /// Enables texture and GUI texture loading only. Model, animation, and audio collections have no
    /// loader and return null for every name. Mod assemblies use this for content that ships no W3D
    /// models or audio.
    /// </summary>
    public static OnDemandAssetLoadStrategy CreateTextureOnly(IPathResolver texturePathResolver)
    {
        ArgumentNullException.ThrowIfNull(texturePathResolver);
        return new OnDemandAssetLoadStrategy(texturePathResolver);
    }

    internal OnDemandAssetLoadStrategy(
        IModelImporter modelImporter,
        IAnimationImporter animationImporter,
        IPathResolver texturePathResolver)
        : this(true, true, true)
    {
        _modelImporter = modelImporter ?? throw new ArgumentNullException(nameof(modelImporter));
        _animationImporter = animationImporter ?? throw new ArgumentNullException(nameof(animationImporter));
        _texturePathResolver = texturePathResolver;
    }

    private OnDemandAssetLoadStrategy(bool allowOnDemandLoading)
        : this(allowOnDemandLoading, allowOnDemandLoading, allowOnDemandLoading)
    {
    }

    private OnDemandAssetLoadStrategy(IPathResolver texturePathResolver)
        : this(true, false, false)
    {
        _texturePathResolver = texturePathResolver;
    }

    private OnDemandAssetLoadStrategy(bool allowTextureLoading, bool allowW3dLoading, bool allowAudioLoading)
    {
        _allowTextureLoading = allowTextureLoading;
        _allowW3dLoading = allowW3dLoading;
        _allowAudioLoading = allowAudioLoading;
    }

    /// <summary>
    /// Colour space the on-demand loaders upload colour textures in (WI-G6-02). Set before the
    /// strategy reaches an AssetStore; the None instance never creates loaders.
    /// </summary>
    public ColourSpaceMode ColourSpace { get; set; } = ColourSpaceMode.LegacyGamma;

    internal IModelImporter ModelImporter => _modelImporter;

    internal IAnimationImporter AnimationImporter => _animationImporter;

    internal OnDemandAnimationLoader CreateAnimationLoader()
    {
        return _allowW3dLoading
            ? new OnDemandAnimationLoader(_animationImporter)
            : null;
    }

    internal OnDemandModelLoader CreateModelLoader()
    {
        return _allowW3dLoading
            ? new OnDemandModelLoader(_modelImporter)
            : null;
    }

    internal OnDemandModelBoneHierarchyLoader CreateModelBoneHierarchyLoader()
    {
        return _allowW3dLoading
            ? new OnDemandModelBoneHierarchyLoader(_modelImporter)
            : null;
    }

    internal OnDemandGuiTextureLoader CreateGuiTextureLoader()
    {
        return _allowTextureLoading
            ? new OnDemandGuiTextureLoader(false, _texturePathResolver, ColourSpace)
            : null;
    }

    internal OnDemandTextureLoader CreateTextureLoader()
    {
        return _allowTextureLoading
            ? new OnDemandTextureLoader(true, _texturePathResolver, ColourSpace)
            : null;
    }

    internal OnDemandAudioFileLoader CreateAudioFileLoader()
    {
        return _allowAudioLoading
            ? new OnDemandAudioFileLoader()
            : null;
    }
}

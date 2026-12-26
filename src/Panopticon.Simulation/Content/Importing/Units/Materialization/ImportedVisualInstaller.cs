#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using Panopticon;
using Panopticon.Content.Loaders;
using Panopticon.Graphics;

namespace Panopticon.Content.Importing.Units.Materialization;

/// <summary>
/// Installs visual assets through existing Track C importers against the source file system, which
/// is separate from runtime content names. Animations are CPU-only and always install; models are
/// materialized only when a graphics load context is supplied, keeping headless logic GPU-free.
/// Models resolve external textures and fixed-function texture names only inside the requesting
/// source: never through the host's file system or the host's bare-name textures.
/// </summary>
internal sealed class ImportedVisualInstaller : IUnitVisualInstaller
{
    private const string Texture0 = "Texture0";
    private const string Texture1 = "Texture1";

    private readonly IModelImporter _modelImporter;
    private readonly IAnimationImporter _animationImporter;
    private readonly AssetImportContext _sourceContext;
    private readonly AssetLoadContext? _graphicsContext;
    private readonly IImportedTextureProvider? _textureProvider;
    private readonly float _modelScale;
    private readonly Dictionary<string, ImportedModel> _models = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ImportedAnimation> _animations = new(StringComparer.Ordinal);
    private readonly Dictionary<string, AssetLoadContext> _materializationContexts = new(StringComparer.Ordinal);

    /// <param name="modelScale">
    /// Card WI-M3-01: game units per source model unit, baked once into each installed model's
    /// root bone binds. 1 leaves source units as-is.
    /// </param>
    /// <param name="textureProvider">
    /// Supplies fixed-function textures under the source namespace. Null leaves them untextured.
    /// </param>
    public ImportedVisualInstaller(
        IModelImporter modelImporter,
        IAnimationImporter animationImporter,
        AssetImportContext sourceContext,
        AssetLoadContext? graphicsContext = null,
        float modelScale = 1f,
        IImportedTextureProvider? textureProvider = null)
    {
        ArgumentNullException.ThrowIfNull(modelImporter);
        ArgumentNullException.ThrowIfNull(animationImporter);
        ArgumentNullException.ThrowIfNull(sourceContext);
        Ensure.FinitePositive(modelScale, "Model scale must be finite and positive.");

        _modelImporter = modelImporter;
        _animationImporter = animationImporter;
        _sourceContext = sourceContext;
        _graphicsContext = graphicsContext;
        _textureProvider = textureProvider;
        _modelScale = modelScale;
    }

    /// <summary>
    /// Reports missing or unusable companion data. A missing model, clip, or external texture is an
    /// error and blocks publication; a fixed-function texture the provider cannot supply is a warning.
    /// </summary>
    public IReadOnlyList<ImportDiagnostic> Verify(IReadOnlyList<VisualAssetRequest> requests)
    {
        var diagnostics = new List<ImportDiagnostic>();

        foreach (var request in requests)
        {
            try
            {
                if (request.Kind == VisualAssetKind.Animation)
                {
                    if (ImportAnimation(request.SourceKey) is null)
                    {
                        diagnostics.Add(Diagnostic(request, ImportDiagnosticSeverity.Error, "was not found in the source file system."));
                    }

                    continue;
                }

                var model = ImportModel(request.SourceKey);
                if (model is null)
                {
                    diagnostics.Add(Diagnostic(request, ImportDiagnosticSeverity.Error, "was not found in the source file system."));
                    continue;
                }

                VerifyTextures(model, request, diagnostics);
            }
            catch (Exception exception) when (exception is System.IO.InvalidDataException or System.IO.IOException or NotSupportedException or ArgumentException)
            {
                diagnostics.Add(Diagnostic(request, ImportDiagnosticSeverity.Error, $"failed to import: {exception.Message}"));
            }
        }

        return diagnostics;
    }

    public void Install(IReadOnlyList<VisualAssetRequest> requests, AssetStore store)
    {
        ArgumentNullException.ThrowIfNull(store);

        foreach (var request in requests)
        {
            if (request.Kind == VisualAssetKind.Animation)
            {
                var animation = ImportedAnimationMaterializer.Materialize(ImportAnimation(request.SourceKey)!);
                animation.AssignImportedName("ModelAnimation", request.RuntimeName);
                store.ModelAnimations.Add(animation);
            }
            else if (_graphicsContext is not null)
            {
                var importedModel = ImportModel(request.SourceKey)!;
                var context = MaterializationContext(request);
                InstallFixedFunctionTextures(importedModel, context, store);

                var model = ImportedModelMaterializer.MaterializeModel(importedModel, context, _modelScale);
                model.AssignImportedName("W3DContainer", request.RuntimeName);
                store.Models.Add(model);
            }
        }
    }

    /// <summary>
    /// Source-scoped load context: this source's file system only, the host's graphics services,
    /// and the request's source id as the texture namespace.
    /// </summary>
    private AssetLoadContext MaterializationContext(VisualAssetRequest request)
    {
        var textureNamespace = request.Subject.Source.Id;
        if (!_materializationContexts.TryGetValue(textureNamespace, out var context))
        {
            var graphics = _graphicsContext!;
            context = new AssetLoadContext(
                _sourceContext.FileSystem,
                graphics.Language,
                graphics.GraphicsDevice,
                graphics.StandardGraphicsResources,
                graphics.ShaderResources,
                graphics.ShaderSetStore,
                graphics.AssetStore,
                textureNamespace);
            _materializationContexts.Add(textureNamespace, context);
        }

        return context;
    }

    /// <summary>Registers this source's fixed-function textures before the model that names them.</summary>
    private void InstallFixedFunctionTextures(ImportedModel model, AssetLoadContext context, AssetStore store)
    {
        if (_textureProvider is null)
        {
            return;
        }

        foreach (var name in FixedFunctionTextureNames(model))
        {
            var qualified = AssetLoadContext.QualifyTextureName(context.TextureNamespace!, name);

            // Textures already loaded for this source (an earlier publication) are reused, not replaced.
            if (store.Textures.FindLoaded(qualified) is not null || !_textureProvider.Exists(name))
            {
                continue;
            }

            store.Textures.Add(new TextureAsset(_textureProvider.Create(context.GraphicsDevice!, name), qualified));
        }
    }

    private void VerifyTextures(ImportedModel model, VisualAssetRequest request, List<ImportDiagnostic> diagnostics)
    {
        // Fixed-function textures are only needed when a graphics context materializes the model;
        // a headless install verifies the source files alone.
        foreach (var name in _graphicsContext is null ? Enumerable.Empty<string>() : FixedFunctionTextureNames(model))
        {
            if (_textureProvider?.Exists(name) != true)
            {
                diagnostics.Add(Diagnostic(
                    request,
                    ImportDiagnosticSeverity.Warning,
                    $"fixed-function texture '{name}' is not supplied by source textures; the material renders untextured."));
            }
        }

        foreach (var binding in PbrTextureBindings(model))
        {
            var path = binding.ImageSource.VirtualPath;
            if (_sourceContext.FileSystem.GetFile(path) is null)
            {
                diagnostics.Add(Diagnostic(
                    request,
                    ImportDiagnosticSeverity.Error,
                    $"external texture '{path}' was not found in the source file system."));
            }
        }
    }

    /// <summary>Bare names of the fixed-function textures this model's used materials reference.</summary>
    private static IEnumerable<string> FixedFunctionTextureNames(ImportedModel model)
    {
        return UsedMaterials(model)
            .Where(material => material.ShaderFamily == ImportedMaterial.FixedFunctionFamily)
            .SelectMany(material => material.Properties)
            .Where(property => property.Kind == ImportedMaterialPropertyKind.TextureName
                && property.Name is Texture0 or Texture1)
            .Select(property => property.TextureName)
            .Distinct(StringComparer.Ordinal);
    }

    /// <summary>External (virtual path) PBR image bindings of this model's used materials.</summary>
    private static IEnumerable<ImportedTextureBinding> PbrTextureBindings(ImportedModel model)
    {
        return UsedMaterials(model)
            .Select(material => material.PbrMetallicRoughness)
            .OfType<ImportedPbrMetallicRoughness>()
            .SelectMany(payload => new[]
            {
                payload.BaseColorTexture,
                payload.MetallicRoughnessTexture,
                payload.NormalTexture,
                payload.OcclusionTexture,
                payload.EmissiveTexture,
            })
            .OfType<ImportedTextureBinding>()
            .Where(binding => binding.ImageSource.Kind == ImportedImageSourceKind.VirtualPath)
            .DistinctBy(binding => binding.ImageSource.VirtualPath, StringComparer.Ordinal);
    }

    /// <summary>Materials referenced by mesh parts, the only materials a materialized model uses.</summary>
    private static IEnumerable<ImportedMaterial> UsedMaterials(ImportedModel model)
    {
        foreach (var subObject in model.SubObjects)
        {
            if (subObject.RenderObject is not ImportedMesh mesh)
            {
                continue;
            }

            foreach (var materialIndex in mesh.MeshParts.Select(part => part.MaterialIndex).Distinct())
            {
                yield return mesh.Materials[materialIndex];
            }
        }
    }

    private ImportedModel? ImportModel(string key)
    {
        if (!_models.TryGetValue(key, out var model))
        {
            model = _modelImporter.ImportModel(key, _sourceContext);
            if (model is not null)
            {
                _models[key] = model;
            }
        }

        return model;
    }

    private ImportedAnimation? ImportAnimation(string key)
    {
        if (!_animations.TryGetValue(key, out var animation))
        {
            animation = _animationImporter.ImportAnimation(key, _sourceContext);
            if (animation is not null)
            {
                _animations[key] = animation;
            }
        }

        return animation;
    }

    /// <summary>A diagnostic that names the source, the unit, and the source key of the failing asset.</summary>
    private static ImportDiagnostic Diagnostic(VisualAssetRequest request, ImportDiagnosticSeverity severity, string reason)
    {
        var unit = request.Unit?.Name ?? request.Subject.Name;
        var kind = request.Kind.ToString().ToLowerInvariant();
        return new ImportDiagnostic(
            severity,
            ImportStage.Materialize,
            DiagnosticCodes.MissingVisualState,
            $"Source '{request.Subject.Source.Id}' unit '{unit}' {kind} '{request.SourceKey}' {reason}",
            request.Subject);
    }
}

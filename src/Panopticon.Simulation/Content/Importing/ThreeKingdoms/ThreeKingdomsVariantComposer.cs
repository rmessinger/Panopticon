#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using Panopticon.Content.Importing;
using Panopticon.IO;

namespace Panopticon.Content.Importing.ThreeKingdoms;

/// <summary>
/// A rigid part bound to a named skeleton bone. Bounds and vertex count are measured on the part as imported,
/// before any placement; no orientation or offset is applied.
/// </summary>
internal sealed record ThreeKingdomsAttachment(
    string SourceFile,
    string SlotIdentity,
    string ModelPath,
    string AttachPoint,
    int BoneIndex,
    string BoneName,
    int SubObjectCount,
    int VertexCount,
    Vector3 BoundsMin,
    Vector3 BoundsMax);

/// <summary>
/// One composed soldier. <see cref="SkinnedPartCount"/> counts parts that carry bone influences on the shared skeleton;
/// <see cref="RigidPartCount"/> counts parts that import without a skeleton. <see cref="Diagnostics"/> holds the
/// selector diagnostics first, then the composer diagnostics.
/// </summary>
internal sealed record ThreeKingdomsComposedVariant(
    ImportedModel Model,
    IReadOnlyList<ThreeKingdomsVariantSelector.Part> Parts,
    IReadOnlyList<ThreeKingdomsVariantSelector.Diagnostic> Diagnostics,
    IReadOnlyList<ThreeKingdomsAttachment> Attachments,
    int SkinnedPartCount,
    int RigidPartCount);

/// <summary>
/// Composes the parts that <see cref="ThreeKingdomsVariantSelector"/> selects for one soldier into one
/// <see cref="ImportedModel"/>, importing each part through <see cref="ThreeKingdomsModelImporter"/>.
/// </summary>
/// <remarks>
/// Skinned parts share one skeleton. Every later skinned part must match its bone names and parent indices, or the
/// composition fails. Their bone indices are kept as imported, so a mismatch cannot silently remap skin indices.
/// Rigid parts with an effective attach point bind to the bone with that name in the shared skeleton, found by
/// name, never by index or vertex position. A named bone that does not exist fails the composition. A skinned part
/// with an attach point fails too, because the attachment semantics of weighted parts are not established.
/// Rigid parts without an attach point stay at their authored coordinates on bone 0, the importer's convention for
/// rigid parts. That placement is not verified and is reported as a diagnostic.
/// Sub-object names are <c>{slot identity}.{imported sub-object name}</c>.
/// </remarks>
internal static class ThreeKingdomsVariantComposer
{
    private const string DefaultSkeletonName = "[Default]";

    /// <summary>Selects and composes one soldier of a THREE KINGDOMS variantmeshdefinition tree.</summary>
    /// <exception cref="FileNotFoundException">The root definition is not in the packs.</exception>
    /// <exception cref="InvalidDataException">
    /// A selected part fails to import or is not compatible, a skinned part carries an attach point, a named bone is
    /// missing, or no part is selected. The message names the source file and slot.
    /// </exception>
    public static ThreeKingdomsComposedVariant Compose(
        AssetImportContext context,
        string rootDefinition,
        string unitKey,
        int seed,
        int soldierIndex,
        ExternalImportDiagnostics? diagnostics = null)
    {
        ArgumentNullException.ThrowIfNull(context);

        var selection = ThreeKingdomsVariantSelector.Select(context.FileSystem, rootDefinition, unitKey, seed, soldierIndex);
        var importer = new ThreeKingdomsModelImporter(diagnostics);
        var imported = new List<(ThreeKingdomsVariantSelector.Part Part, ImportedModel Model)>(selection.Parts.Count);
        foreach (ThreeKingdomsVariantSelector.Part part in selection.Parts)
        {
            imported.Add((part, ImportPart(importer, part, context)));
        }

        return Assemble(
            $"{rootDefinition}#{unitKey}#{soldierIndex}",
            selection.Diagnostics,
            imported,
            context.EnabledFeatureGates);
    }

    /// <summary>Composes already-imported parts. Exposed without the pack reader so the rules can be tested directly.</summary>
    internal static ThreeKingdomsComposedVariant Assemble(
        string name,
        IReadOnlyList<ThreeKingdomsVariantSelector.Diagnostic> selectorDiagnostics,
        IReadOnlyList<(ThreeKingdomsVariantSelector.Part Part, ImportedModel Model)> parts,
        IReadOnlyCollection<string>? featureGates = null)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(selectorDiagnostics);
        ArgumentNullException.ThrowIfNull(parts);

        if (parts.Count == 0)
        {
            throw new InvalidDataException($"'{name}' selected no parts to compose.");
        }

        var diagnostics = new List<ThreeKingdomsVariantSelector.Diagnostic>(selectorDiagnostics);
        var attachments = new List<ThreeKingdomsAttachment>();
        var subObjects = new List<ImportedSubObject>();
        var rigidParts = new List<(ThreeKingdomsVariantSelector.Part Part, ImportedModel Model)>();
        (ImportedSkeleton Skeleton, ThreeKingdomsVariantSelector.Part Source)? shared = null;
        var skinnedCount = 0;

        foreach ((ThreeKingdomsVariantSelector.Part part, ImportedModel model) in parts)
        {
            if (model.SkeletonOrigin != ImportedSkeletonOrigin.Referenced)
            {
                rigidParts.Add((part, model));
                continue;
            }

            skinnedCount++;
            if (part.EffectiveAttachPoint is not null)
            {
                throw Invalid(
                    part,
                    $"attach point '{part.EffectiveAttachPoint}' is set on a skinned part. Skinned parts bind through " +
                    "their own bone indices; attachment semantics for weighted parts are not established.");
            }

            if (shared is null)
            {
                shared = (model.Skeleton, part);
            }
            else
            {
                RequireSameSkeleton(shared.Value.Skeleton, shared.Value.Source, model.Skeleton, part);
            }

            AddSubObjects(part, model, boneOverride: null, subObjects);
        }

        ImportedSkeleton? skeleton = shared?.Skeleton;
        var rootBoneName = skeleton is null ? DefaultSkeletonName : skeleton.Bones[0].Name;
        foreach ((ThreeKingdomsVariantSelector.Part part, ImportedModel model) in rigidParts)
        {
            var attach = part.EffectiveAttachPoint;
            if (attach is null)
            {
                diagnostics.Add(new ThreeKingdomsVariantSelector.Diagnostic(
                    part.SourceFile,
                    part.SlotIdentity,
                    $"rigid part '{part.ModelPath}' has no attach point; left at authored coordinates on bone 0 " +
                    $"'{rootBoneName}'. Placement is not verified."));
                AddSubObjects(part, model, boneOverride: 0, subObjects);
                continue;
            }

            if (skeleton is null)
            {
                throw Invalid(
                    part,
                    $"attach point '{attach}' needs a skinned skeleton to bind to, and no part of this composition has one.");
            }

            var boneIndex = FindBone(skeleton, attach);
            if (boneIndex < 0)
            {
                throw Invalid(
                    part,
                    $"attach point '{attach}' names no bone in skeleton '{skeleton.Name}' ({skeleton.Bones.Count} bones).");
            }

            AddSubObjects(part, model, boneOverride: boneIndex, subObjects);
            attachments.Add(MeasureAttachment(part, model, attach, boneIndex, skeleton.Bones[boneIndex].Name));
        }

        var origin = skeleton is null ? ImportedSkeletonOrigin.Default : ImportedSkeletonOrigin.Referenced;
        var composed = new ImportedModel(
            name,
            skeleton ?? CreateDefaultSkeleton(),
            subObjects,
            origin,
            featureGates);

        return new ThreeKingdomsComposedVariant(
            composed,
            ExtractParts(parts),
            diagnostics,
            attachments,
            skinnedCount,
            rigidParts.Count);
    }

    private static ImportedModel ImportPart(
        ThreeKingdomsModelImporter importer,
        ThreeKingdomsVariantSelector.Part part,
        AssetImportContext context)
    {
        ImportedModel? model;
        try
        {
            model = importer.ImportModel(part.ModelPath, context);
        }
        catch (Exception exception) when (exception is InvalidDataException or NotSupportedException)
        {
            throw new InvalidDataException(
                $"'{part.SourceFile}' slot '{part.SlotIdentity}' model '{part.ModelPath}': {exception.Message}",
                exception);
        }

        return model ?? throw new InvalidDataException(
            $"'{part.SourceFile}' slot '{part.SlotIdentity}': model '{part.ModelPath}' is not an importable " +
            "THREE KINGDOMS wsmodel or rigid_model_v2.");
    }

    private static void AddSubObjects(
        ThreeKingdomsVariantSelector.Part part,
        ImportedModel model,
        int? boneOverride,
        List<ImportedSubObject> into)
    {
        foreach (ImportedSubObject sub in model.SubObjects)
        {
            var bone = boneOverride ?? sub.ParentBoneIndex;
            into.Add(new ImportedSubObject(
                $"{part.SlotIdentity}.{sub.FullName}",
                sub.DisplayName,
                bone,
                sub.RenderObject));
        }
    }

    private static ThreeKingdomsAttachment MeasureAttachment(
        ThreeKingdomsVariantSelector.Part part,
        ImportedModel model,
        string attach,
        int boneIndex,
        string boneName)
    {
        var vertexCount = 0;
        var min = new Vector3(float.MaxValue);
        var max = new Vector3(float.MinValue);
        foreach (ImportedSubObject sub in model.SubObjects)
        {
            if (sub.RenderObject is ImportedMesh mesh)
            {
                vertexCount += mesh.Vertices.Count;
                min = Vector3.Min(min, mesh.BoundingBox.Min);
                max = Vector3.Max(max, mesh.BoundingBox.Max);
            }
        }

        return new ThreeKingdomsAttachment(
            part.SourceFile,
            part.SlotIdentity,
            part.ModelPath,
            attach,
            boneIndex,
            boneName,
            model.SubObjects.Count,
            vertexCount,
            min,
            max);
    }

    private static int FindBone(ImportedSkeleton skeleton, string boneName)
    {
        for (var i = 0; i < skeleton.Bones.Count; i++)
        {
            if (string.Equals(skeleton.Bones[i].Name, boneName, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        return -1;
    }

    private static void RequireSameSkeleton(
        ImportedSkeleton expected,
        ThreeKingdomsVariantSelector.Part expectedSource,
        ImportedSkeleton actual,
        ThreeKingdomsVariantSelector.Part part)
    {
        var reference = $"the skeleton of '{expectedSource.SourceFile}' slot '{expectedSource.SlotIdentity}'";
        if (expected.Bones.Count != actual.Bones.Count)
        {
            throw Invalid(
                part,
                $"skeleton has {actual.Bones.Count} bones; {reference} has {expected.Bones.Count}.");
        }

        for (var i = 0; i < expected.Bones.Count; i++)
        {
            var want = expected.Bones[i];
            var got = actual.Bones[i];
            if (!string.Equals(want.Name, got.Name, StringComparison.Ordinal) || want.ParentIndex != got.ParentIndex)
            {
                throw Invalid(
                    part,
                    $"bone {i} is '{got.Name}' with parent {got.ParentIndex}; {reference} has " +
                    $"'{want.Name}' with parent {want.ParentIndex}.");
            }
        }
    }

    private static List<ThreeKingdomsVariantSelector.Part> ExtractParts(
        IReadOnlyList<(ThreeKingdomsVariantSelector.Part Part, ImportedModel Model)> parts)
    {
        var result = new List<ThreeKingdomsVariantSelector.Part>(parts.Count);
        foreach ((ThreeKingdomsVariantSelector.Part part, _) in parts)
        {
            result.Add(part);
        }

        return result;
    }

    private static InvalidDataException Invalid(ThreeKingdomsVariantSelector.Part part, string message)
    {
        return new InvalidDataException(
            $"'{part.SourceFile}' slot '{part.SlotIdentity}' model '{part.ModelPath}': {message}");
    }

    private static ImportedSkeleton CreateDefaultSkeleton()
    {
        return new ImportedSkeleton(
            DefaultSkeletonName,
            [new ImportedBone(string.Empty, parentIndex: -1, Vector3.Zero, Quaternion.Identity)]);
    }
}

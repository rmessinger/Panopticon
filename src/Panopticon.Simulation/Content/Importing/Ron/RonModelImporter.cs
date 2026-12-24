#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Numerics;
using Panopticon.FileFormats.BigHugeGames;
using Panopticon.IO;
using Panopticon.Mathematics;

namespace Panopticon.Content.Importing.Ron;

/// <summary>
/// Rise of Nations BH3 model importer (format <see cref="FormatId"/>). One BH3 file maps to one
/// skinned mesh on the file's own bone hierarchy: stored bone-local vertex positions, normals,
/// and raw texture coordinates are converted once to the engine convention; every vertex
/// carries one rigid bone weight of 1.0 from its bone's vertex range; inverse bind matrices are
/// identity, following the W3D precedent for formats without a stored inverse bind. Bound units
/// bind the normalized XML texture path as a virtual path after <see cref="RonTextureInspector"/>
/// validation (the file system resolves casing at materialization, section 4.3 of the deep dive)
/// and apply the XML scale times the <see cref="RonToEngineScale"/> calibration on the root
/// bone's bind scale and bind translation; the unbound default imports at the calibration factor
/// (relative XML scale 1.0) untextured.
/// Layout, transform constants, and the outcome taxonomy follow
/// docs/roadmap/deep-dives/c14-rise-of-nations-models.md sections 2.4, 2.6, 3, and 7. No
/// animation and no team colour: C14b imports neither.
/// </summary>
/// <remarks>
/// Transform constants are named design defaults pending the proof capture: reversed triangle
/// winding, no root axis pitch (the root bone keeps the stored pose in the source Z-up
/// orientation, because the engine is Z-up like the BH3 source; the reference converter's -90
/// degree pitch converts to glTF Y-up), and inverted bind quaternions (the reference converter's
/// convention, the only evidence of a working pipeline). Malformed, unsupported, degenerate
/// (zero or non-finite bone rotation, invalid unit scale), and multi-part inputs throw classified
/// exceptions and never return a partial model; skipped unknown chunks return the model with
/// diagnostics carrying the chunk id, path, and size.
/// </remarks>
internal sealed class RonModelImporter : IModelImporter
{
    public const string FormatId = "RON_BH3";

    /// <summary>
    /// Root bind pitch, radians about X. Zero in C1: the source BH3 and the engine are both Z-up,
    /// so the stored root orientation passes through unchanged; the reference converter's -90
    /// degrees converts to glTF Y-up and does not apply here.
    /// </summary>
    public const float RootAxisPitchRadians = 0f;

    /// <summary>Reference convention reverses triangle winding on output; false keeps stored order.</summary>
    public const bool ReverseTriangleWinding = true;

    /// <summary>
    /// Reference convention writes the inverse of each stored quaternion; false keeps the plain
    /// stored reading. The convention is unverified until the proof capture.
    /// </summary>
    public const bool InvertBindQuaternions = true;

    /// <summary>Provisional alpha policy: stored alpha is kept in the texture but never rendered.</summary>
    public const ImportedAlphaMode RonProvisionalAlphaMode = ImportedAlphaMode.Opaque;

    /// <summary>Scale for imports without an XML binding; the relative XML factor is 1.0.</summary>
    public const float DefaultUnitScale = 1.0f;

    /// <summary>
    /// Empirical RoN-source to engine-unit calibration, provisional. Measured on gear-independent
    /// bone origins: the raw XML-scaled hoplite head pivot minus foot sole (35.643748 source
    /// units at XML scale 1.15) against the native Generals AIRNGR_SKN/AIRNGR_SKL ground-to-head
    /// landmark (3.685690 engine units, W3dLengths 0.3048, weapon and FX excluded) gives
    /// 3.685690 / 35.643748 = 0.103404. One landmark pair; crown-height pairs land within about
    /// 4.3 percent of it, so this is a calibrated multiplier matched to Generals stature, not a
    /// proven metre conversion. C14c must reuse it on root translations and keys.
    /// </summary>
    public const float RonToEngineScale = 0.103404f;

    /// <summary>Bind quaternions below this squared length are degenerate, not rotations.</summary>
    public const float MinimumQuaternionLengthSquared = 1e-12f;

    public const string AssetMissingReason = "asset_missing";
    public const string TextureMissingReason = "texture_missing";
    public const string AlphaPolicyProvisionalReason = "alpha_policy_provisional";
    public const string UnknownChunkSkippedReason = "unknown_chunk_skipped";
    public const string TextureUnsupportedFallbackReason = "texture_unsupported";
    public const string TextureMalformedFallbackReason = "texture_malformed";
    public const string BoneRotationInvalidReason = "bone_rotation_invalid";
    public const string UnitScaleInvalidReason = "unit_scale_invalid";

    private readonly ExternalImportDiagnostics? _diagnostics;

    public string Id => FormatId;

    public RonModelImporter(ExternalImportDiagnostics? diagnostics = null)
    {
        _diagnostics = diagnostics;
    }

    /// <summary>
    /// Imports one raw BH3 file by normalized path: unbound, so the relative XML scale is 1.0 and
    /// the model imports at the <see cref="RonToEngineScale"/> calibration factor, untextured.
    /// Returns null for an invalid key or a missing file; classified read failures throw.
    /// </summary>
    public ImportedModel? ImportModel(string name, AssetImportContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (string.IsNullOrEmpty(name))
        {
            return null;
        }

        string modelPath;
        try
        {
            modelPath = RonPathNormalizer.Normalize(name);
        }
        catch (InvalidDataException)
        {
            return null;
        }

        return ImportCore(modelPath, unitKey: null, DefaultUnitScale, texturePath: null, context);
    }

    /// <summary>
    /// Imports one resolved UNIT binding: the model path, the XML texture path (never a stem
    /// inferred from the model), and the XML scale times <see cref="RonToEngineScale"/> on the
    /// root bind scale and root bind translation. A missing model adds an
    /// <see cref="AssetMissingReason"/> diagnostic and returns null; a missing texture adds
    /// <see cref="TextureMissingReason"/> and imports untextured.
    /// </summary>
    public ImportedModel? ImportUnit(RonUnitBinding binding, AssetImportContext context)
    {
        ArgumentNullException.ThrowIfNull(binding);
        ArgumentNullException.ThrowIfNull(context);

        var modelPath = binding.ResolvedModelPath ?? binding.ModelPath;
        var texturePath = binding.ResolvedTexturePath ?? binding.TexturePath;
        return ImportCore(modelPath, binding.UnitKey, binding.Scale, texturePath, context);
    }

    /// <summary>
    /// BH3 carries its bone hierarchy inside the model file and RoN has no standalone skeleton
    /// asset, so there is nothing to import here; the hierarchy arrives with
    /// <see cref="ImportModel"/> and <see cref="ImportUnit"/>.
    /// </summary>
    public ImportedSkeleton? ImportSkeleton(string name, AssetImportContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        return null;
    }

    private ImportedModel? ImportCore(
        string modelPath,
        string? unitKey,
        float unitScale,
        string? texturePath,
        AssetImportContext context)
    {
        if (!float.IsFinite(unitScale) || unitScale <= 0.0f)
        {
            Add(ExternalImportStatus.Failed, UnitScaleInvalidReason, modelPath, unitKey);
            throw new InvalidDataException(
                $"Rise of Nations unit scale {unitScale} for '{unitKey ?? modelPath}' is not a finite positive number ({UnitScaleInvalidReason}).");
        }

        // One combined factor at the importer entry: the relative XML scale times the empirical
        // RoN calibration. Every scaled quantity below uses this product exactly once.
        var bindScale = unitScale * RonToEngineScale;

        var entry = context.FileSystem.GetFile(modelPath);
        if (entry is null)
        {
            Add(ExternalImportStatus.Failed, AssetMissingReason, modelPath, unitKey);
            return null;
        }

        var file = ReadBh3(entry, modelPath, unitKey);
        ValidateBones(file, modelPath, unitKey);
        foreach (var skipped in file.Diagnostics)
        {
            Add(
                ExternalImportStatus.ImportedWithDiagnostics,
                UnknownChunkSkippedReason,
                modelPath,
                unitKey,
                $"chunk {skipped.ChunkPath} id {skipped.ChunkId} size {skipped.ChunkSize}");
        }

        var textureBinding = BuildTextureBinding(texturePath, unitKey, context);
        var skeletonName = unitKey ?? Path.GetFileNameWithoutExtension(modelPath);
        var skeleton = new ImportedSkeleton(skeletonName, BuildBones(file, bindScale));
        var mesh = BuildMesh(modelPath, file, textureBinding);
        var subObject = new ImportedSubObject(
            unitKey ?? modelPath,
            unitKey ?? Path.GetFileNameWithoutExtension(modelPath),
            parentBoneIndex: 0,
            mesh);

        return new ImportedModel(
            unitKey ?? modelPath,
            skeleton,
            [subObject],
            ImportedSkeletonOrigin.Embedded,
            context.EnabledFeatureGates);
    }

    private Bh3File ReadBh3(FileSystemEntry entry, string modelPath, string? unitKey)
    {
        // Install and pack entry streams are not trusted to be seekable; buffer so the reader
        // can take the whole file.
        using var stream = entry.Open();
        using var buffered = new MemoryStream();
        stream.CopyTo(buffered);
        buffered.Position = 0;

        try
        {
            return Bh3File.Read(buffered, modelPath);
        }
        catch (BigHugeGamesChunkException exception)
        {
            Add(
                exception is BigHugeGamesUnsupportedException
                    ? ExternalImportStatus.Unsupported
                    : ExternalImportStatus.Failed,
                exception.Reason,
                modelPath,
                unitKey,
                $"chunk {exception.ChunkPath} id {exception.ChunkId} size {exception.ChunkSize}");
            throw;
        }
    }

    /// <summary>
    /// Every bone's bind rotation must be a finite, non-degenerate quaternion before any
    /// geometry is built; a zero or non-finite one fails the import with the bone context and no
    /// partial result.
    /// </summary>
    private void ValidateBones(Bh3File file, string modelPath, string? unitKey)
    {
        foreach (var bone in file.Bones)
        {
            var rotation = bone.LocalRotation;
            if (!float.IsFinite(rotation.X) || !float.IsFinite(rotation.Y)
                || !float.IsFinite(rotation.Z) || !float.IsFinite(rotation.W)
                || rotation.LengthSquared() < MinimumQuaternionLengthSquared)
            {
                Add(
                    ExternalImportStatus.Failed,
                    BoneRotationInvalidReason,
                    modelPath,
                    unitKey,
                    $"bone {bone.Index} '{bone.Name}'");
                throw new InvalidDataException(
                    $"Rise of Nations bone {bone.Index} '{bone.Name}' in '{modelPath}' carries a degenerate or non-finite bind rotation ({BoneRotationInvalidReason}).");
            }
        }
    }

    /// <summary>
    /// Bones in preorder (parents before children). Duplicate names stay labels only: the
    /// preorder index binds everything, and repeated display names get an index suffix. The root
    /// bone alone carries the combined XML times calibration factor, on both its bind scale and
    /// its bind translation: the S*R*T composition scales vertices and child chains but adds the
    /// root translation unscaled, so the raw root translation is pre-multiplied to keep the
    /// origin at the same factor. Child local translations stay raw and inherit the factor once
    /// through the hierarchy. The axis pitch constant is zero, so the stored root pose passes
    /// through in the source Z-up orientation. Bind rotations are validated in
    /// <see cref="ValidateBones"/> before this runs.
    /// </summary>
    private static List<ImportedBone> BuildBones(Bh3File file, float bindScale)
    {
        var bones = new List<ImportedBone>(file.Bones.Count);
        var usedNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var bone in file.Bones)
        {
            var rotation = InvertBindQuaternions ? Quaternion.Inverse(bone.LocalRotation) : bone.LocalRotation;
            var translation = bone.LocalTranslation;
            var scale = 1.0f;
            if (bone.ParentIndex < 0)
            {
                var pitch = Quaternion.CreateFromAxisAngle(Vector3.UnitX, RootAxisPitchRadians);
                rotation = pitch * rotation;
                scale = bindScale;
                translation = Vector3.Transform(translation, pitch) * scale;
            }

            bones.Add(new ImportedBone(DisplayName(bone, usedNames), bone.ParentIndex, translation, rotation, scale));
        }

        return bones;
    }

    private static string DisplayName(Bh3Bone bone, HashSet<string> usedNames)
    {
        if (usedNames.Add(bone.Name))
        {
            return bone.Name;
        }

        var suffixed = $"{bone.Name}.{bone.Index}";
        while (!usedNames.Add(suffixed))
        {
            suffixed += "'";
        }

        return suffixed;
    }

    private ImportedMesh BuildMesh(string modelPath, Bh3File file, ImportedTextureBinding? textureBinding)
    {
        var source = file.Mesh;
        var vertexCount = source.VertexCount;

        // Rigid binding: the reader validated that the bone ranges partition the vertices
        // exactly, so every vertex finds exactly one owning bone.
        var boneOfVertex = new int[vertexCount];
        foreach (var bone in file.Bones)
        {
            for (var i = bone.VertexStart; i < bone.VertexStart + bone.VertexCount; i++)
            {
                boneOfVertex[i] = bone.Index;
            }
        }

        var positions = source.Positions.Span;
        var normals = source.Normals.Span;
        var vertices = new ImportedVertex[vertexCount];
        for (var i = 0; i < vertexCount; i++)
        {
            var stored = positions[i];
            vertices[i] = new ImportedVertex(
                new Vector3(stored.X, stored.Y, stored.Z),
                normals[i],
                boneIndex0: (uint)boneOfVertex[i],
                boneWeight0: 1.0f);
        }

        var indices = source.Indices.ToArray();
        if (ReverseTriangleWinding)
        {
            for (var t = 0; t < indices.Length; t += 3)
            {
                (indices[t + 1], indices[t + 2]) = (indices[t + 2], indices[t + 1]);
            }
        }

        var xyz = new Vector3[vertexCount];
        for (var i = 0; i < vertexCount; i++)
        {
            xyz[i] = vertices[i].Position;
        }

        var box = AxisAlignedBoundingBox.CreateFromPoints(xyz);
        var center = (box.Min + box.Max) / 2.0f;
        var sphere = new BoundingSphere(center, Vector3.Distance(center, box.Max));

        var part = new ImportedMeshPart(
            ConvertTextureCoordinates(source.TextureCoordinates),
            textureCoordinates1: null,
            startIndex: 0,
            indexCount: (uint)indices.Length,
            blendEnabled: false,
            materialIndex: 0);

        return new ImportedMesh(
            vertices,
            indices,
            box,
            sphere,
            hidden: false,
            cameraOriented: false,
            hasHouseColor: false,
            isSkinned: true,
            materials: [BuildMaterial(textureBinding)],
            meshParts: [part]);
    }

    /// <summary>
    /// Stored BH3 uv to the engine convention: <c>(u, 1 - v)</c>. The BH3 reference tool note
    /// writes v as <c>1.0 - v to match 3ds Max</c>, the TGA decoder emits top-down rows, and the
    /// PBR shaders flip v once per sample (<c>PbrMetallicRoughness.frag</c> <c>SelectUV</c>), so
    /// the imported value must carry the single complement, exactly as the SHOGUN 2 importer's
    /// <c>ToEngineUv</c> does; without it every texture samples upside down. Applied once here;
    /// the reader's raw array is unchanged.
    /// </summary>
    internal static Vector2 ToEngineUv(Vector2 stored)
    {
        return new Vector2(stored.X, 1.0f - stored.Y);
    }

    private static Vector2[] ConvertTextureCoordinates(ReadOnlyMemory<Vector2> stored)
    {
        var converted = new Vector2[stored.Length];
        for (var i = 0; i < converted.Length; i++)
        {
            converted[i] = ToEngineUv(stored.Span[i]);
        }

        return converted;
    }

    /// <summary>
    /// Validates the bound texture through the inspector, then binds the normalized XML path as
    /// a virtual path: the file system resolves casing at materialization exactly as it did at
    /// validation. Unsupported or malformed textures throw and no model is returned; a missing
    /// texture imports untextured under <see cref="TextureMissingReason"/>; any texel below full
    /// alpha records <see cref="AlphaPolicyProvisionalReason"/> with the texel count.
    /// </summary>
    private ImportedTextureBinding? BuildTextureBinding(string? texturePath, string? unitKey, AssetImportContext context)
    {
        if (texturePath is null)
        {
            return null;
        }

        var entry = context.FileSystem.GetFile(texturePath);
        if (entry is null)
        {
            Add(ExternalImportStatus.ImportedWithDiagnostics, TextureMissingReason, texturePath, unitKey);
            return null;
        }

        using (var stream = entry.Open())
        using (var buffered = new MemoryStream())
        {
            stream.CopyTo(buffered);
            buffered.Position = 0;
            try
            {
                var inspection = RonTextureInspector.Inspect(buffered);
                if (inspection.NonOpaqueTexelCount > 0)
                {
                    Add(
                        ExternalImportStatus.ImportedWithDiagnostics,
                        AlphaPolicyProvisionalReason,
                        texturePath,
                        unitKey,
                        $"non_opaque_texels {inspection.NonOpaqueTexelCount.ToString(CultureInfo.InvariantCulture)}");
                }
            }
            catch (NotSupportedException exception)
            {
                Add(ExternalImportStatus.Unsupported, ReasonFromMessage(exception, TextureUnsupportedFallbackReason), texturePath, unitKey);
                throw;
            }
            catch (InvalidDataException exception)
            {
                Add(ExternalImportStatus.Failed, ReasonFromMessage(exception, TextureMalformedFallbackReason), texturePath, unitKey);
                throw;
            }
        }

        return new ImportedTextureBinding(
            ImportedImageSource.CreateVirtualPath(texturePath),
            uvSet: 0,
            new ImportedSampler(),
            ImportedTextureRole.BaseColor);
    }

    private static ImportedMaterial BuildMaterial(ImportedTextureBinding? baseColorTexture)
    {
        // Metallic and roughness stay at the payload defaults; the deep dive fixes no values and
        // the proof capture owns the final look.
        var payload = new ImportedPbrMetallicRoughness(
            baseColorTexture: baseColorTexture,
            alphaMode: RonProvisionalAlphaMode);

        return ImportedMaterial.CreatePbrMetallicRoughness(payload);
    }

    /// <summary>
    /// The inspector rejects unsupported and malformed textures with its stable reason constant
    /// in a trailing parenthesized message suffix; recover it for the neutral sink and fall back
    /// to a family reason when the suffix is absent.
    /// </summary>
    private static string ReasonFromMessage(Exception exception, string fallback)
    {
        var message = exception.Message;
        var open = message.LastIndexOf('(');
        if (open >= 0 && message.Length - open > 3 && message[message.Length - 1] == '.' && message[message.Length - 2] == ')')
        {
            var reason = message.Substring(open + 1, message.Length - open - 3);
            if (IsReasonToken(reason))
            {
                return reason;
            }
        }

        return fallback;
    }

    private static bool IsReasonToken(string value)
    {
        if (value.Length == 0)
        {
            return false;
        }

        foreach (var character in value)
        {
            if (character != '_' && !char.IsAsciiLetterOrDigit(character))
            {
                return false;
            }
        }

        return true;
    }

    private void Add(ExternalImportStatus status, string reason, string path, string? unitKey = null, string? slot = null)
    {
        _diagnostics?.Add(status, reason, path, unitKey, slot);
    }
}

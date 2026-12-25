#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using Panopticon.Content.Importing;
using Panopticon.FileFormats.BigHugeGames;
using Panopticon.IO;
using Panopticon.Mathematics;

namespace Panopticon.Content.Importing.RiseOfLegends;

/// <summary>
/// Rise of Legends BH3 model importer (format <see cref="FormatId"/>). One BH3
/// file maps to one skinned mesh over the file's bone hierarchy. The reader's
/// skin entries blend into one engine vertex per render vertex: position and
/// normal come from the dominant skin entry (highest weight, ties to the
/// lowest entry index) so calibrated bind geometry does not move, while the
/// four skinning slots carry the normalized blend of all that render vertex's
/// stored weights aggregated onto their owning bones. More than four distinct
/// nonzero influences import the whole model static only through the rigid
/// dominant-entry path, under the skin_influence_static_only diagnostic, and
/// no clip can animate it. Normals are
/// normalized, with a (0, 0, 1) fallback for degenerate ones under one
/// summary diagnostic. Stored UVs import once as (u, 1 - v). Positions,
/// normals, bone translations, and bind rotations cross the
/// <see cref="RiseOfLegendsCoordinates"/> Y-reflection boundary, and triangle
/// winding flips with it (second and third index swapped), because stored BH3
/// data carries joints named "R" at +Y, the anatomical left, while the engine
/// expects the right side at -Y. Bind rotations are the inverse
/// of the stored quaternions: verified on the corpus, where multi-influence
/// skin positions coincide to under 0.06 source units only under the inverse.
/// Inverse bind matrices stay identity as in RoN and W3D. Per-bone scales pass
/// through; the root bone alone carries the XML scale times the
/// <see cref="LegendsToEngineScale"/> calibration on its bind scale and bind
/// translation. Bound units embed the diffuse map as a PNG with the team color
/// baked per the game's unitdot3teamcolor shader (mask = team map alpha, shade
/// = team map red) and bind the normal map per its DDS header (DXT by virtual
/// path, uncompressed 32-bit decoded and embedded as a PNG); a bound normal
/// map also pre-generates the tangent frame at import under the generator's
/// degenerate-UV tolerance, so the corpus's zero-UV-area triangles render
/// without materialization rejecting them.
/// </summary>
/// <remarks>
/// <see cref="LegendsToEngineScale"/> is provisional: the Generals Ranger
/// ground-to-head landmark (3.685690 engine units) over the calibrated Assassin
/// "Bip01 Head" pivot height (162.88 source units above the lowest vertex at
/// XML scale 1.8), pending the proof capture. Skipped unknown chunks return
/// the model under <see cref="UnknownChunkSkippedReason"/>; classified read
/// failures add a diagnostic and throw; a missing model adds
/// <see cref="AssetMissingReason"/> and returns null; a missing or undecodable
/// texture drops only that map.
/// </remarks>
internal sealed class RiseOfLegendsModelImporter : IModelImporter
{
    public const string FormatId = "ROL_BH3";

    /// <summary>
    /// Provisional Legends-source to engine-unit calibration: Generals Ranger
    /// ground-to-head 3.685690 engine units divided by the Assassin "Bip01
    /// Head" pivot height of 162.88 source units (XML scale 1.8 applied). One
    /// landmark pair; C11c must reuse it on root translations and keys.
    /// </summary>
    public const float LegendsToEngineScale = 0.012571f;

    /// <summary>Scale for imports without an XML binding; the relative XML factor is 1.0.</summary>
    public const float DefaultUnitScale = 1.0f;

    /// <summary>Default team color of the game's Vinci team palette.</summary>
    public static readonly Vector3 DefaultTeamColor = new(0.8f, 0.08f, 0.05f);

    /// <summary>Normals shorter than this length, or non-finite, fall back to (0, 0, 1).</summary>
    public const float MinimumNormalLength = 1e-6f;

    /// <summary>Bind quaternions below this squared length are degenerate, not rotations.</summary>
    public const float MinimumQuaternionLengthSquared = 1e-12f;

    public const string AssetMissingReason = "asset_missing";
    public const string TextureMissingReason = RiseOfLegendsTextures.TextureMissingReason;
    public const string AttachmentModelMissingReason = "attachment_model_missing";
    public const string AttachmentTextureMissingReason = "attachment_texture_missing";
    public const string TextureUnsupportedReason = RiseOfLegendsTextures.TextureUnsupportedReason;
    public const string TextureMalformedReason = RiseOfLegendsTextures.TextureMalformedReason;
    public const string TeamColorMaskEmptyReason = RiseOfLegendsTextures.TeamColorMaskEmptyReason;
    public const string UnknownChunkSkippedReason = "unknown_chunk_skipped";
    public const string NormalDegenerateReason = "normal_degenerate";
    public const string BoneRotationInvalidReason = "bone_rotation_invalid";
    public const string UnitScaleInvalidReason = "unit_scale_invalid";
    public const string SkinInfluenceLimitReason = "skin_influence_limit";

    /// <summary>
    /// Diagnostic reason recorded when a model blends more than
    /// <see cref="RiseOfLegendsSkinInfluences.MaximumBoneInfluences"/> bones on some render vertex: the model
    /// imports as a static bind pose only (dominant influence, one rigid bone), and no clip can
    /// animate it.
    /// </summary>
    public const string SkinInfluencesStaticOnlyReason = "skin_influence_static_only";
    public const string SkinWeightSumInvalidReason = "skin_weight_sum_invalid";

    private const string EmbeddedImageMimeType = "image/png";

    /// <summary>Skinning slots per vertex; the runtime constraint the import refuses to exceed.</summary>
    /// <summary>Maximum distinct positive-weight bones that blend into one animated vertex; see <see cref="RiseOfLegendsSkinInfluences.MaximumBoneInfluences"/>.</summary>
    private const int MaximumBoneInfluences = RiseOfLegendsSkinInfluences.MaximumBoneInfluences;

    private readonly ExternalImportDiagnostics? _diagnostics;
    private readonly Vector3 _teamColor;

    public string Id => FormatId;

    public RiseOfLegendsModelImporter(ExternalImportDiagnostics? diagnostics = null, Vector3? teamColor = null)
    {
        _diagnostics = diagnostics;
        _teamColor = teamColor ?? DefaultTeamColor;
    }

    /// <summary>
    /// Imports one raw BH3 file by normalized path: unbound, so the relative
    /// XML scale is 1.0, and untextured. Returns null for an invalid key or a
    /// missing file; classified read failures throw.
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
            modelPath = RiseOfLegendsUnitCatalog.NormalizePath(name);
        }
        catch (InvalidDataException)
        {
            return null;
        }

        return ImportCore(modelPath, unitKey: null, DefaultUnitScale * LegendsToEngineScale, textures: null, context);
    }

    /// <summary>
    /// Imports one resolved UNIT binding: the normalized model path, the XML
    /// scale times <see cref="LegendsToEngineScale"/> on the root bind, and
    /// the catalog-resolved texture roles. A missing model adds
    /// <see cref="AssetMissingReason"/> and returns null; missing or
    /// undecodable textures drop only that map under their reasons.
    /// </summary>
    public ImportedModel? ImportUnit(RiseOfLegendsUnitBinding binding, AssetImportContext context)
    {
        ArgumentNullException.ThrowIfNull(binding);

        ArgumentNullException.ThrowIfNull(context);

        return ImportCore(binding.ModelPath, binding.UnitKey, binding.Scale * LegendsToEngineScale, binding.Textures, context);
    }

    /// <summary>
    /// Imports one resolved AMMO attachment at bind scale 1: no
    /// <see cref="LegendsToEngineScale"/> calibration and no unit XML scale,
    /// because the attachment composes under a unit bone whose absolute
    /// transform already carries unitScale times the calibration exactly
    /// once. A missing model adds <see cref="AttachmentModelMissingReason"/>
    /// and returns null; a missing texture adds
    /// <see cref="AttachmentTextureMissingReason"/> and drops only that map.
    /// </summary>
    public ImportedModel? ImportAttachment(RiseOfLegendsAmmoBinding attachment, AssetImportContext context)
    {
        ArgumentNullException.ThrowIfNull(attachment);

        ArgumentNullException.ThrowIfNull(context);

        return ImportCore(
            attachment.ModelPath,
            attachment.Name,
            bindScale: 1f,
            attachment.Textures,
            context,
            assetMissingReason: AttachmentModelMissingReason,
            textureMissingReason: AttachmentTextureMissingReason);
    }

    /// <summary>
    /// BH3 carries its bone hierarchy inside the model file and Rise of
    /// Legends has no standalone skeleton asset, so there is nothing to import
    /// here; the hierarchy arrives with <see cref="ImportModel"/> and
    /// <see cref="ImportUnit"/>.
    /// </summary>
    public ImportedSkeleton? ImportSkeleton(string name, AssetImportContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        return null;
    }

    private ImportedModel? ImportCore(
        string modelPath,
        string? unitKey,
        float bindScale,
        IReadOnlyList<RiseOfLegendsUnitTexture>? textures,
        AssetImportContext context,
        string assetMissingReason = AssetMissingReason,
        string textureMissingReason = TextureMissingReason)
    {
        if (!float.IsFinite(bindScale) || bindScale <= 0.0f)
        {
            Add(ExternalImportStatus.Failed, UnitScaleInvalidReason, modelPath, unitKey);
            throw new InvalidDataException(
                $"Rise of Legends unit scale {bindScale} for '{unitKey ?? modelPath}' is not a finite positive number ({UnitScaleInvalidReason}).");
        }

        var entry = context.FileSystem.GetFile(modelPath);
        if (entry is null)
        {
            Add(ExternalImportStatus.Failed, assetMissingReason, modelPath, unitKey);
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

        var baseColorBinding = BuildBaseColorBinding(textures, context, unitKey, textureMissingReason);
        var normalBinding = BuildNormalBinding(textures, context, unitKey, textureMissingReason);
        var skeletonName = unitKey ?? Path.GetFileNameWithoutExtension(modelPath);
        var skeleton = new ImportedSkeleton(skeletonName, BuildBones(file, bindScale));
        var mesh = BuildMesh(modelPath, file, baseColorBinding, normalBinding, unitKey, out var animationUnsupportedReason);
        if (normalBinding is not null)
        {
            // Pre-generate the tangent frame with the degenerate-UV tolerance the corpus needs,
            // so materialization needs no further generation and cannot reject shipped data.
            mesh = ImportedTangentGenerator.GenerateTangents(mesh, tolerateDegenerateUv: true);
        }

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
            context.EnabledFeatureGates,
            animationUnsupportedReason);
    }

    private Bh3LegendsFile ReadBh3(FileSystemEntry entry, string modelPath, string? unitKey)
    {
        // Install and pack entry streams are not trusted to be seekable; buffer so the reader
        // can take the whole file.
        using var stream = entry.Open();
        using var buffered = new MemoryStream();
        stream.CopyTo(buffered);
        buffered.Position = 0;

        try
        {
            return Bh3LegendsFile.Read(buffered.ToArray(), modelPath);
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
    /// Every bone's bind rotation must be a finite, non-degenerate quaternion
    /// before the inverse convention inverts it; a zero or non-finite one fails
    /// the import with the bone context and no partial result.
    /// </summary>
    private void ValidateBones(Bh3LegendsFile file, string modelPath, string? unitKey)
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
                    $"Rise of Legends bone {bone.Index} '{bone.Name}' in '{modelPath}' carries a degenerate or non-finite bind rotation ({BoneRotationInvalidReason}).");
            }
        }
    }

    /// <summary>
    /// Bones in preorder (parents before children). Duplicate names stay
    /// labels only: the preorder index binds everything, and repeated display
    /// names get an index suffix. Bind rotations are the inverse of the stored
    /// quaternion, the only convention the corpus skin positions agree with,
    /// and translations and rotations then cross the
    /// <see cref="RiseOfLegendsCoordinates"/> Y-reflection boundary.
    /// Per-bone scales pass through; the root bone additionally carries the
    /// combined XML times calibration factor on both its bind scale and its
    /// bind translation, so the S*R*T composition scales vertices and child
    /// chains exactly once. Bind rotations are validated in
    /// <see cref="ValidateBones"/> before this runs.
    /// </summary>
    private static List<ImportedBone> BuildBones(Bh3LegendsFile file, float bindScale)
    {
        var bones = new List<ImportedBone>(file.Bones.Count);
        var usedNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var bone in file.Bones)
        {
            var rotation = RiseOfLegendsCoordinates.TransformRotation(Quaternion.Inverse(bone.LocalRotation));
            var translation = RiseOfLegendsCoordinates.TransformPosition(bone.LocalTranslation);
            var scale = bone.Scale;
            if (bone.ParentIndex < 0)
            {
                scale = bone.Scale * bindScale;
                translation = translation * bindScale;
            }

            bones.Add(new ImportedBone(DisplayName(bone, usedNames), bone.ParentIndex, translation, rotation, scale));
        }

        return bones;
    }

    private static string DisplayName(Bh3LegendsBone bone, HashSet<string> usedNames)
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

    /// <summary>
    /// One engine vertex per render vertex. Position and normal come from the
    /// dominant skin entry (highest weight, ties to the lowest entry index),
    /// so calibrated bind geometry does not move. The skinning slots come from
    /// chunks 51/50: each entry's stored weight accumulates onto the bone
    /// whose range contains the entry, zero weights consume no slot, duplicate
    /// influences of one bone sum into a single slot, and the retained weights
    /// normalize to sum 1. Above four distinct retained influences the whole
    /// model imports static only through the group 2 bind path: every vertex
    /// is rigid on its dominant entry with weight 1 and no other slots, no
    /// four-slot truncation and no partial blending anywhere, under the
    /// <see cref="SkinInfluencesStaticOnlyReason"/> diagnostic; such a model
    /// carries <see cref="ImportedModel.AnimationUnsupportedReason"/> and can
    /// never be animated. Positions and normalized normals cross the
    /// <see cref="RiseOfLegendsCoordinates"/> Y-reflection boundary; the
    /// (0, 0, 1) fallback is unaffected by it. Bounds follow from the
    /// converted positions. Triangle winding flips with the reflection: the
    /// second and third index of every triangle swap, which keeps the
    /// geometric normal agreeing with the stored normals, and stored UVs
    /// import once as (u, 1 - v).
    /// </summary>
    private ImportedMesh BuildMesh(
        string modelPath,
        Bh3LegendsFile file,
        ImportedTextureBinding? baseColorBinding,
        ImportedTextureBinding? normalBinding,
        string? unitKey,
        out string? animationUnsupportedReason)
    {
        var source = file.Mesh;
        var renderVertices = source.RenderVertexCount;

        var boneOfEntry = new int[source.SkinEntryCount];
        foreach (var bone in file.Bones)
        {
            for (var i = bone.VertexStart; i < bone.VertexStart + bone.VertexCount; i++)
            {
                boneOfEntry[i] = bone.Index;
            }
        }

        var references = source.SkinVertexReferences.Span;
        var weights = source.SkinWeights.Span;
        var dominant = new int[renderVertices];
        var dominantWeight = new float[renderVertices];
        for (var entry = 0; entry < source.SkinEntryCount; entry++)
        {
            var renderVertex = (int)references[entry];
            var weight = weights[entry];
            // The strict comparison keeps the lowest entry index on weight ties.
            if (weight > dominantWeight[renderVertex])
            {
                dominantWeight[renderVertex] = weight;
                dominant[renderVertex] = entry;
            }
        }

        var influences = RiseOfLegendsSkinInfluences.Compute(file);
        for (var renderVertex = 0; renderVertex < renderVertices; renderVertex++)
        {
            if (influences[renderVertex] is null)
            {
                // Unreachable behind the reader's per-render-vertex sum and
                // reference validation; guarded so no zero sum normalizes.
                Add(ExternalImportStatus.Failed, SkinWeightSumInvalidReason, modelPath, unitKey, $"render vertex {renderVertex}");
                throw new BigHugeGamesMalformedException(
                    SkinWeightSumInvalidReason,
                    $"Rise of Legends render vertex {renderVertex} of '{modelPath}' (unit '{unitKey ?? "<unbound>"}') has no positive skin weight.");
            }
        }

        var maximumInfluences = 0;
        var overLimitVertices = 0;
        foreach (var aggregate in influences)
        {
            if (aggregate is null)
            {
                continue;
            }

            if (aggregate.Count > maximumInfluences)
            {
                maximumInfluences = aggregate.Count;
            }

            if (aggregate.Count > MaximumBoneInfluences)
            {
                overLimitVertices++;
            }
        }

        // Above the blend limit the model is static only: no refusal, no
        // truncation, no partial blending, the group 2 rigid path for every
        // vertex, and one classified diagnostic beside the successful import.
        var staticOnly = maximumInfluences > MaximumBoneInfluences;
        animationUnsupportedReason = staticOnly ? SkinInfluencesStaticOnlyReason : null;
        if (staticOnly)
        {
            Add(
                ExternalImportStatus.ImportedWithDiagnostics,
                SkinInfluencesStaticOnlyReason,
                modelPath,
                unitKey,
                $"render vertices {overLimitVertices.ToString(CultureInfo.InvariantCulture)}, maximum bones {maximumInfluences.ToString(CultureInfo.InvariantCulture)}");
        }

        var positions = source.Positions.Span;
        var normals = source.Normals.Span;
        var vertices = new ImportedVertex[renderVertices];
        var xyz = new Vector3[renderVertices];
        var fallbackCount = 0;
        for (var renderVertex = 0; renderVertex < renderVertices; renderVertex++)
        {
            var entry = dominant[renderVertex];
            var position = RiseOfLegendsCoordinates.TransformPosition(positions[entry]);
            var normal = normals[entry];
            if (!IsUsableNormal(normal))
            {
                normal = Vector3.UnitZ;
                fallbackCount++;
            }
            else
            {
                normal = RiseOfLegendsCoordinates.TransformPosition(Vector3.Normalize(normal));
            }

            if (staticOnly)
            {
                // Group 2's rigid bind: the dominant entry's owning bone with
                // weight 1 and no other slots.
                vertices[renderVertex] = new ImportedVertex(
                    position,
                    normal,
                    boneIndex0: (uint)boneOfEntry[entry],
                    boneIndex1: 0u,
                    boneIndex2: 0u,
                    boneIndex3: 0u,
                    boneWeight0: 1f,
                    boneWeight1: 0f,
                    boneWeight2: 0f,
                    boneWeight3: 0f);
            }
            else
            {
                var pairs = influences[renderVertex]!.ToArray();
                // Descending weight, ties to the lowest bone index: bone indices
                // are unique per vertex, so the comparison is total and stable.
                Array.Sort(pairs, (a, b) => a.Value != b.Value ? b.Value.CompareTo(a.Value) : a.Key.CompareTo(b.Key));
                var total = 0f;
                foreach (var pair in pairs)
                {
                    total += pair.Value;
                }

                vertices[renderVertex] = new ImportedVertex(
                    position,
                    normal,
                    boneIndex0: pairs[0].Key,
                    boneIndex1: pairs.Length > 1 ? pairs[1].Key : 0u,
                    boneIndex2: pairs.Length > 2 ? pairs[2].Key : 0u,
                    boneIndex3: pairs.Length > 3 ? pairs[3].Key : 0u,
                    boneWeight0: pairs[0].Value / total,
                    boneWeight1: pairs.Length > 1 ? pairs[1].Value / total : 0f,
                    boneWeight2: pairs.Length > 2 ? pairs[2].Value / total : 0f,
                    boneWeight3: pairs.Length > 3 ? pairs[3].Value / total : 0f);
            }

            xyz[renderVertex] = position;
        }

        if (fallbackCount > 0)
        {
            Add(
                ExternalImportStatus.ImportedWithDiagnostics,
                NormalDegenerateReason,
                modelPath,
                unitKey,
                $"count {fallbackCount.ToString(CultureInfo.InvariantCulture)}");
        }

        var indices = source.Indices.ToArray();
        RiseOfLegendsCoordinates.TransformIndices(indices);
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
            materials: [BuildMaterial(baseColorBinding, normalBinding)],
            meshParts: [part]);
    }

    private static bool IsUsableNormal(Vector3 normal)
    {
        return float.IsFinite(normal.X) && float.IsFinite(normal.Y) && float.IsFinite(normal.Z)
            && normal.LengthSquared() >= MinimumNormalLength * MinimumNormalLength;
    }

    /// <summary>
    /// Stored BH3 uv to the engine convention: <c>(u, 1 - v)</c>, verified by
    /// overlaying the Assassin head triangles on the texture atlas, the same
    /// orientation the RoN importer uses. Applied once here; the reader's raw
    /// array is unchanged.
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
    /// Metallic 0 and roughness 1: Rise of Legends unit materials carry no
    /// metallic response, so the payload pins the dielectric default. Opaque,
    /// single sided; the team color is baked into the embedded base color, so
    /// no shader input is missing.
    /// </summary>
    private static ImportedMaterial BuildMaterial(ImportedTextureBinding? baseColorBinding, ImportedTextureBinding? normalBinding)
    {
        var payload = new ImportedPbrMetallicRoughness(
            baseColorTexture: baseColorBinding,
            metallicFactor: 0f,
            roughnessFactor: 1f,
            normalTexture: normalBinding,
            alphaMode: ImportedAlphaMode.Opaque,
            doubleSided: false);

        return ImportedMaterial.CreatePbrMetallicRoughness(payload);
    }

    /// <summary>
    /// Decodes the diffuse map and embeds it as a PNG, with the team color
    /// baked when a usable team map with a non-empty mask is present. A
    /// missing or undecodable texture adds its reason and drops only the map:
    /// an empty mask binds the diffuse directly under
    /// <see cref="TeamColorMaskEmptyReason"/>, and the normal map binds per
    /// its header classification in <see cref="BuildNormalBinding"/>.
    /// </summary>
    private ImportedTextureBinding? BuildBaseColorBinding(
        IReadOnlyList<RiseOfLegendsUnitTexture>? textures,
        AssetImportContext context,
        string? unitKey,
        string textureMissingReason)
    {
        var diffuse = FindTexture(textures, RiseOfLegendsTextures.DiffuseMapRole);
        if (diffuse is null)
        {
            return null;
        }

        var diffuseTexture = DecodeTexture(diffuse.Path, context, unitKey, textureMissingReason);
        if (diffuseTexture is null)
        {
            return null;
        }

        var pixels = diffuseTexture.RgbaPixels.ToArray();
        var width = diffuseTexture.Width;
        var height = diffuseTexture.Height;

        var teamMap = FindTexture(textures, RiseOfLegendsTextures.TeamColorMapRole);
        if (teamMap is not null)
        {
            var teamTexture = DecodeTexture(teamMap.Path, context, unitKey, textureMissingReason);
            if (teamTexture is not null)
            {
                if (RiseOfLegendsTextures.TeamColorMaskIsEmpty(teamTexture))
                {
                    Add(
                        ExternalImportStatus.ImportedWithDiagnostics,
                        TeamColorMaskEmptyReason,
                        teamMap.Path,
                        unitKey);
                }
                else
                {
                    pixels = RiseOfLegendsTextures.CompositeTeamColor(diffuseTexture, teamTexture, _teamColor);
                }
            }
        }

        var png = RiseOfLegendsTextures.EncodePng(width, height, pixels);
        return new ImportedTextureBinding(
            ImportedImageSource.CreateEmbeddedBytes(png, EmbeddedImageMimeType, diffuse.Path),
            uvSet: 0,
            new ImportedSampler(),
            ImportedTextureRole.BaseColor);
    }

    /// <summary>
    /// Binds the normal map per its DDS header: a DXT payload keeps the
    /// virtual path for the shared decoder; an uncompressed 32-bit payload
    /// decodes here and embeds as a PNG, because the shared decoder cannot
    /// decode that layout and a blind virtual path would crash
    /// materialization; any other or corrupt payload reports
    /// texture_unsupported / texture_malformed and drops the map.
    /// </summary>
    private ImportedTextureBinding? BuildNormalBinding(
        IReadOnlyList<RiseOfLegendsUnitTexture>? textures,
        AssetImportContext context,
        string? unitKey,
        string textureMissingReason)
    {
        var normal = FindTexture(textures, RiseOfLegendsTextures.NormalMapRole);
        if (normal is null)
        {
            return null;
        }

        var entry = context.FileSystem.GetFile(normal.Path);
        if (entry is null)
        {
            Add(ExternalImportStatus.ImportedWithDiagnostics, textureMissingReason, normal.Path, unitKey);
            return null;
        }

        // Install and pack entry streams are not trusted to be seekable; buffer before the header read.
        using var stream = entry.Open();
        using var buffered = new MemoryStream();
        stream.CopyTo(buffered);
        var payload = buffered.ToArray();
        switch (RiseOfLegendsTextures.ClassifyHeader(payload))
        {
            case LegendsTextureHeader.Compressed:
                return new ImportedTextureBinding(
                    ImportedImageSource.CreateVirtualPath(normal.Path),
                    uvSet: 0,
                    new ImportedSampler(),
                    ImportedTextureRole.Normal);
            case LegendsTextureHeader.Uncompressed32:
                return BindDecodedNormal(normal.Path, payload, unitKey);
            case LegendsTextureHeader.Malformed:
                Add(ExternalImportStatus.Failed, TextureMalformedReason, normal.Path, unitKey);
                return null;
            default:
                Add(ExternalImportStatus.Unsupported, TextureUnsupportedReason, normal.Path, unitKey);
                return null;
        }
    }

    /// <summary>Decodes the uncompressed normal map and embeds it as a PNG; decode failures drop the map.</summary>
    private ImportedTextureBinding? BindDecodedNormal(string texturePath, byte[] payload, string? unitKey)
    {
        try
        {
            var texture = RiseOfLegendsTextures.Decode(new MemoryStream(payload));
            var png = RiseOfLegendsTextures.EncodePng(texture.Width, texture.Height, texture.RgbaPixels);
            return new ImportedTextureBinding(
                ImportedImageSource.CreateEmbeddedBytes(png, EmbeddedImageMimeType, texturePath),
                uvSet: 0,
                new ImportedSampler(),
                ImportedTextureRole.Normal);
        }
        catch (NotSupportedException)
        {
            Add(ExternalImportStatus.Unsupported, TextureUnsupportedReason, texturePath, unitKey);
            return null;
        }
        catch (InvalidDataException)
        {
            Add(ExternalImportStatus.Failed, TextureMalformedReason, texturePath, unitKey);
            return null;
        }
    }

    /// <summary>Decodes one texture payload; missing or undecodable files report and return null.</summary>
    private LegendsDecodedTexture? DecodeTexture(string texturePath, AssetImportContext context, string? unitKey, string textureMissingReason)
    {
        var entry = context.FileSystem.GetFile(texturePath);
        if (entry is null)
        {
            Add(ExternalImportStatus.ImportedWithDiagnostics, textureMissingReason, texturePath, unitKey);
            return null;
        }

        using var stream = entry.Open();
        using var buffered = new MemoryStream();
        stream.CopyTo(buffered);
        buffered.Position = 0;
        try
        {
            return RiseOfLegendsTextures.Decode(buffered);
        }
        catch (NotSupportedException)
        {
            Add(ExternalImportStatus.Unsupported, TextureUnsupportedReason, texturePath, unitKey);
            return null;
        }
        catch (InvalidDataException)
        {
            Add(ExternalImportStatus.Failed, TextureMalformedReason, texturePath, unitKey);
            return null;
        }
    }

    private static RiseOfLegendsUnitTexture? FindTexture(IReadOnlyList<RiseOfLegendsUnitTexture>? textures, string role)
    {
        return textures?.FirstOrDefault(texture => texture.Role == role);
    }

    private void Add(ExternalImportStatus status, string reason, string path, string? unitKey = null, string? slot = null)
    {
        _diagnostics?.Add(status, reason, path, unitKey, slot);
    }
}

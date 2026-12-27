#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using Panopticon.Content.Importing.Shogun2;
using Panopticon.FileFormats.Pack;
using Panopticon.IO;
using Panopticon.Mathematics;

namespace Panopticon.Content.Importing.ThreeKingdoms;

/// <summary>Imports static model parts from THREE KINGDOMS wsmodel and RMV2 files.</summary>
internal sealed class ThreeKingdomsModelImporter : IModelImporter
{
    public const string FormatId = "RMV2_3K";

    private const int MaxVertices = ushort.MaxValue;
    private readonly ExternalImportDiagnostics? _diagnostics;

    public ThreeKingdomsModelImporter(ExternalImportDiagnostics? diagnostics)
    {
        _diagnostics = diagnostics;
    }

    public string Id => FormatId;

    public ImportedModel? ImportModel(string name, AssetImportContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        string normalizedName = Normalize(name);
        bool isWsModel = normalizedName.EndsWith(".wsmodel", StringComparison.OrdinalIgnoreCase);
        bool isRigidModel = normalizedName.EndsWith(".rigid_model_v2", StringComparison.OrdinalIgnoreCase);
        if (!isWsModel && !isRigidModel)
        {
            return null;
        }

        FileSystemEntry? entry = context.FileSystem.GetFile(normalizedName);
        if (entry is null)
        {
            return null;
        }

        ThreeKingdomsRmv2File modelFile;
        if (isWsModel)
        {
            ThreeKingdomsWsModelFile wrapper = ReadWsModel(entry, normalizedName);
            FileSystemEntry? geometryEntry = context.FileSystem.GetFile(wrapper.GeometryPath);
            if (geometryEntry is null)
            {
                throw new InvalidDataException(
                    $"THREE KINGDOMS wsmodel '{normalizedName}' references missing geometry '{wrapper.GeometryPath}'.");
            }

            modelFile = ReadRmv2(geometryEntry, wrapper.GeometryPath);
            return ImportLodZero(normalizedName, modelFile, context, wrapper.Materials);
        }

        modelFile = ReadRmv2(entry, normalizedName);
        return ImportLodZero(normalizedName, modelFile, context, null);
    }

    public ImportedSkeleton? ImportSkeleton(string name, AssetImportContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return ThreeKingdomsSkeletonImporter.TryImport(name, context);
    }

    private ImportedModel ImportLodZero(
        string modelPath,
        ThreeKingdomsRmv2File modelFile,
        AssetImportContext context,
        IReadOnlyList<ThreeKingdomsWsModelMaterial>? wrapperMaterials)
    {
        if (modelFile.Lods.Count == 0)
        {
            throw new NotSupportedException($"THREE KINGDOMS RMV2 '{modelPath}' has no LODs.");
        }

        IReadOnlyList<ThreeKingdomsRmv2Mesh> meshes = modelFile.Lods[0].Meshes;
        var selectedMeshes = new List<(int Index, ThreeKingdomsRmv2Mesh Mesh)>();
        var skippedReasons = new List<string>();
        for (int meshIndex = 0; meshIndex < meshes.Count; meshIndex++)
        {
            ThreeKingdomsRmv2Mesh mesh = meshes[meshIndex];
            if (!mesh.IsSupportedLayout)
            {
                string reason =
                    $"mesh {meshIndex}, material type {mesh.MaterialType}, vertex format {mesh.VertexFormat}, stride {mesh.Stride}";
                Warn(
                    "unsupported_mesh_layout",
                    modelPath,
                    reason);
                skippedReasons.Add(reason);
                continue;
            }

            if (mesh.VertexCount == 0 || mesh.IndexCount == 0)
            {
                string reason = $"mesh {meshIndex} has no geometry";
                Warn("mesh_has_no_geometry", modelPath, $"mesh {meshIndex}");
                skippedReasons.Add(reason);
                continue;
            }

            if (mesh.VertexCount > MaxVertices)
            {
                throw new NotSupportedException(
                    $"THREE KINGDOMS RMV2 '{modelPath}' mesh {meshIndex} has {mesh.VertexCount} vertices; " +
                    $"the runtime index format allows at most {MaxVertices}.");
            }

            selectedMeshes.Add((meshIndex, mesh));
        }

        if (selectedMeshes.Count == 0)
        {
            string reasons = skippedReasons.Count > 0
                ? string.Join("; ", skippedReasons)
                : "LOD 0 has no meshes";
            throw new NotSupportedException(
                $"THREE KINGDOMS RMV2 '{modelPath}' has no importable LOD 0 mesh: {reasons}");
        }

        ImportedSkeleton skeleton = CreateDefaultSkeleton();
        ImportedSkeletonOrigin skeletonOrigin = ImportedSkeletonOrigin.Default;
        if (selectedMeshes.Exists(selected => IsWeighted(selected.Mesh)))
        {
            skeleton = ResolveRequiredSkeleton(modelPath, modelFile.SkeletonName, context);
            skeletonOrigin = ImportedSkeletonOrigin.Referenced;
            foreach ((int meshIndex, ThreeKingdomsRmv2Mesh mesh) in selectedMeshes)
            {
                if (IsWeighted(mesh))
                {
                    ValidateInfluences(modelPath, meshIndex, mesh, skeleton.Bones.Count);
                }
            }
        }

        var subObjects = new List<ImportedSubObject>(selectedMeshes.Count);
        foreach ((int meshIndex, ThreeKingdomsRmv2Mesh mesh) in selectedMeshes)
        {
            ImportedMaterial? material = ResolveMaterial(modelPath, meshIndex, mesh, wrapperMaterials, context);
            if (material is null)
            {
                // A named diagnostic was already recorded. The mesh is omitted rather than given another group's material.
                continue;
            }

            subObjects.Add(BuildSubObject(modelPath, meshIndex, mesh, material));
        }

        return new ImportedModel(
            modelPath,
            skeleton,
            subObjects,
            skeletonOrigin,
            context.EnabledFeatureGates);
    }

    /// <summary>Format 3 and 4 meshes carry bone influences; format 0 meshes are static.</summary>
    private static bool IsWeighted(ThreeKingdomsRmv2Mesh mesh)
    {
        return mesh.VertexFormat is 3 or 4;
    }

    private static ImportedSkeleton ResolveRequiredSkeleton(string modelPath, string skeletonName, AssetImportContext context)
    {
        if (string.IsNullOrWhiteSpace(skeletonName))
        {
            throw new InvalidDataException(
                $"THREE KINGDOMS RMV2 '{modelPath}' has weighted LOD 0 meshes but an empty skeleton name.");
        }

        ImportedSkeleton? skeleton = ThreeKingdomsSkeletonImporter.TryImport(skeletonName, context);
        if (skeleton is null)
        {
            throw new InvalidDataException(
                $"THREE KINGDOMS RMV2 '{modelPath}' has weighted LOD 0 meshes and requires skeleton '{skeletonName}' " +
                $"at '{ThreeKingdomsSkeletonImporter.SkeletonPath(skeletonName)}', which is missing.");
        }

        return skeleton;
    }

    private static void ValidateInfluences(string modelPath, int meshIndex, ThreeKingdomsRmv2Mesh mesh, int boneCount)
    {
        for (int vertexIndex = 0; vertexIndex < mesh.Vertices.Count; vertexIndex++)
        {
            IReadOnlyList<byte> influences = mesh.Vertices[vertexIndex].BoneIndices;
            for (int slot = 0; slot < influences.Count; slot++)
            {
                if (influences[slot] >= boneCount)
                {
                    throw new InvalidDataException(
                        $"THREE KINGDOMS RMV2 '{modelPath}' LOD 0 mesh {meshIndex} '{mesh.ModelName}' vertex {vertexIndex} " +
                        $"influence slot {slot} selects bone {influences[slot]}, but the skeleton has {boneCount} bones.");
                }
            }
        }
    }

    private ImportedMaterial? ResolveMaterial(
        string modelPath,
        int meshIndex,
        ThreeKingdomsRmv2Mesh mesh,
        IReadOnlyList<ThreeKingdomsWsModelMaterial>? wrapperMaterials,
        AssetImportContext context)
    {
        if (wrapperMaterials is not null)
        {
            ThreeKingdomsWsModelMaterial? reference = null;
            foreach (ThreeKingdomsWsModelMaterial candidate in wrapperMaterials)
            {
                if (candidate.PartIndex == meshIndex && candidate.LodIndex == 0)
                {
                    reference = candidate;
                    break;
                }
            }

            if (reference is null)
            {
                Warn("wsmodel_material_missing", modelPath, $"mesh {meshIndex} has no LOD 0 material reference");
            }
            else
            {
                string materialPath = Normalize(reference.Path);
                if (materialPath.EndsWith(".xml.matgroup", StringComparison.OrdinalIgnoreCase))
                {
                    return ResolveMatGroupMaterial(modelPath, meshIndex, mesh, materialPath, context);
                }

                FileSystemEntry? materialEntry = context.FileSystem.GetFile(materialPath);
                if (materialEntry is null)
                {
                    Warn("wsmodel_material_file_missing", modelPath, $"mesh {meshIndex} references '{materialPath}'");
                }
                else
                {
                    ThreeKingdomsMaterialFile materialFile = ReadMaterial(materialEntry, materialPath);
                    return ThreeKingdomsMaterialConverter.Convert(
                        materialFile.Name,
                        materialFile.Shader,
                        materialFile.Textures,
                        context.FileSystem,
                        _diagnostics,
                        modelPath);
                }
            }
        }

        Dictionary<string, string> embeddedTextures = ThreeKingdomsMaterialConverter.EmbeddedTextures(mesh);
        return ThreeKingdomsMaterialConverter.Convert(
            mesh.ModelName,
            mesh.ShaderName,
            embeddedTextures,
            context.FileSystem,
            _diagnostics,
            modelPath);
    }

    /// <summary>
    /// Resolves a matgroup wrapper through <see cref="ThreeKingdomsMaterialGroupFile.Select"/> (inferred flag rule). A missing
    /// wrapper, no candidate, ambiguity, or a missing target records a named diagnostic and returns null. Another group is
    /// never substituted.
    /// </summary>
    private ImportedMaterial? ResolveMatGroupMaterial(
        string modelPath,
        int meshIndex,
        ThreeKingdomsRmv2Mesh mesh,
        string groupPath,
        AssetImportContext context)
    {
        FileSystemEntry? groupEntry = context.FileSystem.GetFile(groupPath);
        if (groupEntry is null)
        {
            Warn("matgroup_file_missing", modelPath, $"mesh {meshIndex} references '{groupPath}'");
            return null;
        }

        ThreeKingdomsMaterialGroupFile groups = ReadMatGroup(groupEntry, groupPath);
        string? boneFlag = mesh.VertexFormat switch
        {
            4 => ThreeKingdomsMaterialGroupFile.FourBonesFlag,
            3 => ThreeKingdomsMaterialGroupFile.TwoBonesFlag,
            _ => null,
        };
        ThreeKingdomsMaterialGroupChoice choice = groups.Select(
            boneFlag,
            target => context.FileSystem.GetFile(target) is not null);
        string detail =
            $"mesh {meshIndex} '{mesh.ModelName}' (vertex format {mesh.VertexFormat}, bone flag '{boneFlag ?? "none"}') in '{groupPath}'";
        switch (choice.Outcome)
        {
            case ThreeKingdomsMaterialGroupOutcome.Selected:
                FileSystemEntry materialEntry = context.FileSystem.GetFile(choice.Path!)!;
                ThreeKingdomsMaterialFile materialFile = ReadMaterial(materialEntry, choice.Path!);
                return ThreeKingdomsMaterialConverter.Convert(
                    materialFile.Name,
                    materialFile.Shader,
                    materialFile.Textures,
                    context.FileSystem,
                    _diagnostics,
                    modelPath);
            case ThreeKingdomsMaterialGroupOutcome.NoCandidate:
                Warn("matgroup_no_candidate", modelPath, detail);
                return null;
            case ThreeKingdomsMaterialGroupOutcome.Ambiguous:
                Warn("matgroup_ambiguous", modelPath, $"{detail}: {choice.Candidates.Count} candidate groups name several targets");
                return null;
            default:
                Warn("matgroup_target_missing", modelPath, $"{detail}: target '{choice.Path}' is not mounted");
                return null;
        }
    }

    private static ThreeKingdomsMaterialGroupFile ReadMatGroup(FileSystemEntry entry, string path)
    {
        using Stream stream = entry.Open();
        return ThreeKingdomsMaterialGroupFile.Read(stream, path);
    }

    /// <summary>
    /// Four slots are always filled. Two-influence format 3 vertices leave slots 2 and 3 at index 0, weight 0.
    /// Secondary geometry stays null because the source stores one position per vertex.
    /// </summary>
    private static ImportedVertex CreateSkinnedVertex(
        ThreeKingdomsRmv2Vertex source,
        Vector3 position,
        Vector3 normal,
        Vector3 tangent,
        Vector3 binormal)
    {
        var indices = new uint[4];
        var weights = new float[4];
        for (int slot = 0; slot < source.BoneIndices.Count; slot++)
        {
            indices[slot] = source.BoneIndices[slot];
            weights[slot] = source.BoneWeights[slot];
        }

        return new ImportedVertex(
            position,
            normal,
            tangent: tangent,
            binormal: binormal,
            boneIndex0: indices[0],
            boneIndex1: indices[1],
            boneIndex2: indices[2],
            boneIndex3: indices[3],
            boneWeight0: weights[0],
            boneWeight1: weights[1],
            boneWeight2: weights[2],
            boneWeight3: weights[3]);
    }

    private static ImportedSubObject BuildSubObject(
        string modelPath,
        int meshIndex,
        ThreeKingdomsRmv2Mesh mesh,
        ImportedMaterial material)
    {
        bool skinned = IsWeighted(mesh);
        var positions = new Vector3[mesh.Vertices.Count];
        var vertices = new ImportedVertex[mesh.Vertices.Count];
        for (int index = 0; index < mesh.Vertices.Count; index++)
        {
            ThreeKingdomsRmv2Vertex source = mesh.Vertices[index];
            positions[index] = Shogun2AxisSystem.ToEnginePosition(source.Position + mesh.Pivot);
            Vector3 normal = Rmv2ModelImporter.NormalizeOrUp(
                Shogun2AxisSystem.ToEngineDirection(source.Normal));
            Vector3 tangent = Shogun2AxisSystem.ToEngineDirection(source.Tangent);
            Vector3 binormal = Shogun2AxisSystem.ToEngineDirection(source.Bitangent);
            vertices[index] = skinned
                ? CreateSkinnedVertex(source, positions[index], normal, tangent, binormal)
                : new ImportedVertex(positions[index], normal, tangent: tangent, binormal: binormal);
        }

        ushort[] indices = Rmv2ModelImporter.ConvertIndices(mesh.Indices);
        AxisAlignedBoundingBox bounds = AxisAlignedBoundingBox.CreateFromPoints(positions);
        Vector3 center = (bounds.Min + bounds.Max) / 2.0f;
        var sphere = new BoundingSphere(center, Vector3.Distance(center, bounds.Max));
        Vector2[] textureCoordinates0 = ConvertTextureCoordinates(mesh, false);
        Vector2[]? textureCoordinates1 = mesh.VertexFormat == 0
            ? ConvertTextureCoordinates(mesh, true)
            : null;
        var part = new ImportedMeshPart(
            textureCoordinates0,
            textureCoordinates1,
            startIndex: 0,
            indexCount: (uint)indices.Length,
            blendEnabled: false,
            materialIndex: 0);
        var importedMesh = new ImportedMesh(
            vertices,
            indices,
            bounds,
            sphere,
            hidden: false,
            cameraOriented: false,
            hasHouseColor: false,
            isSkinned: skinned,
            materials: [material],
            meshParts: [part]);

        return new ImportedSubObject(
            $"{modelPath}.{meshIndex}.{mesh.ModelName}",
            mesh.ModelName,
            0,
            importedMesh);
    }

    private static Vector2[] ConvertTextureCoordinates(ThreeKingdomsRmv2Mesh mesh, bool secondSet)
    {
        var coordinates = new Vector2[mesh.Vertices.Count];
        for (int index = 0; index < coordinates.Length; index++)
        {
            Vector2 source = secondSet
                ? mesh.Vertices[index].TextureCoordinates1 ?? Vector2.Zero
                : mesh.Vertices[index].TextureCoordinates0;
            coordinates[index] = Rmv2ModelImporter.ToEngineUv(source);
        }

        return coordinates;
    }

    private static ThreeKingdomsWsModelFile ReadWsModel(FileSystemEntry entry, string path)
    {
        using Stream stream = entry.Open();
        return ThreeKingdomsWsModelFile.Read(stream, path);
    }

    private static ThreeKingdomsRmv2File ReadRmv2(FileSystemEntry entry, string path)
    {
        using Stream stream = entry.Open();
        return ThreeKingdomsRmv2File.Read(stream, path);
    }

    private static ThreeKingdomsMaterialFile ReadMaterial(FileSystemEntry entry, string path)
    {
        using Stream stream = entry.Open();
        return ThreeKingdomsMaterialFile.Read(stream, path);
    }

    private void Warn(string reason, string path, string detail)
    {
        _diagnostics?.Add(
            ExternalImportStatus.ImportedWithDiagnostics,
            $"{reason}: {detail}",
            path);
    }

    private static string Normalize(string path)
    {
        return path.Replace('\\', '/').Trim();
    }

    private static ImportedSkeleton CreateDefaultSkeleton()
    {
        return new ImportedSkeleton(
            "[Default]",
            [new ImportedBone(string.Empty, parentIndex: -1, Vector3.Zero, Quaternion.Identity)]);
    }
}

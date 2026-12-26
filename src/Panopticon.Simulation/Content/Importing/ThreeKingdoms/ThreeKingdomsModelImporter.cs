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
        return null;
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

        var subObjects = new List<ImportedSubObject>(selectedMeshes.Count);
        foreach ((int meshIndex, ThreeKingdomsRmv2Mesh mesh) in selectedMeshes)
        {
            ImportedMaterial material = ResolveMaterial(modelPath, meshIndex, mesh, wrapperMaterials, context);
            subObjects.Add(BuildSubObject(modelPath, meshIndex, mesh, material));
        }

        return new ImportedModel(
            modelPath,
            CreateDefaultSkeleton(),
            subObjects,
            ImportedSkeletonOrigin.Default,
            context.EnabledFeatureGates);
    }

    private ImportedMaterial ResolveMaterial(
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

    private static ImportedSubObject BuildSubObject(
        string modelPath,
        int meshIndex,
        ThreeKingdomsRmv2Mesh mesh,
        ImportedMaterial material)
    {
        var positions = new Vector3[mesh.Vertices.Count];
        var vertices = new ImportedVertex[mesh.Vertices.Count];
        for (int index = 0; index < mesh.Vertices.Count; index++)
        {
            ThreeKingdomsRmv2Vertex source = mesh.Vertices[index];
            positions[index] = Shogun2AxisSystem.ToEnginePosition(source.Position + mesh.Pivot);
            Vector3 normal = Rmv2ModelImporter.NormalizeOrUp(
                Shogun2AxisSystem.ToEngineDirection(source.Normal));
            vertices[index] = new ImportedVertex(
                positions[index],
                normal,
                tangent: Shogun2AxisSystem.ToEngineDirection(source.Tangent),
                binormal: Shogun2AxisSystem.ToEngineDirection(source.Bitangent));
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
            isSkinned: false,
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

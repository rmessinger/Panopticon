#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Panopticon.Content.Importing.Shogun2;
using Panopticon.FileFormats.Pack;
using Panopticon.IO;
using Panopticon.Mathematics;

namespace Panopticon.Content.Importing.Warscape;

/// <summary>
/// Static importer for legacy EMPIRE and NAPOLEON <c>.variant_weighted_mesh</c> files. Each part becomes one skinned
/// sub-object under the reference skeleton chosen by <see cref="WarscapeWeightedSkeletonFit"/>. Each equipment record
/// becomes one hidden static sub-object, because its attachment is not established. Ships are out of scope.
/// </summary>
internal sealed class WarscapeWeightedModelImporter : IModelImporter
{
    public const string FormatId = "WARSCAPE_WEIGHTED";

    private const string ShipPathSegment = "campaignpieces/";
    private const string ShipNameMarker = "ship";
    private const string ShipMessage = "ship content is out of scope";
    private const int MaxVertices = ushort.MaxValue;
    private const float AlphaCutoff = 0.5f;

    private readonly ExternalImportDiagnostics? _diagnostics;
    private readonly WarscapeTextureResolver _resolver = new();
    private readonly IReadOnlyList<WarscapeWeightedReference>? _references;

    public WarscapeWeightedModelImporter(ExternalImportDiagnostics? diagnostics)
        : this(diagnostics, references: null)
    {
    }

    /// <param name="references">Reference skeletons to fit against. Null loads them from the file system.</param>
    internal WarscapeWeightedModelImporter(ExternalImportDiagnostics? diagnostics, IReadOnlyList<WarscapeWeightedReference>? references)
    {
        _diagnostics = diagnostics;
        _references = references;
    }

    public string Id => FormatId;

    public ImportedModel? ImportModel(string name, AssetImportContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        string path = Normalize(name);
        if (IsShip(path))
        {
            throw new NotSupportedException(ShipMessage);
        }

        FileSystemEntry? entry = context.FileSystem.GetFile(path);
        if (entry is null)
        {
            return null;
        }

        WarscapeWeightedMeshFile file = ReadFile(entry, path);
        return BuildModel(path, file, context);
    }

    /// <summary>Weighted meshes name their skeleton by fit, through <see cref="ImportModel"/>. Returns null.</summary>
    public ImportedSkeleton? ImportSkeleton(string name, AssetImportContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return null;
    }

    private ImportedModel BuildModel(string path, WarscapeWeightedMeshFile file, AssetImportContext context)
    {
        // Every count is checked before any diagnostic is written, so a failing file records nothing.
        ValidateVertexCounts(path, file);

        IReadOnlyList<WarscapeWeightedReference> references = _references ?? WarscapeWeightedReferences.For(context.FileSystem);
        WarscapeWeightedReference? reference = WarscapeWeightedSkeletonFit.Choose(path, file, references);

        var subObjects = new List<ImportedSubObject>();
        if (reference is not null)
        {
            AddParts(path, file, reference, context, subObjects);
        }

        WarscapeWeightedEquipmentMesh.AddRecords(path, file.Equipment, context, _resolver, _diagnostics, subObjects);

        if (subObjects.Count == 0)
        {
            throw new NotSupportedException($"WEIGHTED '{path}' has no geometry.");
        }

        return new ImportedModel(
            path,
            reference?.Skeleton ?? CreateDefaultSkeleton(),
            subObjects,
            reference is null ? ImportedSkeletonOrigin.Default : ImportedSkeletonOrigin.Referenced,
            context.EnabledFeatureGates);
    }

    private void AddParts(
        string path,
        WarscapeWeightedMeshFile file,
        WarscapeWeightedReference reference,
        AssetImportContext context,
        List<ImportedSubObject> subObjects)
    {
        WarscapeWeightedTextureBinding? textures = null;
        int reducedVertices = 0;
        float maxDropped = 0;
        for (int partIndex = 0; partIndex < file.Parts.Count; partIndex++)
        {
            WarscapeWeightedPart part = file.Parts[partIndex];
            if (part.Vertices.Count == 0 || part.Indices.Count == 0)
            {
                Warn(path, "part_has_no_geometry", $"part {partIndex} '{part.Name}'");
                continue;
            }

            textures ??= WarscapeWeightedTextures.Bind(context.FileSystem, _resolver, path, _diagnostics);
            ImportedMaterial material = CreateMaterial(textures);
            var positions = new Vector3[part.Vertices.Count];
            var vertices = new ImportedVertex[part.Vertices.Count];
            var uvs = new Vector2[part.Vertices.Count];
            for (int vertexIndex = 0; vertexIndex < part.Vertices.Count; vertexIndex++)
            {
                WarscapeWeightedVertex source = part.Vertices[vertexIndex];
                WarscapeWeightedBindVertex bind = WarscapeWeightedBindGeometry.Bind(source.Influences, reference.SourceWorlds);
                WarscapeWeightedSlots slots = WarscapeWeightedInfluenceReducer.Reduce(
                    path, part.Name, vertexIndex, source.Influences, reference.BoneCount);
                if (slots.DroppedWeight > 0)
                {
                    reducedVertices++;
                    maxDropped = MathF.Max(maxDropped, slots.DroppedWeight);
                }

                Vector3 position = Shogun2AxisSystem.ToEnginePosition(bind.Position);
                Vector3 normal = Rmv2ModelImporter.NormalizeOrUp(Shogun2AxisSystem.ToEngineDirection(bind.Normal));
                // The stored tangent (VectorA) and binormal (VectorB) are one local-space vector each. Every influence
                // transforms it with its own bone and the results are blended by the influence weights, as the shipped
                // weighted.fx does for the stored frame.
                Vector3 tangent = WarscapeWeightedBindGeometry.BindDirection(source.VectorA, source.Influences, reference.SourceWorlds);
                Vector3 binormal = WarscapeWeightedBindGeometry.BindDirection(source.VectorB, source.Influences, reference.SourceWorlds);
                positions[vertexIndex] = position;
                vertices[vertexIndex] = new ImportedVertex(
                    position,
                    normal,
                    tangent: tangent,
                    binormal: binormal,
                    boneIndex0: slots.Joints[0],
                    boneIndex1: slots.Joints[1],
                    boneIndex2: slots.Joints[2],
                    boneIndex3: slots.Joints[3],
                    boneWeight0: slots.Weights[0],
                    boneWeight1: slots.Weights[1],
                    boneWeight2: slots.Weights[2],
                    boneWeight3: slots.Weights[3]);
                uvs[vertexIndex] = Rmv2ModelImporter.ToEngineUv(source.TextureCoordinates);
            }

            ushort[] indices = Rmv2ModelImporter.ConvertIndices(part.Indices.Select(index => (ushort)index).ToArray());
            subObjects.Add(BuildPartSubObject(path, partIndex, part, positions, vertices, uvs, indices, material));
        }

        if (reducedVertices > 0)
        {
            Warn(
                path,
                "influences_reduced",
                $"{reducedVertices} vertices have more than {WarscapeWeightedInfluenceReducer.SlotCount} joints; " +
                $"max dropped weight {maxDropped:F4}");
        }
    }

    private static ImportedSubObject BuildPartSubObject(
        string path,
        int partIndex,
        WarscapeWeightedPart part,
        Vector3[] positions,
        ImportedVertex[] vertices,
        Vector2[] uvs,
        ushort[] indices,
        ImportedMaterial material)
    {
        AxisAlignedBoundingBox bounds = AxisAlignedBoundingBox.CreateFromPoints(positions);
        Vector3 center = (bounds.Min + bounds.Max) / 2.0f;
        var sphere = new BoundingSphere(center, Vector3.Distance(center, bounds.Max));
        var meshPart = new ImportedMeshPart(
            uvs,
            textureCoordinates1: null,
            startIndex: 0,
            indexCount: (uint)indices.Length,
            blendEnabled: false,
            materialIndex: 0);
        var mesh = new ImportedMesh(
            vertices,
            indices,
            bounds,
            sphere,
            hidden: false,
            cameraOriented: false,
            hasHouseColor: false,
            isSkinned: true,
            materials: [material],
            meshParts: [meshPart]);

        return new ImportedSubObject($"{path}.{partIndex}.{part.Name}", part.Name, 0, mesh);
    }

    /// <summary>
    /// One material per part. Diffuse is alpha-masked: the DXT alpha cuts out the mane, tail, and strap edges. The normal
    /// map is bound when <see cref="WarscapeWeightedTextures"/> accepted its layout; the gloss map is named only.
    /// </summary>
    private static ImportedMaterial CreateMaterial(WarscapeWeightedTextureBinding textures)
    {
        var properties = new List<ImportedMaterialProperty>();
        if (textures.DiffusePath is not null)
        {
            properties.Add(ImportedMaterialProperty.FromTextureName(WarscapeMaterialConverter.DiffusePropertyName, textures.DiffusePath));
        }

        if (textures.NormalPath is not null)
        {
            properties.Add(ImportedMaterialProperty.FromTextureName(WarscapeMaterialConverter.NormalPropertyName, textures.NormalPath));
        }

        if (textures.GlossPath is not null)
        {
            properties.Add(ImportedMaterialProperty.FromTextureName(WarscapeMaterialConverter.GlossPropertyName, textures.GlossPath));
        }

        var pbr = new ImportedPbrMetallicRoughness(
            baseColorTexture: textures.Diffuse,
            normalTexture: textures.Normal,
            metallicFactor: 0.0f,
            roughnessFactor: 1.0f,
            alphaMode: ImportedAlphaMode.Mask,
            alphaCutoff: AlphaCutoff);
        return ImportedMaterial.CreatePbrMetallicRoughness(pbr, properties);
    }

    private static void ValidateVertexCounts(string path, WarscapeWeightedMeshFile file)
    {
        foreach (WarscapeWeightedPart part in file.Parts)
        {
            if (part.Vertices.Count > MaxVertices)
            {
                throw new NotSupportedException(
                    $"WEIGHTED '{path}' part '{part.Name}' has {part.Vertices.Count} vertices; " +
                    $"the runtime index format allows at most {MaxVertices}.");
            }
        }

        foreach (WarscapeWeightedEquipment record in file.Equipment)
        {
            if (record.Mesh.Vertices.Count > MaxVertices)
            {
                throw new NotSupportedException(
                    $"WEIGHTED '{path}' equipment '{record.Name}' has {record.Mesh.Vertices.Count} vertices; " +
                    $"the runtime index format allows at most {MaxVertices}.");
            }
        }
    }

    private static WarscapeWeightedMeshFile ReadFile(FileSystemEntry entry, string path)
    {
        using Stream stream = entry.Open();
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return WarscapeWeightedMeshFile.Read(memory.ToArray(), path);
    }

    private void Warn(string path, string reason, string slot)
    {
        _diagnostics?.Add(ExternalImportStatus.ImportedWithDiagnostics, reason, path, slot: slot);
    }

    private static bool IsShip(string path)
    {
        return path.Contains(ShipPathSegment, StringComparison.OrdinalIgnoreCase)
            && Path.GetFileName(path).Contains(ShipNameMarker, StringComparison.OrdinalIgnoreCase);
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

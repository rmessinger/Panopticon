#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using Panopticon.FileFormats.Shogun2;
using Panopticon.IO;
using Panopticon.Mathematics;

namespace Panopticon.Content.Importing.Shogun2;

/// <summary>
/// Static RMV2 importer for SHOGUN 2 versions 0 to 2. Imports LOD 0 only: meshes in file order,
/// with duplicates and unsupported layouts skipped under warnings, placeholder PBR materials, and
/// the default skeleton. Asset keys are pack paths with either slash. Layout and axis rules: deep
/// dive section 3.
/// </summary>
internal sealed class Rmv2ModelImporter : IModelImporter
{
    public const string FormatId = "RMV2";

    private const int MaxVertices = ushort.MaxValue;
    private const string TextureSetPropertyName = "Shogun2TextureSet";
    private const string MaterialIdPropertyName = "Shogun2MaterialId";

    public string Id => FormatId;

    /// <summary>Diagnostics of the most recent <see cref="ImportModel"/> call, cleared at its start.</summary>
    public Shogun2ImportDiagnostics Diagnostics { get; } = new();

    public ImportedModel? ImportModel(string name, AssetImportContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        Diagnostics.Clear();

        if (string.IsNullOrEmpty(name))
        {
            return null;
        }

        if (VmpfPartImporter.IsPartPath(name))
        {
            return VmpfPartImporter.Import(name, null, context, Diagnostics);
        }

        var entry = context.FileSystem.GetFile(name);
        if (entry is null)
        {
            return null;
        }

        var file = ReadFile(entry, name);
        if (file.Lods.Count == 0)
        {
            throw new NotSupportedException($"RMV2 '{name}' has no LODs.");
        }

        var lod0 = file.Lods[0];
        var selected = SelectMeshes(name, lod0.Meshes);
        if (selected.Count == 0)
        {
            var reasons = Diagnostics.Warnings.Count == 0
                ? "LOD 0 has no meshes"
                : string.Join("; ", Diagnostics.Warnings);
            throw new NotSupportedException($"RMV2 '{name}' has no importable LOD 0 mesh: {reasons}");
        }

        Diagnostics.Info($"RMV2 '{name}' LOD 0: imported {selected.Count} of {lod0.Meshes.Count} meshes.");

        var subObjects = new List<ImportedSubObject>(selected.Count);
        foreach (var (meshIndex, mesh) in selected)
        {
            subObjects.Add(BuildSubObject(name, meshIndex, mesh, context));
        }

        return new ImportedModel(
            name,
            CreateDefaultSkeleton(),
            subObjects,
            ImportedSkeletonOrigin.Default,
            context.EnabledFeatureGates);
    }

    /// <summary>
    /// Imports one VMPF part with an explicit texture stem: forward slashes, no <c>.dds</c> suffix. The
    /// stem is the path before <c>_basecolor.dds</c>, <c>_mra.dds</c>, and the other set suffixes.
    /// </summary>
    public ImportedModel? ImportPart(string meshPath, string textureStem, AssetImportContext context)
    {
        ArgumentNullException.ThrowIfNull(meshPath);
        ArgumentNullException.ThrowIfNull(textureStem);
        ArgumentNullException.ThrowIfNull(context);

        if (!VmpfPartImporter.IsPartPath(meshPath))
        {
            throw new ArgumentException($"'{meshPath}' does not end with {VmpfPartImporter.Extension}.", nameof(meshPath));
        }

        if (textureStem.Contains('\\') || textureStem.EndsWith(".dds", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException(
                $"Texture stem '{textureStem}' must use forward slashes and omit the .dds suffix.", nameof(textureStem));
        }

        Diagnostics.Clear();
        return VmpfPartImporter.Import(meshPath, textureStem, context, Diagnostics);
    }

    public ImportedSkeleton? ImportSkeleton(string name, AssetImportContext context)
    {
        return null;
    }

    private static Rmv2File ReadFile(FileSystemEntry entry, string name)
    {
        // Pack entry streams are not seekable; buffer the model so the reader can use spans.
        using var stream = entry.Open();
        using var buffered = new MemoryStream();
        stream.CopyTo(buffered);
        buffered.Position = 0;
        return Rmv2File.Read(buffered, name);
    }

    private List<(int Index, Rmv2Mesh Mesh)> SelectMeshes(string name, IReadOnlyList<Rmv2Mesh> meshes)
    {
        var selected = new List<(int Index, Rmv2Mesh Mesh)>();
        for (var index = 0; index < meshes.Count; index++)
        {
            var mesh = meshes[index];
            if (mesh.VertexCount > MaxVertices)
            {
                throw new NotSupportedException(
                    $"RMV2 '{name}' LOD 0 mesh '{mesh.ModelName}' has {mesh.VertexCount} vertices; " +
                    $"the runtime index format allows at most {MaxVertices}.");
            }

            if (mesh.VertexCount == 0 || mesh.IndexCount == 0)
            {
                Diagnostics.Warn($"RMV2 '{name}' LOD 0 mesh {index} skipped: no geometry.");
                continue;
            }

            if (mesh.Layout == Rmv2VertexLayout.Unknown)
            {
                Diagnostics.Warn(
                    $"RMV2 '{name}' LOD 0 mesh {index} skipped: unsupported vertex layout: " +
                    $"stride {mesh.Stride} material id {mesh.MaterialId}.");
                continue;
            }

            var duplicateOf = FindDuplicate(selected, mesh);
            if (duplicateOf is int original)
            {
                var condition = string.IsNullOrEmpty(mesh.ConditionText)
                    ? string.Empty
                    : $" (condition '{mesh.ConditionText}')";
                Diagnostics.Warn(
                    $"RMV2 '{name}' LOD 0 mesh {index} skipped: duplicate of mesh {original}{condition}.");
                continue;
            }

            selected.Add((index, mesh));
        }

        return selected;
    }

    private static int? FindDuplicate(List<(int Index, Rmv2Mesh Mesh)> selected, Rmv2Mesh mesh)
    {
        foreach (var (index, candidate) in selected)
        {
            if (candidate.VertexBlock.AsSpan().SequenceEqual(mesh.VertexBlock) &&
                candidate.Indices.AsSpan().SequenceEqual(mesh.Indices))
            {
                return index;
            }
        }

        return null;
    }

    private ImportedSubObject BuildSubObject(string name, int meshIndex, Rmv2Mesh mesh, AssetImportContext context)
    {
        var pivot = mesh.Pivot ?? Vector3.Zero;
        var vertexCount = mesh.Vertices.Count;

        var positions = new Vector3[vertexCount];
        for (var i = 0; i < vertexCount; i++)
        {
            positions[i] = Shogun2AxisSystem.ToEnginePosition(mesh.Vertices[i].Position + pivot);
        }

        var indices = ConvertIndices(mesh.Indices);
        var normals = mesh.Vertices[0].Normal is null
            ? AccumulateFaceNormals(positions, indices)
            : ConvertStoredNormals(mesh);

        var vertices = new ImportedVertex[vertexCount];
        for (var i = 0; i < vertexCount; i++)
        {
            var source = mesh.Vertices[i];
            vertices[i] = new ImportedVertex(
                positions[i],
                normals[i],
                tangent: ConvertDirection(source.Tangent),
                binormal: ConvertDirection(source.Binormal));
        }

        var box = AxisAlignedBoundingBox.CreateFromPoints(positions);
        var center = (box.Min + box.Max) / 2.0f;
        var sphere = new BoundingSphere(center, Vector3.Distance(center, box.Max));

        // Only the Half32 layout stores a second uv set that is not all zero; see deep dive section 3.
        var textureCoordinates1 = mesh.Layout == Rmv2VertexLayout.Half32
            ? ExtractTextureCoordinates(mesh.Vertices, static v => v.TextureCoordinates1)
            : null;
        var part = new ImportedMeshPart(
            ExtractTextureCoordinates(mesh.Vertices, static v => v.TextureCoordinates0),
            textureCoordinates1,
            startIndex: 0,
            indexCount: (uint)indices.Length,
            blendEnabled: false,
            materialIndex: 0);

        var importedMesh = new ImportedMesh(
            vertices,
            indices,
            box,
            sphere,
            hidden: false,
            cameraOriented: false,
            hasHouseColor: false,
            isSkinned: false,
            materials: [CreateMaterial(name, mesh, context)],
            meshParts: [part]);

        return new ImportedSubObject(
            $"{name}.{meshIndex}.{mesh.ModelName}",
            mesh.ModelName,
            0,
            importedMesh);
    }

    internal static ushort[] ConvertIndices(ushort[] source)
    {
        // The source-to-engine basis has determinant -1 (Shogun2AxisSystem), so each triangle flips.
        var converted = (ushort[])source.Clone();
        for (var t = 0; t < converted.Length; t += 3)
        {
            (converted[t + 1], converted[t + 2]) = (converted[t + 2], converted[t + 1]);
        }

        return converted;
    }

    private static Vector3[] ConvertStoredNormals(Rmv2Mesh mesh)
    {
        var normals = new Vector3[mesh.Vertices.Count];
        for (var i = 0; i < normals.Length; i++)
        {
            normals[i] = NormalizeOrUp(Shogun2AxisSystem.ToEngineDirection(mesh.Vertices[i].Normal!.Value));
        }

        return normals;
    }

    private static Vector3[] AccumulateFaceNormals(Vector3[] positions, ushort[] indices)
    {
        var sums = new Vector3[positions.Length];
        for (var t = 0; t < indices.Length; t += 3)
        {
            var a = indices[t];
            var b = indices[t + 1];
            var c = indices[t + 2];
            var face = Vector3.Cross(positions[b] - positions[a], positions[c] - positions[a]);
            sums[a] += face;
            sums[b] += face;
            sums[c] += face;
        }

        for (var i = 0; i < sums.Length; i++)
        {
            sums[i] = NormalizeOrUp(sums[i]);
        }

        return sums;
    }

    internal static Vector3 NormalizeOrUp(Vector3 vector)
    {
        var length = vector.Length();
        return length > 0.0f ? vector / length : Vector3.UnitZ;
    }

    private static Vector3? ConvertDirection(Vector3? source)
    {
        return source is { } value ? Shogun2AxisSystem.ToEngineDirection(value) : null;
    }

    private static Vector2[]? ExtractTextureCoordinates(
        IReadOnlyList<Rmv2Vertex> vertices,
        Func<Rmv2Vertex, Vector2?> select)
    {
        if (vertices.Count == 0 || select(vertices[0]) is null)
        {
            return null;
        }

        var coordinates = new Vector2[vertices.Count];
        for (var i = 0; i < coordinates.Length; i++)
        {
            coordinates[i] = select(vertices[i]) ?? Vector2.Zero;
        }

        return coordinates;
    }

    private ImportedMaterial CreateMaterial(string name, Rmv2Mesh mesh, AssetImportContext context)
    {
        // A mesh with no slot 0 path declares no texture set, so it gets the default material without a warning.
        var slot0 = mesh.TextureSlots.Count > 0 ? mesh.TextureSlots[0] : string.Empty;
        var stem = slot0.Length == 0 ? string.Empty : Shogun2MaterialConverter.ResolveSlotStem(slot0, context);
        var properties = new List<ImportedMaterialProperty>();
        if (slot0.Length > 0)
        {
            properties.Add(ImportedMaterialProperty.FromTextureName(TextureSetPropertyName, slot0));
        }

        properties.Add(ImportedMaterialProperty.FromInt32(MaterialIdPropertyName, mesh.MaterialId));
        return Shogun2MaterialConverter.Convert(stem, $"{name} '{mesh.ModelName}'", context, Diagnostics, properties);
    }

    private static ImportedSkeleton CreateDefaultSkeleton()
    {
        // Mirrors W3dModelImporter.CreateDefaultSkeleton: an unnamed identity root bone.
        return new ImportedSkeleton(
            "[Default]",
            [new ImportedBone(string.Empty, parentIndex: -1, Vector3.Zero, Quaternion.Identity)]);
    }
}

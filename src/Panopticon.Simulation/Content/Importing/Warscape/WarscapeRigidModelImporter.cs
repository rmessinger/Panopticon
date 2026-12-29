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
/// Static importer for legacy EMPIRE and NAPOLEON <c>.rigid_model</c> files (versions 4 and 5). One sub-object per mesh
/// record under the default skeleton. LOD 0 is the file itself; LOD files are separate. Ships are out of scope.
/// </summary>
internal sealed class WarscapeRigidModelImporter : IModelImporter
{
    public const string FormatId = "WARSCAPE_RIGID";

    internal const string ShipPathPrefix = "rigidmodels/naval/";
    internal const string ShipMessage = "ship content is out of scope";
    private const int MaxVertices = ushort.MaxValue;
    private const float BoundsTolerance = 0.01f;

    private readonly ExternalImportDiagnostics? _diagnostics;
    private readonly WarscapeTextureResolver _textures = new();

    public WarscapeRigidModelImporter(ExternalImportDiagnostics? diagnostics)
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

        string path = Normalize(name);
        if (path.StartsWith(ShipPathPrefix, StringComparison.OrdinalIgnoreCase))
        {
            throw new NotSupportedException(ShipMessage);
        }

        FileSystemEntry? entry = context.FileSystem.GetFile(path);
        if (entry is null)
        {
            return null;
        }

        WarscapeRigidModelFile file = ReadFile(entry, path);
        return BuildModel(path, file, context);
    }

    /// <summary>Rigid models carry no skeleton. Returns null; the default skeleton comes with <see cref="ImportModel"/>.</summary>
    public ImportedSkeleton? ImportSkeleton(string name, AssetImportContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return null;
    }

    private ImportedModel BuildModel(string path, WarscapeRigidModelFile file, AssetImportContext context)
    {
        var parentBones = new int[file.Meshes.Count];
        List<ImportedSubObject> subObjects = BuildSubObjects(
            path, file.Meshes, parentBones, file.Bounds, context, _textures, _diagnostics, textureDirectory: null);
        return new ImportedModel(
            path,
            CreateDefaultSkeleton(),
            subObjects,
            ImportedSkeletonOrigin.Default,
            context.EnabledFeatureGates);
    }

    /// <summary>
    /// Validates every mesh record, then converts the ones with geometry into sub-objects parented to
    /// <paramref name="parentBones"/>[mesh]. Validation runs before any diagnostic is written, so a failing file records
    /// nothing. <paramref name="bounds"/> is null for formats that store no bounds; positions are then checked for finiteness only.
    /// </summary>
    internal static List<ImportedSubObject> BuildSubObjects(
        string path,
        IReadOnlyList<WarscapeRigidMesh> meshes,
        IReadOnlyList<int> parentBones,
        WarscapeRigidBounds? bounds,
        AssetImportContext context,
        WarscapeTextureResolver textures,
        ExternalImportDiagnostics? diagnostics,
        string? textureDirectory)
    {
        var selected = new List<int>(meshes.Count);
        for (int meshIndex = 0; meshIndex < meshes.Count; meshIndex++)
        {
            WarscapeRigidMesh mesh = meshes[meshIndex];
            if (mesh.Vertices.Count == 0 || mesh.Indices.Count == 0)
            {
                continue;
            }

            if (mesh.Vertices.Count > MaxVertices)
            {
                throw new NotSupportedException(
                    $"RIGID '{path}' mesh {meshIndex} has {mesh.Vertices.Count} vertices; " +
                    $"the runtime index format allows at most {MaxVertices}.");
            }

            ValidateReferencedPositions(path, meshIndex, mesh, bounds);
            selected.Add(meshIndex);
        }

        if (selected.Count == 0)
        {
            throw new NotSupportedException($"RIGID '{path}' has no mesh with geometry.");
        }

        var subObjects = new List<ImportedSubObject>(selected.Count);
        for (int meshIndex = 0; meshIndex < meshes.Count; meshIndex++)
        {
            WarscapeRigidMesh mesh = meshes[meshIndex];
            if (!selected.Contains(meshIndex))
            {
                diagnostics?.Add(ExternalImportStatus.ImportedWithDiagnostics, "mesh_has_no_geometry", path, slot: $"mesh {meshIndex} has no vertices or indices");
                continue;
            }

            ImportedMaterial material = WarscapeMaterialConverter.Convert(
                mesh, path, meshIndex, context, textures, diagnostics, textureDirectory);
            subObjects.Add(BuildSubObject(path, meshIndex, mesh, material, parentBones[meshIndex]));
        }

        return subObjects;
    }

    /// <summary>
    /// Every vertex that an index references must lie inside the stored bounds, within a tolerance, and be finite.
    /// Unreferenced vertices are not checked. The bounds may be larger than the vertices.
    /// </summary>
    private static void ValidateReferencedPositions(string path, int meshIndex, WarscapeRigidMesh mesh, WarscapeRigidBounds? bounds)
    {
        var referenced = new bool[mesh.Vertices.Count];
        foreach (uint index in mesh.Indices)
        {
            referenced[index] = true;
        }

        for (int vertexIndex = 0; vertexIndex < referenced.Length; vertexIndex++)
        {
            if (!referenced[vertexIndex])
            {
                continue;
            }

            Vector3 position = mesh.Vertices[vertexIndex].Position;
            if (!float.IsFinite(position.X) || !float.IsFinite(position.Y) || !float.IsFinite(position.Z))
            {
                throw new InvalidDataException(
                    $"RIGID '{path}' mesh {meshIndex} vertex {vertexIndex} has a non-finite position {position}.");
            }

            if (bounds is { } stored && !WithinBounds(position, stored))
            {
                throw new InvalidDataException(
                    $"RIGID '{path}' mesh {meshIndex} vertex {vertexIndex} position {position} lies outside the stored bounds " +
                    $"{stored.Min} to {stored.Max} by more than {BoundsTolerance}.");
            }
        }
    }

    private static bool WithinBounds(Vector3 position, WarscapeRigidBounds bounds)
    {
        return InRange(position.X, bounds.Min.X, bounds.Max.X)
            && InRange(position.Y, bounds.Min.Y, bounds.Max.Y)
            && InRange(position.Z, bounds.Min.Z, bounds.Max.Z);
    }

    private static bool InRange(float value, float min, float max)
    {
        return value >= min - BoundsTolerance && value <= max + BoundsTolerance;
    }

    internal static ImportedSubObject BuildSubObject(
        string path,
        int meshIndex,
        WarscapeRigidMesh mesh,
        ImportedMaterial material,
        int parentBoneIndex)
    {
        var positions = new Vector3[mesh.Vertices.Count];
        var vertices = new ImportedVertex[mesh.Vertices.Count];
        var textureCoordinates = new Vector2[mesh.Vertices.Count];
        for (int index = 0; index < mesh.Vertices.Count; index++)
        {
            WarscapeRigidVertex source = mesh.Vertices[index];
            positions[index] = Shogun2AxisSystem.ToEnginePosition(source.Position);
            Vector3 normal = Rmv2ModelImporter.NormalizeOrUp(Shogun2AxisSystem.ToEngineDirection(source.Normal));
            vertices[index] = new ImportedVertex(
                positions[index],
                normal,
                tangent: Shogun2AxisSystem.ToEngineDirection(source.Tangent),
                binormal: Shogun2AxisSystem.ToEngineDirection(source.Binormal));
            textureCoordinates[index] = Rmv2ModelImporter.ToEngineUv(source.TextureCoordinates);
        }

        ushort[] indices = Rmv2ModelImporter.ConvertIndices(mesh.Indices.Select(index => (ushort)index).ToArray());
        AxisAlignedBoundingBox bounds = AxisAlignedBoundingBox.CreateFromPoints(positions);
        Vector3 center = (bounds.Min + bounds.Max) / 2.0f;
        var sphere = new BoundingSphere(center, Vector3.Distance(center, bounds.Max));
        var part = new ImportedMeshPart(
            textureCoordinates,
            textureCoordinates1: null,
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
            $"{path}.{meshIndex}",
            $"mesh {meshIndex}",
            parentBoneIndex,
            importedMesh);
    }

    internal static WarscapeRigidModelFile ReadFile(FileSystemEntry entry, string path)
    {
        using Stream stream = entry.Open();
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return WarscapeRigidModelFile.Read(memory.ToArray(), path);
    }

    internal static string Normalize(string path)
    {
        return path.Replace('\\', '/').Trim();
    }

    internal static ImportedSkeleton CreateDefaultSkeleton()
    {
        return new ImportedSkeleton(
            "[Default]",
            [new ImportedBone(string.Empty, parentIndex: -1, Vector3.Zero, Quaternion.Identity)]);
    }
}

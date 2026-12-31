using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.Warscape;
using Panopticon.FileFormats.Pack;
using Panopticon.IO;
using Panopticon.Mathematics;

namespace Panopticon.Tools.TestHarness;

/// <summary>The two versions the elephant proof draws: b is the importer's current output, c is full influence.</summary>
internal enum ElephantVersion
{
    Current,
    Full,
}

/// <summary>Posed model-space positions of every part for one clip frame. Outer index is the part.</summary>
internal sealed record ElephantFrame(int Index, Vector3[][] Current, Vector3[][] Full)
{
    public Vector3[][] Of(ElephantVersion version)
    {
        return version == ElephantVersion.Current ? Current : Full;
    }
}

/// <summary>One elephant LOD: the importer output, its file parts and the diffuse-only material shared by every bake.</summary>
internal sealed class ElephantMesh
{
    private const string ElephantFamily = "elephant";
    private const string DefaultBoneName = "[Default]";

    private ElephantMesh(string path, ImportedModel imported, IReadOnlyList<WarscapeWeightedPart> parts, WarscapeWeightedReference reference, ImportedMaterial material)
    {
        Path = path;
        Imported = imported;
        Parts = parts;
        Reference = reference;
        Material = material;
    }

    public string Path { get; }

    public ImportedModel Imported { get; }

    /// <summary>The file parts that have vertices and indices, in the order of the importer's sub-objects.</summary>
    public IReadOnlyList<WarscapeWeightedPart> Parts { get; }

    public WarscapeWeightedReference Reference { get; }

    public ImportedMaterial Material { get; }

    public IReadOnlyList<ImportedBone> Bones => Reference.Skeleton.Bones;

    public ImportedMesh Mesh(int part) => (ImportedMesh)Imported.SubObjects[part].RenderObject;

    /// <summary>Imports the LOD through the production importer and checks it against the elephant reference skeleton.</summary>
    public static ElephantMesh Load(WarscapeAnimatedProof.Session session, string path)
    {
        ArgumentNullException.ThrowIfNull(session);
        string normalized = path.Replace('\\', '/').Trim();
        FileSystem fileSystem = session.ImportContext.FileSystem;
        FileSystemEntry entry = fileSystem.GetFile(normalized) ?? throw new InvalidDataException($"'{normalized}' is not in the packs.");
        byte[] bytes;
        using (Stream stream = entry.Open())
        using (var memory = new MemoryStream())
        {
            stream.CopyTo(memory);
            bytes = memory.ToArray();
        }

        WarscapeWeightedMeshFile file = WarscapeWeightedMeshFile.Read(bytes, normalized);
        IReadOnlyList<WarscapeWeightedReference> references = WarscapeWeightedReferences.For(fileSystem);
        WarscapeWeightedReference reference = references.Single(candidate => candidate.Family == ElephantFamily);
        ImportedModel imported = new WarscapeWeightedModelImporter(new ExternalImportDiagnostics(), references).ImportModel(normalized, session.ImportContext)
            ?? throw new InvalidDataException($"'{normalized}' did not import.");
        if (imported.Skeleton.Bones.Count != reference.BoneCount
            || imported.Skeleton.Bones.Where((bone, index) => bone.Name != reference.Skeleton.Bones[index].Name).Any())
        {
            throw new InvalidDataException($"'{normalized}' did not fit the elephant reference skeleton.");
        }

        List<WarscapeWeightedPart> parts = file.Parts.Where(part => part.Vertices.Count > 0 && part.Indices.Count > 0).ToList();
        if (parts.Count != imported.SubObjects.Count)
        {
            throw new InvalidDataException($"'{normalized}': {parts.Count} non-empty file parts but {imported.SubObjects.Count} sub-objects.");
        }

        // Diffuse only: the importer's texture, alpha-masked, with no normal or gloss map.
        WarscapeWeightedTextureBinding textures = WarscapeWeightedTextures.Bind(fileSystem, new WarscapeTextureResolver(), normalized, null);
        var properties = new List<ImportedMaterialProperty>();
        if (textures.DiffusePath is not null)
        {
            properties.Add(ImportedMaterialProperty.FromTextureName(WarscapeMaterialConverter.DiffusePropertyName, textures.DiffusePath));
        }

        var pbr = new ImportedPbrMetallicRoughness(
            baseColorTexture: textures.Diffuse,
            normalTexture: null,
            metallicFactor: 0.0f,
            roughnessFactor: 1.0f,
            alphaMode: ImportedAlphaMode.Mask,
            alphaCutoff: 0.5f);
        return new ElephantMesh(normalized, imported, parts, reference, ImportedMaterial.CreatePbrMetallicRoughness(pbr, properties));
    }

    /// <summary>Posed positions of every part for one frame: b from the importer's slots, c from the stored influences.</summary>
    public Vector3[][] Posed(ElephantVersion version, Matrix4x4[] world)
    {
        Matrix4x4[] skin = WarscapeSkinningComparison.Skin(world, Bones);
        return Parts.Select((part, k) => version == ElephantVersion.Current
            ? Mesh(k).Vertices.Select(vertex => WarscapeSkinningComparison.Current(vertex, skin)).ToArray()
            : part.Vertices.Select(vertex => WarscapeSkinningComparison.Full(vertex.Influences, world)).ToArray()).ToArray();
    }

    /// <summary>Dominant bone name of one vertex: the importer slot with the largest weight.</summary>
    public string DominantBone(int part, int vertex)
    {
        ImportedVertex v = Mesh(part).Vertices[vertex];
        (uint Joint, float Weight) best = (v.BoneIndex0, v.BoneWeight0);
        foreach ((uint joint, float weight) in new[] { (v.BoneIndex1, v.BoneWeight1), (v.BoneIndex2, v.BoneWeight2), (v.BoneIndex3, v.BoneWeight3) })
        {
            if (weight > best.Weight)
            {
                best = (joint, weight);
            }
        }

        return (int)best.Joint < Bones.Count ? Bones[(int)best.Joint].Name : DefaultBoneName;
    }

    /// <summary>Per vertex: true when the dominant bone name contains "ear" or "head".</summary>
    public bool[][] EarHeadMask()
    {
        return Enumerable.Range(0, Parts.Count).Select(k => Enumerable.Range(0, Mesh(k).Vertices.Count).Select(i =>
        {
            string bone = DominantBone(k, i);
            return bone.Contains("ear", StringComparison.OrdinalIgnoreCase) || bone.Contains("head", StringComparison.OrdinalIgnoreCase);
        }).ToArray()).ToArray();
    }

    /// <summary>
    /// Area-weighted face normals from the posed positions, summed over every vertex welded by equal importer bind position
    /// and equal importer bind normal, then normalized. Used for all versions.
    /// </summary>
    public Vector3[][] Normals(Vector3[][] positions)
    {
        var sums = new Dictionary<(Vector3, Vector3), Vector3>();
        for (int k = 0; k < Parts.Count; k++)
        {
            Vector3[] p = positions[k];
            IReadOnlyList<ushort> indices = Mesh(k).Indices;
            for (int t = 0; t + 2 < indices.Count; t += 3)
            {
                int a = indices[t];
                int b = indices[t + 1];
                int c = indices[t + 2];
                Vector3 face = Vector3.Cross(p[b] - p[a], p[c] - p[a]);
                foreach (int corner in new[] { a, b, c })
                {
                    (Vector3, Vector3) key = WeldKey(k, corner);
                    sums[key] = (sums.TryGetValue(key, out Vector3 sum) ? sum : Vector3.Zero) + face;
                }
            }
        }

        return Enumerable.Range(0, Parts.Count).Select(k => Enumerable.Range(0, positions[k].Length).Select(i =>
        {
            Vector3 sum = sums.GetValueOrDefault(WeldKey(k, i));
            return sum.LengthSquared() > 0f ? Vector3.Normalize(sum) : Vector3.UnitZ;
        }).ToArray()).ToArray();
    }

    /// <summary>Bakes one version as a non-skinned model: one mesh per part with the same indices and UVs, one default bone.</summary>
    public ImportedModel Bake(IReadOnlyCollection<string> gates, string name, Vector3[][] positions)
    {
        Vector3[][] normals = Normals(positions);
        var subObjects = new List<ImportedSubObject>(Parts.Count);
        for (int k = 0; k < Parts.Count; k++)
        {
            Vector3[] points = positions[k];
            var vertices = Enumerable.Range(0, points.Length).Select(i => new ImportedVertex(points[i], normals[k][i])).ToArray();
            ushort[] indices = Mesh(k).Indices.ToArray();
            Vector2[] uvs = Mesh(k).MeshParts[0].TextureCoordinates0?.ToArray() ?? new Vector2[points.Length];
            var meshPart = new ImportedMeshPart(uvs, textureCoordinates1: null, startIndex: 0, indexCount: (uint)indices.Length, blendEnabled: false, materialIndex: 0);
            AxisAlignedBoundingBox bounds = AxisAlignedBoundingBox.CreateFromPoints(points);
            Vector3 center = (bounds.Min + bounds.Max) / 2.0f;
            var mesh = new ImportedMesh(
                vertices,
                indices,
                bounds,
                new BoundingSphere(center, Vector3.Distance(center, bounds.Max)),
                hidden: false,
                cameraOriented: false,
                hasHouseColor: false,
                isSkinned: false,
                materials: [Material],
                meshParts: [meshPart]);
            subObjects.Add(new ImportedSubObject($"{name}.{k}.{Parts[k].Name}", Parts[k].Name, 0, mesh));
        }

        var skeleton = new ImportedSkeleton(DefaultBoneName, [new ImportedBone(string.Empty, -1, Vector3.Zero, Quaternion.Identity)]);
        return new ImportedModel(name, skeleton, subObjects, ImportedSkeletonOrigin.Default, gates);
    }

    private (Vector3, Vector3) WeldKey(int part, int vertex)
    {
        ImportedVertex v = Mesh(part).Vertices[vertex];
        return (v.Position, v.Normal);
    }
}

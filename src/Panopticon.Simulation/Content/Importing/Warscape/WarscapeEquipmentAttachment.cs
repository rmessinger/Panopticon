#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Panopticon.Content.Importing.Shogun2;
using Panopticon.Mathematics;

namespace Panopticon.Content.Importing.Warscape;

/// <summary>
/// Attaches an equipment item to one reference bone. The item's space is the bone's space: each vertex goes through the
/// bone's source-space bind world, then to engine space, and is skinned with weight 1 to that bone. No other offset,
/// rotation, or per-clip rule applies. A stored tangent or binormal goes through the same bone world as the normal, rotation
/// only, then is normalized when non-zero. The attached sub-object is appended after the model's existing sub-objects.
/// </summary>
internal static class WarscapeEquipmentAttachment
{
    /// <summary>Returns a model with the item's sub-object appended. The input model and its sub-objects are unchanged.</summary>
    public static ImportedModel Attach(ImportedModel model, WarscapeEquipmentItem item, IReadOnlyList<Matrix4x4> sourceWorlds)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(sourceWorlds);

        if (item.Bone >= (uint)sourceWorlds.Count)
        {
            throw new InvalidDataException(
                $"equipment '{item.Name}' attaches to bone {item.Bone}; the reference has {sourceWorlds.Count} bones.");
        }

        if (item.Bone >= (uint)model.Skeleton.Bones.Count)
        {
            throw new InvalidDataException(
                $"equipment '{item.Name}' attaches to bone {item.Bone}; the model skeleton has {model.Skeleton.Bones.Count} bones.");
        }

        ValidateGeometry(item);

        var subObjects = new List<ImportedSubObject>(model.SubObjects.Count + 1);
        subObjects.AddRange(model.SubObjects);
        var bodyBounds = model.SubObjects.Select(sub => sub.RenderObject.BoundingBox).ToList();
        subObjects.Add(CreateSubObject(model.Name, item, sourceWorlds[(int)item.Bone], bodyBounds));
        return new ImportedModel(
            model.Name,
            model.Skeleton,
            subObjects,
            model.SkeletonOrigin,
            model.EnabledFeatureGates,
            model.AnimationUnsupportedReason);
    }

    private static void ValidateGeometry(WarscapeEquipmentItem item)
    {
        int count = item.Positions.Count;
        if (item.Normals.Count != count || item.TextureCoordinates.Count != count)
        {
            throw new InvalidDataException(
                $"equipment '{item.Name}' has {count} positions, {item.Normals.Count} normals, and {item.TextureCoordinates.Count} texture coordinates.");
        }

        if (count == 0 || count > ushort.MaxValue)
        {
            throw new InvalidDataException($"equipment '{item.Name}' has {count} vertices; the runtime index format allows 1 to {ushort.MaxValue}.");
        }

        if ((item.Tangents is not null && item.Tangents.Count != count)
            || (item.Binormals is not null && item.Binormals.Count != count))
        {
            throw new InvalidDataException(
                $"equipment '{item.Name}' has {count} positions but a different tangent or binormal count.");
        }

        if (item.Indices.Count == 0 || item.Indices.Count % 3 != 0)
        {
            throw new InvalidDataException($"equipment '{item.Name}' has {item.Indices.Count} indices; a non-empty multiple of 3 is required.");
        }

        foreach (uint index in item.Indices)
        {
            if (index >= count)
            {
                throw new InvalidDataException($"equipment '{item.Name}' index {index} is not below the vertex count {count}.");
            }
        }
    }

    /// <summary>
    /// A stored tangent or binormal through the bone's source-space world, as a normal is, then engine space. Normalized
    /// when non-zero; a zero vector stays zero.
    /// </summary>
    private static Vector3 BoneDirection(Vector3 local, Matrix4x4 world)
    {
        Vector3 engine = Shogun2AxisSystem.ToEngineDirection(Vector3.TransformNormal(local, world));
        float length = engine.Length();
        return length > 0.0f ? engine / length : Vector3.Zero;
    }

    private static ImportedSubObject CreateSubObject(
        string modelName,
        WarscapeEquipmentItem item,
        Matrix4x4 world,
        IReadOnlyList<AxisAlignedBoundingBox> bodyBounds)
    {
        int count = item.Positions.Count;
        var positions = new Vector3[count];
        var vertices = new ImportedVertex[count];
        var uvs = new Vector2[count];
        for (int i = 0; i < count; i++)
        {
            Vector3 position = Shogun2AxisSystem.ToEnginePosition(Vector3.Transform(item.Positions[i], world));
            Vector3 normal = Rmv2ModelImporter.NormalizeOrUp(
                Shogun2AxisSystem.ToEngineDirection(Vector3.TransformNormal(item.Normals[i], world)));
            positions[i] = position;
            Vector3? tangent = item.Tangents is null ? null : BoneDirection(item.Tangents[i], world);
            Vector3? binormal = item.Binormals is null ? null : BoneDirection(item.Binormals[i], world);
            vertices[i] = new ImportedVertex(
                position,
                normal,
                tangent: tangent,
                binormal: binormal,
                boneIndex0: item.Bone,
                boneWeight0: 1.0f);
            uvs[i] = Rmv2ModelImporter.ToEngineUv(item.TextureCoordinates[i]);
        }

        ushort[] indices = Rmv2ModelImporter.ConvertIndices(item.Indices.Select(index => (ushort)index).ToArray());
        // The renderer culls a mesh by its bind box, which here sits at the origin, so the item would vanish whenever the
        // body leaves the view. The bound is the union of the body boxes and the item box, inflated by the item's largest
        // extent on every side, so it covers the item wherever the hand carries it.
        AxisAlignedBoundingBox itemBox = AxisAlignedBoundingBox.CreateFromPoints(positions);
        var union = itemBox;
        foreach (AxisAlignedBoundingBox body in bodyBounds)
        {
            union = new AxisAlignedBoundingBox(Vector3.Min(union.Min, body.Min), Vector3.Max(union.Max, body.Max));
        }

        Vector3 extent = itemBox.Max - itemBox.Min;
        float largest = MathF.Max(extent.X, MathF.Max(extent.Y, extent.Z));
        var bounds = new AxisAlignedBoundingBox(union.Min - new Vector3(largest), union.Max + new Vector3(largest));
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
            materials: [item.Material],
            meshParts: [meshPart]);

        return new ImportedSubObject($"{modelName}.equipment.{item.Name}", item.Name, 0, mesh);
    }
}

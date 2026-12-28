#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Panopticon.Content.Importing.Shogun2;
using Panopticon.FileFormats.Pack;
using Panopticon.IO;
using Panopticon.Mathematics;

namespace Panopticon.Content.Importing.Warscape;

/// <summary>
/// Equipment records of a weighted mesh. Each record is a mesh in the item's own space, so it is imported as a static
/// sub-object with <c>hidden: true</c>. The file names no attachment bone, so nothing here places it on the unit.
/// Each record's material goes through the rigid importer's material path, with the same diagnostics.
/// </summary>
internal static class WarscapeWeightedEquipmentMesh
{
    /// <summary>Appends one hidden sub-object per record that has geometry, then one diagnostic for the file.</summary>
    public static void AddRecords(
        string path,
        IReadOnlyList<WarscapeWeightedEquipment> records,
        AssetImportContext context,
        WarscapeTextureResolver resolver,
        ExternalImportDiagnostics? diagnostics,
        List<ImportedSubObject> subObjects)
    {
        ArgumentNullException.ThrowIfNull(records);
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(resolver);
        ArgumentNullException.ThrowIfNull(subObjects);

        if (records.Count == 0)
        {
            return;
        }

        for (int index = 0; index < records.Count; index++)
        {
            WarscapeWeightedEquipment record = records[index];
            if (record.Mesh.Vertices.Count == 0 || record.Mesh.Indices.Count == 0)
            {
                diagnostics?.Add(
                    ExternalImportStatus.ImportedWithDiagnostics,
                    "equipment_has_no_geometry",
                    path,
                    slot: $"record {index} '{record.Name}'");
                continue;
            }

            ImportedMaterial material = WarscapeMaterialConverter.Convert(
                record.Mesh, path, index, context, resolver, diagnostics);
            subObjects.Add(BuildSubObject(path, index, record, material));
        }

        string codes = string.Join(", ", records.Select(record => record.Code));
        diagnostics?.Add(
            ExternalImportStatus.ImportedWithDiagnostics,
            "equipment_records_hidden",
            path,
            slot: $"{records.Count} records, codes [{codes}]; hidden, attachment not established");
    }

    private static ImportedSubObject BuildSubObject(string path, int recordIndex, WarscapeWeightedEquipment record, ImportedMaterial material)
    {
        WarscapeRigidMesh source = record.Mesh;
        var positions = new Vector3[source.Vertices.Count];
        var vertices = new ImportedVertex[source.Vertices.Count];
        var uvs = new Vector2[source.Vertices.Count];
        for (int index = 0; index < positions.Length; index++)
        {
            WarscapeRigidVertex vertex = source.Vertices[index];
            positions[index] = Shogun2AxisSystem.ToEnginePosition(vertex.Position);
            vertices[index] = new ImportedVertex(
                positions[index],
                Rmv2ModelImporter.NormalizeOrUp(Shogun2AxisSystem.ToEngineDirection(vertex.Normal)),
                tangent: Shogun2AxisSystem.ToEngineDirection(vertex.Tangent),
                binormal: Shogun2AxisSystem.ToEngineDirection(vertex.Binormal));
            uvs[index] = Rmv2ModelImporter.ToEngineUv(vertex.TextureCoordinates);
        }

        ushort[] indices = Rmv2ModelImporter.ConvertIndices(source.Indices.Select(index => (ushort)index).ToArray());
        AxisAlignedBoundingBox bounds = AxisAlignedBoundingBox.CreateFromPoints(positions);
        Vector3 center = (bounds.Min + bounds.Max) / 2.0f;
        var sphere = new BoundingSphere(center, Vector3.Distance(center, bounds.Max));
        var mesh = new ImportedMesh(
            vertices,
            indices,
            bounds,
            sphere,
            hidden: true,
            cameraOriented: false,
            hasHouseColor: false,
            isSkinned: false,
            materials: [material],
            meshParts: [new ImportedMeshPart(
                uvs,
                textureCoordinates1: null,
                startIndex: 0,
                indexCount: (uint)indices.Length,
                blendEnabled: false,
                materialIndex: 0)]);

        return new ImportedSubObject($"{path}.equipment{recordIndex}.{record.Name}", record.Name, 0, mesh);
    }
}

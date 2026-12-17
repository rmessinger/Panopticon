#nullable enable

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Panopticon.Content.Importing.Maps;

namespace Panopticon.Content.Importing.MapSources.Package;

/// <summary>Strict-JSON building metadata codec and PBM1 binary mesh codec for the buildings package layer.</summary>
public static class MapPackageBuildingCodec
{
    /// <summary>Version 1 carries no mesh ranges; parts serialize without a meshRanges member.</summary>
    public const int DocumentVersion = 1;

    /// <summary>Version 2 adds per-part meshRanges. Layers without ranges still serialize as version 1.</summary>
    public const int RangedDocumentVersion = 2;

    /// <summary>Version 3 adds per-building structure objects. Layers without structure still serialize as version 2 or 1.</summary>
    public const int StructuredDocumentVersion = 3;

    /// <summary>Version 1 stores position and normal in 24-byte vertices.</summary>
    public const int LegacyMeshFormatVersion = 1;

    /// <summary>Version 2 adds U and V in 32-byte vertices.</summary>
    public const int MeshFormatVersion = 2;

    public const int MaxSegmentsPerChunk = 4096;

    public const int MaxVerticesPerSegment = 65535;

    public const int MaxVerticesPerChunk = 4_194_304;

    public const int MaxIndicesPerChunk = 12_582_912;

    private const int MeshHeaderBytes = 12;

    private const int SegmentHeaderBytes = 36;

    private const int LegacyVertexBytes = 24;

    private const int VertexBytes = 32;

    private const int IndexBytes = 4;

    private static readonly byte[] MeshMagic = [(byte)'P', (byte)'B', (byte)'M', (byte)'1'];

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>
    /// Serializes buildings.json. Layers with structure write version 3 and require the sidecar bytes from
    /// <see cref="SerializeStructureSidecar"/>, which the document references by path, length, and SHA-256.
    /// </summary>
    public static byte[] SerializeMetadata(IReadOnlyList<GeneratedBuilding> buildings, byte[]? structureSidecar = null)
    {
        ArgumentNullException.ThrowIfNull(buildings);
        var hasRanges = buildings.Any(building => building.Parts.Any(part => part.MeshRanges is not null));
        var hasStructure = buildings.Any(building => building.Structure is not null);
        MapPackageBuildingStructureReference? reference = null;

        if (hasStructure)
        {
            ArgumentNullException.ThrowIfNull(structureSidecar);
            reference = new MapPackageBuildingStructureReference(MapPackageFormat.BuildingStructurePath, structureSidecar.Length, Sha256Hex(structureSidecar));
        }

        var version = hasStructure ? StructuredDocumentVersion : hasRanges ? RangedDocumentVersion : DocumentVersion;
        var document = new MapPackageBuildingDocument(
            version,
            buildings.Select(MapPackageGeneratedBuilding.FromModel).ToArray(),
            reference);
        var json = JsonSerializer.Serialize(document, SerializerOptions).Replace("\r\n", "\n") + "\n";
        return Encoding.UTF8.GetBytes(json);
    }

    /// <summary>Encodes the structure sidecar for the buildings that carry structure; null when none do.</summary>
    public static byte[]? SerializeStructureSidecar(IReadOnlyList<GeneratedBuilding> buildings)
    {
        ArgumentNullException.ThrowIfNull(buildings);
        return buildings.Any(building => building.Structure is not null)
            ? MapPackageBuildingStructureSidecar.Encode(buildings)
            : null;
    }

    /// <summary>Decodes buildings.json. Version 3 documents need the sidecar bytes, which must match the reference.</summary>
    public static IReadOnlyList<GeneratedBuilding> DeserializeMetadata(byte[] bytes, byte[]? structureSidecar = null)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        var document = ParseDocument(bytes);
        var structures = new BuildingStructure?[document.Buildings.Count];

        if (document.Structure is { } reference)
        {
            if (structureSidecar is null)
            {
                throw new FormatException("Building metadata references a structure sidecar; its bytes are required.");
            }

            VerifyStructureReference(reference, structureSidecar);
            var partIds = document.Buildings.Select(building => (IReadOnlyList<string>)building.Parts.Select(part => part.PartStableId).ToArray()).ToArray();
            var decoded = MapPackageBuildingStructureSidecar.Decode(structureSidecar, partIds);

            for (var index = 0; index < structures.Length; index++)
            {
                structures[index] = decoded[index];
            }
        }

        try
        {
            return document.Buildings.Select((building, index) => building.ToModel(structures[index])).ToArray();
        }
        catch (ArgumentException ex)
        {
            throw new FormatException($"Building metadata JSON holds an invalid building: {ex.Message}", ex);
        }
    }

    /// <summary>Returns the sidecar reference of a version 3 document, or null for versions 1 and 2.</summary>
    public static MapPackageBuildingStructureReference? ReadStructureReference(byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        return ParseDocument(bytes).Structure;
    }

    private static MapPackageBuildingDocument ParseDocument(byte[] bytes)
    {
        MapPackageBuildingDocument? document;
        try
        {
            document = JsonSerializer.Deserialize<MapPackageBuildingDocument>(bytes, SerializerOptions);
        }
        catch (JsonException ex)
        {
            throw new FormatException($"Building metadata JSON is malformed: {ex.Message}", ex);
        }

        if (document is null)
        {
            throw new FormatException("Building metadata JSON is empty.");
        }

        if (document.Version is not (DocumentVersion or RangedDocumentVersion or StructuredDocumentVersion))
        {
            throw new FormatException($"Building metadata document version {document.Version} is unsupported; expected {DocumentVersion}, {RangedDocumentVersion} or {StructuredDocumentVersion}.");
        }

        if (document.Buildings is null)
        {
            throw new FormatException("Building metadata JSON has no buildings list.");
        }

        if (document.Version == DocumentVersion
            && document.Buildings.Any(building => building?.Parts?.Any(part => part?.MeshRanges is not null) == true))
        {
            throw new FormatException($"Building metadata version {DocumentVersion} carries mesh ranges; ranges require version {RangedDocumentVersion}.");
        }

        if (document.Version is not StructuredDocumentVersion && document.Structure is not null)
        {
            throw new FormatException($"Building metadata version {document.Version} carries a structure reference; structure requires version {StructuredDocumentVersion}.");
        }

        if (document.Structure is { } reference && !string.Equals(reference.Path, MapPackageFormat.BuildingStructurePath, StringComparison.Ordinal))
        {
            throw new FormatException($"Building structure path '{reference.Path}' must be '{MapPackageFormat.BuildingStructurePath}'.");
        }

        if (document.Buildings.Any(building => building is null))
        {
            throw new FormatException("Building metadata JSON holds a null building entry.");
        }

        return document;
    }

    private static void VerifyStructureReference(MapPackageBuildingStructureReference reference, byte[] sidecar)
    {
        if (sidecar.LongLength != reference.ByteLength)
        {
            throw new FormatException($"Building structure sidecar has {sidecar.Length} bytes; the metadata declares {reference.ByteLength}.");
        }

        if (!string.Equals(Sha256Hex(sidecar), reference.Sha256, StringComparison.Ordinal))
        {
            throw new FormatException("Building structure sidecar SHA-256 does not match the metadata reference.");
        }
    }

    private static string Sha256Hex(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    public static byte[] EncodeMesh(BuildingMeshChunk chunk) => EncodeMesh(chunk, includeTextureCoordinates: false);

    /// <summary>When true, writes version 2 with texture coordinates; false writes the version 1 layout (position and normal only).</summary>
    public static byte[] EncodeMesh(BuildingMeshChunk chunk, bool includeTextureCoordinates)
    {
        ArgumentNullException.ThrowIfNull(chunk);
        var segments = chunk.Segments;
        if (segments.Count is < 1 or > MaxSegmentsPerChunk)
        {
            throw new FormatException($"Mesh chunk ({chunk.ChunkX}, {chunk.ChunkY}) has {segments.Count} segments; expected 1 to {MaxSegmentsPerChunk}.");
        }

        long vertexTotal = 0;
        long indexTotal = 0;
        foreach (var segment in segments)
        {
            ValidateSegmentCounts(segment.Vertices.Count, segment.Indices.Count, segment.Indices);
            vertexTotal += segment.Vertices.Count;
            indexTotal += segment.Indices.Count;
        }

        ValidateChunkTotals(vertexTotal, indexTotal);
        var vertexBytes = includeTextureCoordinates ? VertexBytes : LegacyVertexBytes;
        var total = ExpectedLength(segments.Count, vertexTotal, indexTotal, vertexBytes);
        var buffer = new byte[total];
        var span = buffer.AsSpan();
        MeshMagic.CopyTo(buffer, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(span[4..], includeTextureCoordinates ? (uint)MeshFormatVersion : (uint)LegacyMeshFormatVersion);
        BinaryPrimitives.WriteUInt32LittleEndian(span[8..], (uint)segments.Count);
        var offset = MeshHeaderBytes;
        foreach (var segment in segments)
        {
            BinaryPrimitives.WriteInt32LittleEndian(span[offset..], segment.MaterialVariant);
            BinaryPrimitives.WriteUInt32LittleEndian(span[(offset + 4)..], (uint)segment.Vertices.Count);
            BinaryPrimitives.WriteUInt32LittleEndian(span[(offset + 8)..], (uint)segment.Indices.Count);
            offset += 12;
            WriteFloat(span, ref offset, segment.MinX);
            WriteFloat(span, ref offset, segment.MinY);
            WriteFloat(span, ref offset, segment.MinZ);
            WriteFloat(span, ref offset, segment.MaxX);
            WriteFloat(span, ref offset, segment.MaxY);
            WriteFloat(span, ref offset, segment.MaxZ);
            foreach (var vertex in segment.Vertices)
            {
                WriteFloat(span, ref offset, vertex.X);
                WriteFloat(span, ref offset, vertex.Y);
                WriteFloat(span, ref offset, vertex.Z);
                WriteFloat(span, ref offset, vertex.NormalX);
                WriteFloat(span, ref offset, vertex.NormalY);
                WriteFloat(span, ref offset, vertex.NormalZ);
                if (includeTextureCoordinates)
                {
                    WriteFloat(span, ref offset, vertex.U);
                    WriteFloat(span, ref offset, vertex.V);
                }
            }

            foreach (var index in segment.Indices)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(span[offset..], index);
                offset += IndexBytes;
            }
        }

        return buffer;
    }

    public static BuildingMeshChunk DecodeMesh(byte[] bytes, int chunkX, int chunkY)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        if (bytes.Length < MeshHeaderBytes || !bytes.AsSpan(0, 4).SequenceEqual(MeshMagic))
        {
            throw new FormatException("Mesh file is missing the PBM1 magic header.");
        }

        var formatVersion = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(4));
        if (formatVersion is not (LegacyMeshFormatVersion or MeshFormatVersion))
        {
            throw new FormatException($"Mesh format version {formatVersion} is unsupported; expected {LegacyMeshFormatVersion} or {MeshFormatVersion}.");
        }

        var vertexBytes = formatVersion == MeshFormatVersion ? VertexBytes : LegacyVertexBytes;

        var segmentCount = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(8));
        if (segmentCount is < 1 or > MaxSegmentsPerChunk)
        {
            throw new FormatException($"Mesh segment count {segmentCount} is outside 1 to {MaxSegmentsPerChunk}.");
        }

        long vertexTotal = 0;
        long indexTotal = 0;
        long walk = MeshHeaderBytes;
        for (var s = 0; s < segmentCount; s++)
        {
            if (walk + SegmentHeaderBytes > bytes.Length)
            {
                throw new FormatException("Mesh file is truncated inside a segment header.");
            }

            var vertexCount = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan((int)walk + 4));
            var indexCount = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan((int)walk + 8));
            if (vertexCount is < 1 or > MaxVerticesPerSegment)
            {
                throw new FormatException($"Mesh segment {s} vertex count {vertexCount} is outside 1 to {MaxVerticesPerSegment}.");
            }

            if (indexCount == 0 || indexCount % 3 != 0)
            {
                throw new FormatException($"Mesh segment {s} index count {indexCount} must be a positive multiple of 3.");
            }

            vertexTotal += vertexCount;
            indexTotal += indexCount;
            ValidateChunkTotals(vertexTotal, indexTotal);
            walk += SegmentHeaderBytes + (long)vertexCount * vertexBytes + (long)indexCount * IndexBytes;
        }

        var expected = ExpectedLength((int)segmentCount, vertexTotal, indexTotal, vertexBytes);
        if (bytes.Length != expected || walk != expected)
        {
            throw new FormatException($"Mesh file length {bytes.Length} does not match the declared layout length {expected}.");
        }

        var segments = new List<BuildingMeshSegment>((int)segmentCount);
        var position = MeshHeaderBytes;
        for (var s = 0; s < segmentCount; s++)
        {
            var span = bytes.AsSpan(position);
            var materialVariant = BinaryPrimitives.ReadInt32LittleEndian(span);
            var vertexCount = (int)BinaryPrimitives.ReadUInt32LittleEndian(span[4..]);
            var indexCount = (int)BinaryPrimitives.ReadUInt32LittleEndian(span[8..]);
            var headerMin = ReadBounds(span[12..]);
            var headerMax = ReadBounds(span[24..]);
            var cursor = position + SegmentHeaderBytes;

            var vertices = new BuildingVertex[vertexCount];
            var minX = double.PositiveInfinity;
            var minY = double.PositiveInfinity;
            var minZ = double.PositiveInfinity;
            var maxX = double.NegativeInfinity;
            var maxY = double.NegativeInfinity;
            var maxZ = double.NegativeInfinity;
            for (var v = 0; v < vertexCount; v++)
            {
                var vertexSpan = bytes.AsSpan(cursor + v * vertexBytes, vertexBytes);
                var x = ReadFloat(vertexSpan);
                var y = ReadFloat(vertexSpan[4..]);
                var z = ReadFloat(vertexSpan[8..]);
                var nx = ReadFloat(vertexSpan[12..]);
                var ny = ReadFloat(vertexSpan[16..]);
                var nz = ReadFloat(vertexSpan[20..]);
                if (nx * nx + ny * ny + nz * nz <= 0)
                {
                    throw new FormatException($"Mesh segment {s} vertex {v} has a zero-length normal.");
                }

                var u = formatVersion == MeshFormatVersion ? ReadFloat(vertexSpan[24..]) : 0d;
                var textureV = formatVersion == MeshFormatVersion ? ReadFloat(vertexSpan[28..]) : 0d;
                vertices[v] = new BuildingVertex(x, y, z, nx, ny, nz, u, textureV);
                minX = Math.Min(minX, x);
                minY = Math.Min(minY, y);
                minZ = Math.Min(minZ, z);
                maxX = Math.Max(maxX, x);
                maxY = Math.Max(maxY, y);
                maxZ = Math.Max(maxZ, z);
            }

            if (minX != headerMin[0] || minY != headerMin[1] || minZ != headerMin[2]
                || maxX != headerMax[0] || maxY != headerMax[1] || maxZ != headerMax[2])
            {
                throw new FormatException($"Mesh segment {s} header bounds do not equal the widened vertex bounds.");
            }

            cursor += vertexCount * vertexBytes;
            var indices = new uint[indexCount];
            for (var i = 0; i < indexCount; i++)
            {
                var index = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(cursor + i * IndexBytes));
                if (index >= vertexCount)
                {
                    throw new FormatException($"Mesh segment {s} index {index} is outside its {vertexCount} vertices.");
                }

                indices[i] = index;
            }

            segments.Add(new BuildingMeshSegment(
                materialVariant,
                vertices,
                indices,
                headerMin[0],
                headerMin[1],
                headerMin[2],
                headerMax[0],
                headerMax[1],
                headerMax[2]));
            position = cursor + indexCount * IndexBytes;
        }

        return new BuildingMeshChunk(chunkX, chunkY, segments);
    }

    private static void ValidateSegmentCounts(int vertexCount, int indexCount, IReadOnlyList<uint> indices)
    {
        if (vertexCount is < 1 or > MaxVerticesPerSegment)
        {
            throw new FormatException($"Mesh segment vertex count {vertexCount} is outside 1 to {MaxVerticesPerSegment}.");
        }

        if (indexCount == 0 || indexCount % 3 != 0)
        {
            throw new FormatException($"Mesh segment index count {indexCount} must be a positive multiple of 3.");
        }

        foreach (var index in indices)
        {
            if (index >= vertexCount)
            {
                throw new FormatException($"Mesh segment index {index} is outside its {vertexCount} vertices.");
            }
        }
    }

    private static void ValidateChunkTotals(long vertexTotal, long indexTotal)
    {
        if (vertexTotal > MaxVerticesPerChunk || indexTotal > MaxIndicesPerChunk)
        {
            throw new FormatException($"Mesh chunk exceeds limits: {vertexTotal} vertices (max {MaxVerticesPerChunk}), {indexTotal} indices (max {MaxIndicesPerChunk}).");
        }
    }

    private static long ExpectedLength(int segmentCount, long vertexTotal, long indexTotal, int vertexBytes) =>
        checked(MeshHeaderBytes + (long)segmentCount * SegmentHeaderBytes + vertexTotal * vertexBytes + indexTotal * IndexBytes);

    private static void WriteFloat(Span<byte> span, ref int offset, double value)
    {
        var single = (float)value;
        if (!float.IsFinite(single))
        {
            throw new FormatException($"Mesh value {value} is not representable as a finite float32.");
        }

        BinaryPrimitives.WriteSingleLittleEndian(span[offset..], single);
        offset += 4;
    }

    private static double ReadFloat(ReadOnlySpan<byte> span)
    {
        var value = BinaryPrimitives.ReadSingleLittleEndian(span);
        if (!float.IsFinite(value))
        {
            throw new FormatException("Mesh contains a non-finite float32 value.");
        }

        return value;
    }

    private static double[] ReadBounds(ReadOnlySpan<byte> span)
    {
        var bounds = new double[3];
        for (var i = 0; i < 3; i++)
        {
            bounds[i] = ReadFloat(span[(i * 4)..]);
        }

        return bounds;
    }
}

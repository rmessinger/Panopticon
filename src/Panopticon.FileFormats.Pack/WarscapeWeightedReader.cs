#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Numerics;

namespace Panopticon.FileFormats.Pack;

/// <summary>Parses both <c>.variant_weighted_mesh</c> layouts. Layout selection lives in <see cref="WarscapeWeightedMeshFile"/>.</summary>
internal static class WarscapeWeightedReader
{
    /// <summary>Signature at offset 0 of the magic layout and at the start of every equipment record.</summary>
    internal const uint Signature = 0x12345678;

    internal const uint MagicLayoutVersion = 1;

    internal const uint EquipmentVersion = 5;

    internal const int MaxInfluences = 8;

    internal const double WeightSumTolerance = 0.001;

    /// <summary>
    /// Shannon entropy in bits per byte above which a no-magic file is reported as a high-entropy payload.
    /// Measured on the installed no-magic files: 224 at 7.998 to 8.000; the other 13 at 5.90 to 6.66.
    /// </summary>
    internal const double HighEntropyBitsPerByte = 7.5;

    // Smallest encodings of each record, used to reject a count before its block is allocated.
    private const int FloatParameterMinBytes = 2 + 4;
    private const int VectorParameterMinBytes = 2 + 16;
    private const int PartTableMinBytes = 2 + 4 + 4;
    private const int InfluenceBytes = 32;
    private const int VertexTailBytes = 16;
    private const int VertexHeaderBytes = 36;
    private const int MinVertexBytes = VertexHeaderBytes + InfluenceBytes + VertexTailBytes;
    private const int EquipmentMinBytes = 4 + 4 + 2 + 4;

    internal static bool HasSignature(byte[] bytes)
    {
        return bytes.Length >= 4 && BinaryPrimitives.ReadUInt32LittleEndian(bytes) == Signature;
    }

    internal static WarscapeWeightedMeshFile ReadMagicLayout(byte[] bytes, string path)
    {
        var reader = new WarscapeWeightedByteReader(bytes, path);
        reader.Skip(4);
        uint version = reader.ReadUInt32();
        if (version != MagicLayoutVersion)
        {
            throw reader.Invalid($"unsupported magic layout version {version}; expected {MagicLayoutVersion}");
        }

        IReadOnlyList<WarscapeRigidFloatParameter> floatParameters = ReadFloatParameters(reader);
        IReadOnlyList<WarscapeRigidVectorParameter> vectorParameters = ReadVectorParameters(reader);
        (IReadOnlyList<WarscapeWeightedPart> parts, IReadOnlyList<WarscapeWeightedEquipment> equipment) = ReadPartsAndEquipment(reader);

        return WarscapeWeightedMeshFile.Create(
            path,
            WarscapeWeightedLayout.Magic,
            floatParameters,
            vectorParameters,
            parts,
            equipment);
    }

    /// <summary>Returns null when the bytes do not parse exactly as the headerless layout.</summary>
    internal static WarscapeWeightedMeshFile? TryReadHeaderless(byte[] bytes, string path)
    {
        var reader = new WarscapeWeightedByteReader(bytes, path);
        try
        {
            (IReadOnlyList<WarscapeWeightedPart> parts, IReadOnlyList<WarscapeWeightedEquipment> equipment) = ReadPartsAndEquipment(reader);
            return WarscapeWeightedMeshFile.Create(
                path,
                WarscapeWeightedLayout.Headerless,
                Array.Empty<WarscapeRigidFloatParameter>(),
                Array.Empty<WarscapeRigidVectorParameter>(),
                parts,
                equipment);
        }
        catch (InvalidDataException)
        {
            return null;
        }
    }

    /// <summary>Shannon entropy of the bytes in bits per byte. Zero for an empty array.</summary>
    internal static double ShannonBitsPerByte(byte[] bytes)
    {
        if (bytes.Length == 0)
        {
            return 0;
        }

        Span<int> counts = stackalloc int[256];
        foreach (byte value in bytes)
        {
            counts[value]++;
        }

        double entropy = 0;
        foreach (int count in counts)
        {
            if (count == 0)
            {
                continue;
            }

            double probability = (double)count / bytes.Length;
            entropy -= probability * Math.Log2(probability);
        }

        return entropy;
    }

    private static IReadOnlyList<WarscapeRigidFloatParameter> ReadFloatParameters(WarscapeWeightedByteReader reader)
    {
        uint count = reader.ReadUInt32();
        reader.Require((long)count * FloatParameterMinBytes, "float parameter block");
        var parameters = new List<WarscapeRigidFloatParameter>((int)count);
        for (uint index = 0; index < count; index++)
        {
            string name = reader.ReadString();
            parameters.Add(new WarscapeRigidFloatParameter(name, reader.ReadSingle()));
        }

        return parameters;
    }

    private static IReadOnlyList<WarscapeRigidVectorParameter> ReadVectorParameters(WarscapeWeightedByteReader reader)
    {
        uint count = reader.ReadUInt32();
        reader.Require((long)count * VectorParameterMinBytes, "vector parameter block");
        var parameters = new List<WarscapeRigidVectorParameter>((int)count);
        for (uint index = 0; index < count; index++)
        {
            string name = reader.ReadString();
            var value = new Vector4(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
            parameters.Add(new WarscapeRigidVectorParameter(name, value));
        }

        return parameters;
    }

    /// <summary>Reads the part table, the parts, the equipment count and records, then requires the end of the file.</summary>
    private static (IReadOnlyList<WarscapeWeightedPart> Parts, IReadOnlyList<WarscapeWeightedEquipment> Equipment) ReadPartsAndEquipment(
        WarscapeWeightedByteReader reader)
    {
        IReadOnlyList<WarscapeWeightedPart> parts = ReadParts(reader);
        IReadOnlyList<WarscapeWeightedEquipment> equipment = ReadEquipment(reader);

        reader.Context = null;
        if (reader.Remaining != 0)
        {
            throw reader.Invalid($"{reader.Remaining} trailing bytes follow the equipment records");
        }

        return (parts, equipment);
    }

    private static IReadOnlyList<WarscapeWeightedPart> ReadParts(WarscapeWeightedByteReader reader)
    {
        uint partCount = reader.ReadUInt32();
        reader.Require((long)partCount * PartTableMinBytes, "part table");
        var table = new List<(string Name, uint VertexCount, uint IndexCount)>((int)partCount);
        for (uint index = 0; index < partCount; index++)
        {
            string name = reader.ReadString();
            uint vertexCount = reader.ReadUInt32();
            uint indexCount = reader.ReadUInt32();
            table.Add((name, vertexCount, indexCount));
        }

        var parts = new List<WarscapeWeightedPart>(table.Count);
        for (int partIndex = 0; partIndex < table.Count; partIndex++)
        {
            (string name, uint vertexCount, uint indexCount) = table[partIndex];
            reader.Context = $"part {partIndex} '{name}'";

            uint vertexField = reader.ReadUInt32();
            if (vertexField != vertexCount)
            {
                throw reader.Invalid($"vertex count {vertexField} does not match the table count {vertexCount}");
            }

            IReadOnlyList<WarscapeWeightedVertex> vertices = ReadVertices(reader, vertexCount);

            uint indexField = reader.ReadUInt32();
            if (indexField != indexCount)
            {
                throw reader.Invalid($"index count {indexField} does not match the table count {indexCount}");
            }

            IReadOnlyList<uint> indices = ReadIndices(reader, indexCount, vertexCount);
            parts.Add(new WarscapeWeightedPart(name, vertices, indices));
        }

        return parts;
    }

    private static IReadOnlyList<WarscapeWeightedVertex> ReadVertices(WarscapeWeightedByteReader reader, uint count)
    {
        reader.Require((long)count * MinVertexBytes, "vertex block");
        var vertices = new List<WarscapeWeightedVertex>((int)count);
        for (uint index = 0; index < count; index++)
        {
            var textureCoordinates = new Vector2(reader.ReadSingle(), reader.ReadSingle());
            Vector3 vectorA = ReadVector3(reader);
            Vector3 vectorB = ReadVector3(reader);

            uint influenceCount = reader.ReadUInt32();
            if (influenceCount is 0 or > MaxInfluences)
            {
                throw reader.Invalid($"vertex {index} influence count {influenceCount} is outside 1 to {MaxInfluences}");
            }

            IReadOnlyList<WarscapeWeightedInfluence> influences = ReadInfluences(reader, influenceCount, index);

            if (!reader.ConsumeZeroBlock(VertexTailBytes))
            {
                throw reader.Invalid($"vertex {index} tail is not {VertexTailBytes} zero bytes");
            }

            vertices.Add(new WarscapeWeightedVertex(textureCoordinates, vectorA, vectorB, influences));
        }

        return vertices;
    }

    private static IReadOnlyList<WarscapeWeightedInfluence> ReadInfluences(WarscapeWeightedByteReader reader, uint count, uint vertexIndex)
    {
        var influences = new List<WarscapeWeightedInfluence>((int)count);
        double weightSum = 0;
        for (int index = 0; index < count; index++)
        {
            uint joint = reader.ReadUInt32();
            Vector3 position = ReadVector3(reader);
            Vector3 normal = ReadVector3(reader);
            float weight = reader.ReadSingle();
            if (!float.IsFinite(weight) || weight < 0)
            {
                throw reader.Invalid($"vertex {vertexIndex} influence {index} weight {weight} is negative or not finite");
            }

            weightSum += weight;
            influences.Add(new WarscapeWeightedInfluence(joint, position, normal, weight));
        }

        if (Math.Abs(weightSum - 1) > WeightSumTolerance)
        {
            throw reader.Invalid($"vertex {vertexIndex} weights sum to {weightSum}, not 1 within {WeightSumTolerance}");
        }

        return influences;
    }

    private static IReadOnlyList<uint> ReadIndices(WarscapeWeightedByteReader reader, uint count, uint vertexCount)
    {
        if (count % 3 != 0)
        {
            throw reader.Invalid($"index count {count} is not divisible by 3");
        }

        reader.Require((long)count * 4, "index block");
        var indices = new uint[count];
        for (int index = 0; index < indices.Length; index++)
        {
            uint value = reader.ReadUInt32();
            if (value >= vertexCount)
            {
                throw reader.Invalid($"index {value} at position {index} is not below the vertex count {vertexCount}");
            }

            indices[index] = value;
        }

        return indices;
    }

    private static IReadOnlyList<WarscapeWeightedEquipment> ReadEquipment(WarscapeWeightedByteReader reader)
    {
        uint count = reader.ReadUInt32();
        reader.Require((long)count * EquipmentMinBytes, "equipment block");
        var equipment = new List<WarscapeWeightedEquipment>((int)count);
        for (uint index = 0; index < count; index++)
        {
            reader.Context = $"equipment {index}";
            uint magic = reader.ReadUInt32();
            if (magic != Signature)
            {
                throw reader.Invalid($"magic 0x{magic:X8} is not 0x12345678");
            }

            uint version = reader.ReadUInt32();
            if (version != EquipmentVersion)
            {
                throw reader.Invalid($"version {version} is not {EquipmentVersion}");
            }

            string name = reader.ReadString();
            uint code = reader.ReadUInt32();
            reader.Context = $"equipment {index} '{name}'";
            WarscapeRigidMesh mesh = ReadEquipmentBody(reader);
            equipment.Add(new WarscapeWeightedEquipment(name, code, mesh));
        }

        return equipment;
    }

    /// <summary>
    /// Reads an equipment mesh body with the rigid reader, which takes a byte array of its own. The unread bytes are
    /// copied into it, and the consumed length is then skipped here.
    /// </summary>
    private static WarscapeRigidMesh ReadEquipmentBody(WarscapeWeightedByteReader reader)
    {
        int bodyStart = reader.Position;
        var rigid = new WarscapeRigidByteReader(reader.RemainingBytes(), reader.SourcePath);
        try
        {
            WarscapeRigidMesh mesh = WarscapeRigidMesh.ReadBody(rigid, EquipmentVersion);
            reader.Skip(rigid.Position);
            return mesh;
        }
        catch (InvalidDataException exception)
        {
            throw new InvalidDataException(
                $"WEIGHTED '{reader.SourcePath}' at offset {bodyStart}, {reader.Context}: mesh body failed: {exception.Message}",
                exception);
        }
    }

    private static Vector3 ReadVector3(WarscapeWeightedByteReader reader)
    {
        return new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
    }
}

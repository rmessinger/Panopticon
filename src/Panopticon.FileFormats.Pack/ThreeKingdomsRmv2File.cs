#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Text;

namespace Panopticon.FileFormats.Pack;

/// <summary>Reads static THREE KINGDOMS RMV2 version 7 and 8 models.</summary>
public sealed class ThreeKingdomsRmv2File
{
    private const int HeaderSize = 140;
    private const int LodHeaderSize = 28;
    private const int MeshHeaderSize = 48;
    private const int MaterialHeaderSize = 940;

    private ThreeKingdomsRmv2File(string path, uint version, string skeletonName, IReadOnlyList<ThreeKingdomsRmv2Lod> lods)
    {
        Path = path;
        Version = version;
        SkeletonName = skeletonName;
        Lods = lods;
    }

    /// <summary>Source path supplied to the reader.</summary>
    public string Path { get; }

    /// <summary>RMV2 file version.</summary>
    public uint Version { get; }

    /// <summary>Model skeleton name.</summary>
    public string SkeletonName { get; }

    /// <summary>Model LODs in file order.</summary>
    public IReadOnlyList<ThreeKingdomsRmv2Lod> Lods { get; }

    /// <summary>Reads a model from a stream, including non-seekable streams.</summary>
    public static ThreeKingdomsRmv2File Read(Stream stream, string path)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(path);
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        byte[] data = memory.ToArray();

        if (data.Length < 4)
        {
            throw new InvalidDataException($"RMV2 '{path}' is truncated before its 4-byte signature.");
        }

        if (!data.AsSpan(0, 4).SequenceEqual("RMV2"u8))
        {
            throw new NotSupportedException($"'{path}' has an invalid RMV2 signature at offset 0.");
        }

        RequireBytes(data, 0, HeaderSize, path, "header");
        uint version = ReadUInt32(data, 4);
        if (version is not (7 or 8))
        {
            throw new NotSupportedException($"'{path}' has version {version} at offset 4; supported versions are 7 and 8.");
        }

        uint lodField = ReadUInt32(data, 8);
        if ((lodField >> 16) != 0)
        {
            throw new NotSupportedException($"'{path}' has unsupported LOD count field 0x{lodField:X8} at offset 8.");
        }

        if (lodField > 16)
        {
            throw new InvalidDataException($"RMV2 '{path}' LOD count {lodField} exceeds 16.");
        }

        int lodCount = (int)lodField;
        RequireBytes(data, HeaderSize, (long)lodCount * LodHeaderSize, path, "LOD table");
        string skeletonName = ReadString(data, 12, 128);
        var lods = new List<ThreeKingdomsRmv2Lod>(lodCount);
        for (int lodIndex = 0; lodIndex < lodCount; lodIndex++)
        {
            lods.Add(ReadLod(data, path, version, lodIndex));
        }

        return new ThreeKingdomsRmv2File(path, version, skeletonName, lods);
    }

    private static ThreeKingdomsRmv2Lod ReadLod(byte[] data, string path, uint version, int lodIndex)
    {
        int headerOffset = HeaderSize + lodIndex * LodHeaderSize;
        uint meshCount = ReadUInt32(data, headerOffset);
        float distance = ReadSingle(data, headerOffset + 16);
        uint authoredIndex = ReadUInt32(data, headerOffset + 20);
        uint firstMeshOffset = ReadUInt32(data, headerOffset + 12);
        if (meshCount > 100000)
        {
            throw new InvalidDataException($"RMV2 '{path}' LOD {lodIndex} mesh count is out of range.");
        }

        var meshes = new List<ThreeKingdomsRmv2Mesh>((int)meshCount);
        long meshOffset = firstMeshOffset;
        for (int meshIndex = 0; meshIndex < meshCount; meshIndex++)
        {
            ThreeKingdomsRmv2Mesh mesh = ReadMesh(data, path, version, lodIndex, meshIndex, meshOffset);
            meshes.Add(mesh);
            meshOffset += mesh.SectionSize;
        }

        return new ThreeKingdomsRmv2Lod(distance, authoredIndex, meshes);
    }

    private static ThreeKingdomsRmv2Mesh ReadMesh(byte[] data, string path, uint version, int lodIndex, int meshIndex, long offset)
    {
        RequireMeshBytes(data, path, lodIndex, meshIndex, offset, MeshHeaderSize, "mesh header");
        int baseOffset = (int)offset;
        ushort materialType = ReadUInt16(data, baseOffset);
        uint sectionSize = ReadUInt32(data, baseOffset + 4);
        uint vertexOffset = ReadUInt32(data, baseOffset + 8);
        uint vertexCount = ReadUInt32(data, baseOffset + 12);
        uint indexOffset = ReadUInt32(data, baseOffset + 16);
        uint indexCount = ReadUInt32(data, baseOffset + 20);
        InvalidDataException ThrowMeshError(string message)
        {
            return new InvalidDataException($"RMV2 '{path}' LOD {lodIndex} mesh {meshIndex} at offset {offset}: {message}");
        }

        if (sectionSize < MeshHeaderSize || offset + sectionSize > data.Length)
        {
            throw ThrowMeshError($"section size {sectionSize} runs past file or is smaller than header.");
        }

        bool supportedMaterial = materialType is 65 or 68;
        if (!supportedMaterial)
        {
            return new ThreeKingdomsRmv2Mesh(
                meshIndex,
                offset,
                materialType,
                0,
                0,
                false,
                string.Empty,
                string.Empty,
                string.Empty,
                Vector3.Zero,
                Array.Empty<(uint, string)>(),
                Array.Empty<ThreeKingdomsRmv2Vertex>(),
                (int)Math.Min(vertexCount, int.MaxValue),
                (int)Math.Min(indexCount, int.MaxValue),
                Array.Empty<ushort>(),
                sectionSize);
        }

        if (vertexOffset > sectionSize)
        {
            throw ThrowMeshError("vertex offset is outside section.");
        }

        MaterialFields material = ReadMaterialFields(data, baseOffset, sectionSize, vertexOffset, ThrowMeshError);
        int stride = ValidateVertexBlock(vertexOffset, vertexCount, indexOffset, sectionSize, ThrowMeshError);
        ushort[] indices = ReadIndices(data, baseOffset, indexOffset, indexCount, vertexCount, sectionSize, ThrowMeshError);
        bool supportedLayout = IsSupportedLayout(version, material.VertexFormat, stride);
        IReadOnlyList<ThreeKingdomsRmv2Vertex> vertices = supportedLayout
            ? DecodeVertices(data, baseOffset, vertexOffset, (int)vertexCount, stride, material.VertexFormat, ThrowMeshError)
            : Array.Empty<ThreeKingdomsRmv2Vertex>();

        return new ThreeKingdomsRmv2Mesh(
            meshIndex, offset, materialType, material.VertexFormat, stride, supportedLayout,
            material.ShaderName, material.ModelName, material.TextureDirectory, material.Pivot,
            material.Textures, vertices, (int)vertexCount, indices.Length, indices, sectionSize);
    }

    private static MaterialFields ReadMaterialFields(byte[] data, int baseOffset, uint sectionSize, uint vertexOffset, Func<string, InvalidDataException> error)
    {
        if (sectionSize < MaterialHeaderSize)
        {
            throw error("material metadata is truncated.");
        }

        uint attachmentCount = ReadUInt32(data, baseOffset + 792);
        uint textureCount = ReadUInt32(data, baseOffset + 796);
        long textureOffset = baseOffset + MaterialHeaderSize + 84L * attachmentCount;
        if (textureOffset + 260L * textureCount > baseOffset + vertexOffset)
        {
            throw error("texture block overruns vertex offset.");
        }

        IReadOnlyList<(uint Type, string Path)> textures = ReadTextures(data, textureOffset, textureCount);
        return new MaterialFields(
            ReadUInt16(data, baseOffset + 80),
            ReadString(data, baseOffset + 48, 12),
            ReadString(data, baseOffset + 82, 32),
            ReadString(data, baseOffset + 114, 256),
            new Vector3(ReadSingle(data, baseOffset + 628), ReadSingle(data, baseOffset + 632), ReadSingle(data, baseOffset + 636)),
            textures);
    }

    private static IReadOnlyList<(uint Type, string Path)> ReadTextures(byte[] data, long textureOffset, uint textureCount)
    {
        if (textureCount > int.MaxValue)
        {
            throw new InvalidDataException("Texture count is too large.");
        }

        var textures = new List<(uint Type, string Path)>((int)textureCount);
        for (int index = 0; index < textureCount; index++)
        {
            int offset = checked((int)(textureOffset + index * 260L));
            textures.Add((ReadUInt32(data, offset), ReadString(data, offset + 4, 256)));
        }

        return textures;
    }

    private static int ValidateVertexBlock(uint vertexOffset, uint vertexCount, uint indexOffset, uint sectionSize, Func<string, InvalidDataException> error)
    {
        if (vertexOffset > sectionSize || indexOffset < vertexOffset || indexOffset > sectionSize)
        {
            throw error("vertex/index offsets are outside section.");
        }

        if (vertexCount > int.MaxValue)
        {
            throw error("vertex count is too large.");
        }

        if (vertexCount == 0)
        {
            return 0;
        }

        uint vertexBytes = indexOffset - vertexOffset;
        if (vertexBytes % vertexCount != 0)
        {
            throw error("vertex stride is not exact.");
        }

        return (int)(vertexBytes / vertexCount);
    }

    private static ushort[] ReadIndices(byte[] data, int baseOffset, uint indexOffset, uint indexCount, uint vertexCount, uint sectionSize, Func<string, InvalidDataException> error)
    {
        if (indexOffset + 2L * indexCount > sectionSize)
        {
            throw error("index block runs past section.");
        }

        if (indexCount % 3 != 0)
        {
            throw error($"index count {indexCount} is not a multiple of 3.");
        }

        if (indexCount > int.MaxValue)
        {
            throw error("index count is too large.");
        }

        var indices = new ushort[(int)indexCount];
        for (int indexPosition = 0; indexPosition < indices.Length; indexPosition++)
        {
            ushort index = ReadUInt16(data, baseOffset + (int)indexOffset + indexPosition * 2);
            if (index >= vertexCount)
            {
                throw error($"index {index} is outside vertex count {vertexCount}.");
            }

            indices[indexPosition] = index;
        }

        return indices;
    }

    private static IReadOnlyList<ThreeKingdomsRmv2Vertex> DecodeVertices(byte[] data, int baseOffset, uint vertexOffset, int vertexCount, int stride, ushort format, Func<string, InvalidDataException> error)
    {
        var vertices = new ThreeKingdomsRmv2Vertex[vertexCount];
        for (int vertexIndex = 0; vertexIndex < vertexCount; vertexIndex++)
        {
            int offset = baseOffset + (int)vertexOffset + vertexIndex * stride;
            Vector3 position = ReadPosition(data, offset);
            vertices[vertexIndex] = format switch
            {
                0 => DecodeFormat0(data, offset, position),
                3 => DecodeFormat3(data, offset, position),
                4 => DecodeFormat4(data, offset, position, vertexIndex, error),
                _ => throw new InvalidOperationException($"Unsupported vertex format {format}.")
            };
        }

        return vertices;
    }

    private static ThreeKingdomsRmv2Vertex DecodeFormat0(byte[] data, int offset, Vector3 position)
    {
        return new ThreeKingdomsRmv2Vertex(
            position,
            ReadPacked(data, offset + 16, true),
            ReadPacked(data, offset + 20, true),
            ReadPacked(data, offset + 24, true),
            new Vector2(ReadHalf(data, offset + 8), ReadHalf(data, offset + 10)),
            new Vector2(ReadHalf(data, offset + 12), ReadHalf(data, offset + 14)),
            Array.Empty<byte>(),
            Array.Empty<float>());
    }

    private static ThreeKingdomsRmv2Vertex DecodeFormat3(byte[] data, int offset, Vector3 position)
    {
        // Byte +11 is a stored second weight that is zero in measured files and ignored by the shader.
        float weight0 = data[offset + 10] / 255f;
        return new ThreeKingdomsRmv2Vertex(
            position,
            ReadPacked(data, offset + 12, false),
            ReadPacked(data, offset + 24, false),
            ReadPacked(data, offset + 20, false),
            new Vector2(ReadHalf(data, offset + 16), ReadHalf(data, offset + 18)),
            null,
            new[] { data[offset + 8], data[offset + 9] },
            new[] { weight0, 1 - weight0 });
    }

    private static ThreeKingdomsRmv2Vertex DecodeFormat4(byte[] data, int offset, Vector3 position, int vertexIndex, Func<string, InvalidDataException> error)
    {
        // Measured weight sums are 252..255; normalizing by the integer sum makes effective weights total 1.
        int weightSum = data[offset + 12] + data[offset + 13] + data[offset + 14] + data[offset + 15];
        if (weightSum == 0)
        {
            throw error($"vertex {vertexIndex} has zero bone weight sum.");
        }

        var weights = new float[4];
        for (int influence = 0; influence < weights.Length; influence++)
        {
            weights[influence] = data[offset + 12 + influence] / (float)weightSum;
        }

        return new ThreeKingdomsRmv2Vertex(
            position,
            ReadPacked(data, offset + 16, false),
            ReadPacked(data, offset + 28, false),
            ReadPacked(data, offset + 24, false),
            new Vector2(ReadHalf(data, offset + 20), ReadHalf(data, offset + 22)),
            null,
            new[] { data[offset + 8], data[offset + 9], data[offset + 10], data[offset + 11] },
            weights);
    }

    private static Vector3 ReadPosition(byte[] data, int offset)
    {
        float scale = ReadHalf(data, offset + 6);
        if (scale == 0)
        {
            scale = 1;
        }

        return new Vector3(ReadHalf(data, offset) * scale, ReadHalf(data, offset + 2) * scale, ReadHalf(data, offset + 4) * scale);
    }

    private static bool IsSupportedLayout(uint version, ushort format, int stride)
    {
        return version switch
        {
            7 => (format, stride) is (0, 32) or (3, 28) or (4, 32),
            8 => (format, stride) is (0, 32) or (3, 32) or (4, 36),
            _ => false
        };
    }

    private static Vector3 ReadPacked(byte[] data, int offset, bool reversed)
    {
        float x = data[offset] / 255f * 2 - 1;
        float y = data[offset + 1] / 255f * 2 - 1;
        float z = data[offset + 2] / 255f * 2 - 1;
        return reversed ? new Vector3(z, y, x) : new Vector3(x, y, z);
    }

    private static float ReadHalf(byte[] data, int offset)
    {
        return (float)BitConverter.UInt16BitsToHalf(ReadUInt16(data, offset));
    }

    private static ushort ReadUInt16(byte[] data, int offset)
    {
        return BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(offset, 2));
    }

    private static uint ReadUInt32(byte[] data, int offset)
    {
        return BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset, 4));
    }

    private static float ReadSingle(byte[] data, int offset)
    {
        return BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(offset, 4));
    }

    private static string ReadString(byte[] data, int offset, int length)
    {
        int terminator = Array.IndexOf(data, (byte)0, offset, length);
        if (terminator < 0)
        {
            terminator = offset + length;
        }

        return Encoding.UTF8.GetString(data, offset, terminator - offset);
    }

    private static void RequireBytes(byte[] data, long offset, long length, string path, string field)
    {
        if (offset < 0 || length < 0 || offset + length > data.Length)
        {
            throw new InvalidDataException($"RMV2 '{path}' {field} at offset {offset} needs {length} bytes; file has {data.Length}.");
        }
    }

    private static void RequireMeshBytes(byte[] data, string path, int lodIndex, int meshIndex, long offset, long length, string field)
    {
        if (offset < 0 || length < 0 || offset + length > data.Length)
        {
            throw new InvalidDataException($"RMV2 '{path}' LOD {lodIndex} mesh {meshIndex} at offset {offset}: {field} is truncated.");
        }
    }

    private readonly struct MaterialFields
    {
        public MaterialFields(
            ushort vertexFormat,
            string shaderName,
            string modelName,
            string textureDirectory,
            Vector3 pivot,
            IReadOnlyList<(uint Type, string Path)> textures)
        {
            VertexFormat = vertexFormat;
            ShaderName = shaderName;
            ModelName = modelName;
            TextureDirectory = textureDirectory;
            Pivot = pivot;
            Textures = textures;
        }

        public ushort VertexFormat { get; }
        public string ShaderName { get; }
        public string ModelName { get; }
        public string TextureDirectory { get; }
        public Vector3 Pivot { get; }
        public IReadOnlyList<(uint Type, string Path)> Textures { get; }
    }
}

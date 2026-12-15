#nullable enable

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Panopticon.Content.Importing.Maps;

namespace Panopticon.Content.Importing.MapSources.Package;

/// <summary>
/// Binary building structure sidecar (PBS1, <see cref="MapPackageFormat.BuildingStructurePath"/>). Integers are little-endian;
/// varints are unsigned LEB128, and signed values are zigzag encoded first.
/// <code>
/// header:   "PBS1", u32 format version (1), u32 building count, u32 string count,
///           strings (varint byte length, UTF-8 bytes; material rule names),
///           u64 record offset per building, in buildings.json order
/// record:   u8 0 (no structure), or u8 1 followed by:
///           f64 storey height, f64 cell size, varint storey count, u8 material class,
///           varint material rule index, varint section count, sections, varint element count, elements
/// section:  u8 kind (0 Storey, 1 Roof), varint part index, zigzag cell X, zigzag cell Y, varint storey,
///           u8 mask bits (bit b names lattice cell (2X + (b &amp; 1), 2Y + (b &gt;&gt; 1))),
///           varint range count, ranges of (varint segment, varint first index, varint index count)
/// element:  varint id, u8 kind, varint section index plus one (0 for Foundation),
///           varint strength, varint support count, supports as ascending ids: the first absolute, the rest deltas
/// </code>
/// Section ids are not stored. Each is "&lt;part stable id&gt;/&lt;cellX&gt;,&lt;cellY&gt;/&lt;storey&gt;", composed from the building's
/// part list at decode. Encoding rejects any section id that differs from that composition.
/// </summary>
public static class MapPackageBuildingStructureSidecar
{
    public const uint FormatVersion = 1;

    private const byte NoStructureFlag = 0;
    private const byte StructureFlag = 1;
    private const int MaskBits = 4;
    private const int LatticeCellsPerCellAxis = BuildingStructure.LatticeCellsPerCellAxis;
    private const int MaxRecordsPerBuilding = int.MaxValue / 4;

    private static readonly byte[] Magic = "PBS1"u8.ToArray();

    public static byte[] Encode(IReadOnlyList<GeneratedBuilding> buildings)
    {
        ArgumentNullException.ThrowIfNull(buildings);
        var rules = new List<string>();
        var ruleIndex = new Dictionary<string, int>(StringComparer.Ordinal);
        var records = new List<byte[]>(buildings.Count);

        foreach (var building in buildings)
        {
            records.Add(building.Structure is null ? [NoStructureFlag] : EncodeRecord(building, ruleIndex, rules));
        }

        using var header = new MemoryStream();
        header.Write(Magic);
        WriteU32(header, FormatVersion);
        WriteU32(header, (uint)buildings.Count);
        WriteU32(header, (uint)rules.Count);

        foreach (var rule in rules)
        {
            var bytes = Encoding.UTF8.GetBytes(rule);
            WriteVarint(header, (ulong)bytes.Length);
            header.Write(bytes);
        }

        var cursor = header.Length + (8L * buildings.Count);

        foreach (var record in records)
        {
            WriteU64(header, (ulong)cursor);
            cursor += record.Length;
        }

        foreach (var record in records)
        {
            header.Write(record);
        }

        return header.ToArray();
    }

    /// <summary>Decodes the sidecar. Part stable ids are listed per building in buildings.json order.</summary>
    public static IReadOnlyList<BuildingStructure?> Decode(byte[] bytes, IReadOnlyList<IReadOnlyList<string>> partStableIds)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        ArgumentNullException.ThrowIfNull(partStableIds);
        var reader = new Reader(bytes);

        if (!reader.ReadBytes(4).SequenceEqual(Magic))
        {
            throw new FormatException("Building structure sidecar is missing the PBS1 magic header.");
        }

        var version = reader.ReadU32();

        if (version != FormatVersion)
        {
            throw new FormatException($"Building structure sidecar version {version} is unsupported; expected {FormatVersion}.");
        }

        var buildingCount = reader.ReadU32();

        if (buildingCount != partStableIds.Count)
        {
            throw new FormatException($"Building structure sidecar holds {buildingCount} buildings; the metadata lists {partStableIds.Count}.");
        }

        var ruleCount = reader.ReadU32();
        var rules = new string[ruleCount];

        for (var index = 0; index < rules.Length; index++)
        {
            rules[index] = reader.ReadString();
        }

        var offsets = new long[buildingCount];

        for (var index = 0; index < offsets.Length; index++)
        {
            var offset = reader.ReadU64();

            if (offset > (ulong)bytes.Length)
            {
                throw new FormatException($"Building structure record {index} offset {offset} is outside the {bytes.Length}-byte sidecar.");
            }

            offsets[index] = (long)offset;
        }

        var structures = new BuildingStructure?[buildingCount];

        for (var index = 0; index < structures.Length; index++)
        {
            reader.Seek(offsets[index]);
            var flag = reader.ReadByte();

            structures[index] = flag switch
            {
                NoStructureFlag => null,
                StructureFlag => DecodeRecord(reader, partStableIds[index], rules),
                _ => throw new FormatException($"Building structure record {index} has flag {flag}; expected 0 or 1."),
            };
        }

        return structures;
    }

    private static byte[] EncodeRecord(GeneratedBuilding building, Dictionary<string, int> ruleIndex, List<string> rules)
    {
        var structure = building.Structure!;
        var partIndexById = new Dictionary<string, int>(StringComparer.Ordinal);

        for (var index = 0; index < building.Parts.Count; index++)
        {
            partIndexById.TryAdd(building.Parts[index].PartStableId, index);
        }

        using var record = new MemoryStream();
        record.WriteByte(StructureFlag);
        WriteF64(record, structure.StoreyHeight);
        WriteF64(record, structure.CellSize);
        WriteVarint(record, CheckedCount(structure.StoreyCount, "storey count"));
        record.WriteByte((byte)StorageCode(structure.MaterialClass, Enum.IsDefined(structure.MaterialClass)));

        if (!ruleIndex.TryGetValue(structure.MaterialRule, out var rule))
        {
            rule = rules.Count;
            rules.Add(structure.MaterialRule);
            ruleIndex.Add(structure.MaterialRule, rule);
        }

        WriteVarint(record, (ulong)rule);
        var sectionIndexById = new Dictionary<string, int>(StringComparer.Ordinal);

        for (var index = 0; index < structure.Sections.Count; index++)
        {
            sectionIndexById.Add(structure.Sections[index].Id, index);
        }

        WriteVarint(record, CheckedCount(structure.Sections.Count, "section count"));

        foreach (var section in structure.Sections)
        {
            WriteSection(record, section, partIndexById);
        }

        WriteVarint(record, CheckedCount(structure.Elements.Count, "element count"));

        foreach (var element in structure.Elements)
        {
            WriteElement(record, element, sectionIndexById);
        }

        return record.ToArray();
    }

    private static void WriteSection(Stream record, BuildingSection section, Dictionary<string, int> partIndexById)
    {
        var partIndex = PartIndexOf(section, partIndexById);
        record.WriteByte((byte)StorageCode(section.Kind, Enum.IsDefined(section.Kind)));
        WriteVarint(record, (ulong)partIndex);
        WriteZigZag(record, section.CellX);
        WriteZigZag(record, section.CellY);
        WriteVarint(record, CheckedCount(section.Storey, "section storey"));
        record.WriteByte(MaskOf(section));
        WriteVarint(record, CheckedCount(section.MeshRanges.Count, "range count"));

        foreach (var range in section.MeshRanges)
        {
            WriteVarint(record, CheckedCount(range.SegmentIndex, "segment index"));
            WriteVarint(record, CheckedCount(range.FirstIndex, "first index"));
            WriteVarint(record, CheckedCount(range.IndexCount, "index count"));
        }
    }

    private static void WriteElement(Stream record, BuildingStructureElement element, Dictionary<string, int> sectionIndexById)
    {
        WriteVarint(record, CheckedCount(element.Id, "element id"));
        record.WriteByte((byte)StorageCode(element.Kind, Enum.IsDefined(element.Kind)));

        var sectionCode = 0;

        if (element.SectionId is not null)
        {
            if (!sectionIndexById.TryGetValue(element.SectionId, out var sectionIndex))
            {
                throw new FormatException($"Element {element.Id} names section '{element.SectionId}', which the structure does not hold.");
            }

            sectionCode = sectionIndex + 1;
        }

        WriteVarint(record, (ulong)sectionCode);
        WriteVarint(record, CheckedCount(element.Strength, "strength"));
        WriteVarint(record, CheckedCount(element.SupportedBy.Count, "support count"));
        long previous = 0;

        for (var index = 0; index < element.SupportedBy.Count; index++)
        {
            var support = element.SupportedBy[index];

            if (support < 0 || (index > 0 && support <= previous))
            {
                throw new FormatException($"Element {element.Id} supportedBy must be ascending and non-negative.");
            }

            WriteVarint(record, (ulong)(index == 0 ? support : support - previous));
            previous = support;
        }
    }

    private static int PartIndexOf(BuildingSection section, Dictionary<string, int> partIndexById)
    {
        var id = section.Id;
        var storeyStart = id.LastIndexOf('/');
        var cellStart = storeyStart > 0 ? id.LastIndexOf('/', storeyStart - 1) : -1;

        if (cellStart < 0)
        {
            throw new FormatException($"Section id '{id}' does not end with a cell and storey.");
        }

        var partId = id[..cellStart];

        if (!partIndexById.TryGetValue(partId, out var partIndex) || SectionId(partId, section) != id)
        {
            throw new FormatException($"Section id '{id}' is not composed from a part of its building.");
        }

        return partIndex;
    }

    private static string SectionId(string partId, BuildingSection section) =>
        string.Create(CultureInfo.InvariantCulture, $"{partId}/{section.CellX},{section.CellY}/{section.Storey}");

    private static byte MaskOf(BuildingSection section)
    {
        byte mask = 0;

        foreach (var cell in section.MaskCells)
        {
            var dx = cell.X - (section.CellX * LatticeCellsPerCellAxis);
            var dy = cell.Y - (section.CellY * LatticeCellsPerCellAxis);

            if (dx is < 0 or >= LatticeCellsPerCellAxis || dy is < 0 or >= LatticeCellsPerCellAxis)
            {
                throw new FormatException($"Section '{section.Id}' mask cell ({cell.X}, {cell.Y}) lies outside its cell.");
            }

            var bit = dx + (dy * LatticeCellsPerCellAxis);

            if ((mask & (1 << bit)) != 0)
            {
                throw new FormatException($"Section '{section.Id}' repeats mask cell ({cell.X}, {cell.Y}).");
            }

            mask |= (byte)(1 << bit);
        }

        return mask;
    }

    private static BuildingStructure DecodeRecord(Reader reader, IReadOnlyList<string> partIds, string[] rules)
    {
        var storeyHeight = reader.ReadF64();
        var cellSize = reader.ReadF64();
        var storeyCount = reader.ReadInt();
        var materialClass = ReadEnum<BuildingMaterialClass>(reader, "material class");
        var ruleIndex = reader.ReadInt();

        if (ruleIndex >= rules.Length)
        {
            throw new FormatException($"Building structure material rule index {ruleIndex} is outside the {rules.Length}-entry string table.");
        }

        var sectionCount = reader.ReadBoundedCount();
        var sections = new BuildingSection[sectionCount];
        var sectionIds = new string[sectionCount];

        for (var index = 0; index < sections.Length; index++)
        {
            var kind = ReadEnum<BuildingSectionKind>(reader, "section kind");
            var partIndex = reader.ReadInt();

            if (partIndex >= partIds.Count)
            {
                throw new FormatException($"Section {index} names part {partIndex}; the building has {partIds.Count} parts.");
            }

            var cellX = reader.ReadZigZagInt();
            var cellY = reader.ReadZigZagInt();
            var storey = reader.ReadInt();
            var mask = reader.ReadByte();

            if ((mask >> MaskBits) != 0 || cellX > int.MaxValue / LatticeCellsPerCellAxis / 2 || cellY > int.MaxValue / LatticeCellsPerCellAxis / 2)
            {
                throw new FormatException($"Section {index} has an invalid cell or mask.");
            }

            var rangeCount = reader.ReadBoundedCount();
            var ranges = new BuildingMeshRange[rangeCount];

            for (var range = 0; range < ranges.Length; range++)
            {
                ranges[range] = new BuildingMeshRange(reader.ReadInt(), reader.ReadInt(), reader.ReadInt());
            }

            var maskCells = new List<BuildingLatticeCell>(MaskBits);

            for (var bit = 0; bit < MaskBits; bit++)
            {
                if ((mask & (1 << bit)) != 0)
                {
                    maskCells.Add(new BuildingLatticeCell(
                        (cellX * LatticeCellsPerCellAxis) + (bit % LatticeCellsPerCellAxis),
                        (cellY * LatticeCellsPerCellAxis) + (bit / LatticeCellsPerCellAxis)));
                }
            }

            sectionIds[index] = string.Create(CultureInfo.InvariantCulture, $"{partIds[partIndex]}/{cellX},{cellY}/{storey}");
            sections[index] = new BuildingSection(sectionIds[index], kind, cellX, cellY, storey, ranges, maskCells);
        }

        var elementCount = reader.ReadBoundedCount();
        var elements = new BuildingStructureElement[elementCount];

        for (var index = 0; index < elements.Length; index++)
        {
            var id = reader.ReadInt();
            var kind = ReadEnum<BuildingElementKind>(reader, "element kind");
            var sectionCode = reader.ReadInt();

            if (sectionCode > sectionCount)
            {
                throw new FormatException($"Element {id} names section index {sectionCode - 1}; the structure holds {sectionCount} sections.");
            }

            var strength = reader.ReadInt();
            var supportCount = reader.ReadBoundedCount();
            var supports = new int[supportCount];
            long previous = 0;

            for (var support = 0; support < supports.Length; support++)
            {
                var value = support == 0 ? reader.ReadLong() : previous + reader.ReadLong();

                if (value > int.MaxValue)
                {
                    throw new FormatException($"Element {id} support id {value} is out of range.");
                }

                supports[support] = (int)value;
                previous = value;
            }

            elements[index] = new BuildingStructureElement(id, kind, sectionCode == 0 ? null : sectionIds[sectionCode - 1], strength, supports);
        }

        try
        {
            return new BuildingStructure(storeyCount, storeyHeight, cellSize, materialClass, rules[ruleIndex], sections, elements);
        }
        catch (ArgumentException ex)
        {
            throw new FormatException($"Building structure is invalid: {ex.Message}", ex);
        }
    }

    private static TEnum ReadEnum<TEnum>(Reader reader, string field)
        where TEnum : struct, Enum
    {
        var code = reader.ReadByte();

        if (!Enum.IsDefined(typeof(TEnum), (int)code))
        {
            throw new FormatException($"Building structure {field} code {code} is not defined.");
        }

        return (TEnum)Enum.ToObject(typeof(TEnum), (int)code);
    }

    private static int StorageCode<TEnum>(TEnum value, bool defined)
        where TEnum : struct, Enum
    {
        if (!defined)
        {
            throw new FormatException($"Building structure value {value} is not a defined {typeof(TEnum).Name}.");
        }

        return Convert.ToInt32(value, CultureInfo.InvariantCulture);
    }

    private static ulong CheckedCount(int value, string field)
    {
        if (value < 0)
        {
            throw new FormatException($"Building structure {field} {value} is negative.");
        }

        return (ulong)value;
    }

    private static void WriteU32(Stream stream, uint value)
    {
        Span<byte> buffer = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(buffer, value);
        stream.Write(buffer);
    }

    private static void WriteU64(Stream stream, ulong value)
    {
        Span<byte> buffer = stackalloc byte[8];
        BinaryPrimitives.WriteUInt64LittleEndian(buffer, value);
        stream.Write(buffer);
    }

    private static void WriteF64(Stream stream, double value) => WriteU64(stream, (ulong)BitConverter.DoubleToInt64Bits(value));

    private static void WriteVarint(Stream stream, ulong value)
    {
        while (value >= 0x80)
        {
            stream.WriteByte((byte)(value | 0x80));
            value >>= 7;
        }

        stream.WriteByte((byte)value);
    }

    private static void WriteZigZag(Stream stream, int value) =>
        WriteVarint(stream, (ulong)(((uint)value << 1) ^ (uint)(value >> 31)));

    private sealed class Reader(byte[] bytes)
    {
        private int _position;

        public void Seek(long position)
        {
            if (position < 0 || position > bytes.Length)
            {
                throw new FormatException($"Building structure record offset {position} is outside the sidecar.");
            }

            _position = (int)position;
        }

        public byte ReadByte()
        {
            if (_position >= bytes.Length)
            {
                throw new FormatException("Building structure sidecar is truncated.");
            }

            return bytes[_position++];
        }

        public byte[] ReadBytes(int count)
        {
            if (count < 0 || bytes.Length - _position < count)
            {
                throw new FormatException("Building structure sidecar is truncated.");
            }

            var result = bytes.AsSpan(_position, count).ToArray();
            _position += count;
            return result;
        }

        public uint ReadU32() => BinaryPrimitives.ReadUInt32LittleEndian(ReadBytes(4));

        public ulong ReadU64() => BinaryPrimitives.ReadUInt64LittleEndian(ReadBytes(8));

        public double ReadF64()
        {
            var value = BitConverter.Int64BitsToDouble(BinaryPrimitives.ReadInt64LittleEndian(ReadBytes(8)));

            if (!double.IsFinite(value))
            {
                throw new FormatException("Building structure sidecar holds a non-finite value.");
            }

            return value;
        }

        public string ReadString()
        {
            var length = ReadLong();

            if (length < 0 || length > bytes.Length - _position)
            {
                throw new FormatException("Building structure string table is truncated.");
            }

            return new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetString(ReadBytes((int)length));
        }

        public long ReadLong()
        {
            ulong value = 0;

            for (var shift = 0; shift < 64; shift += 7)
            {
                var next = ReadByte();
                value |= (ulong)(next & 0x7F) << shift;

                if ((next & 0x80) == 0)
                {
                    if (value > long.MaxValue)
                    {
                        break;
                    }

                    return (long)value;
                }
            }

            throw new FormatException("Building structure sidecar holds an invalid varint.");
        }

        public int ReadInt()
        {
            var value = ReadLong();

            if (value > int.MaxValue)
            {
                throw new FormatException($"Building structure sidecar value {value} exceeds the integer range.");
            }

            return (int)value;
        }

        public int ReadZigZagInt()
        {
            var raw = (uint)ReadLong();
            return (int)(raw >> 1) ^ -(int)(raw & 1);
        }

        // Counts are bounded by the bytes left, so a corrupt count cannot force a huge allocation.
        public int ReadBoundedCount()
        {
            var count = ReadInt();

            if (count > MaxRecordsPerBuilding || count > bytes.Length - _position)
            {
                throw new FormatException($"Building structure count {count} exceeds the remaining sidecar bytes.");
            }

            return count;
        }
    }
}

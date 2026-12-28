#nullable enable
using System;
using System.Buffers.Binary;
using System.IO;
using System.Text;

namespace Panopticon.FileFormats.Pack;

/// <summary>
/// Little-endian cursor over one <c>.variant_weighted_mesh</c>. Each read checks the remaining bytes first, so a
/// count taken from the file is checked before any allocation.
/// </summary>
internal sealed class WarscapeWeightedByteReader
{
    private readonly byte[] _data;

    public WarscapeWeightedByteReader(byte[] data, string sourcePath)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(sourcePath);

        _data = data;
        SourcePath = sourcePath;
    }

    public string SourcePath { get; }

    public int Position { get; private set; }

    public int Remaining => _data.Length - Position;

    /// <summary>Location label, such as the part or equipment record being read. Appears in error messages.</summary>
    public string? Context { get; set; }

    public uint ReadUInt32()
    {
        Require(4, "u32");
        uint value = BinaryPrimitives.ReadUInt32LittleEndian(_data.AsSpan(Position, 4));
        Position += 4;
        return value;
    }

    public ushort ReadUInt16()
    {
        Require(2, "u16");
        ushort value = BinaryPrimitives.ReadUInt16LittleEndian(_data.AsSpan(Position, 2));
        Position += 2;
        return value;
    }

    public float ReadSingle()
    {
        Require(4, "f32");
        float value = BinaryPrimitives.ReadSingleLittleEndian(_data.AsSpan(Position, 4));
        Position += 4;
        return value;
    }

    /// <summary>Reads a u16 character count followed by that many UTF-16LE characters.</summary>
    public string ReadString()
    {
        int count = ReadUInt16();
        Require(count * 2, "string characters");
        string text = Encoding.Unicode.GetString(_data, Position, count * 2);
        Position += count * 2;
        return text;
    }

    public void Skip(int bytes)
    {
        Require(bytes, "skipped bytes");
        Position += bytes;
    }

    /// <summary>Advances past a block and returns whether every byte in it is zero.</summary>
    public bool ConsumeZeroBlock(int bytes)
    {
        Require(bytes, "zero block");
        bool allZero = true;
        for (int offset = 0; offset < bytes; offset++)
        {
            allZero &= _data[Position + offset] == 0;
        }

        Position += bytes;
        return allZero;
    }

    /// <summary>Copies the unread bytes. Used to hand an equipment body to the rigid reader.</summary>
    public byte[] RemainingBytes()
    {
        return _data[Position..];
    }

    /// <summary>Throws when fewer than <paramref name="bytes"/> remain. Call before reading a block whose size the file states.</summary>
    public void Require(long bytes, string what)
    {
        if (bytes > Remaining)
        {
            throw Invalid($"{what} needs {bytes} bytes but {Remaining} remain");
        }
    }

    public InvalidDataException Invalid(string message)
    {
        string where = Context is null ? string.Empty : $", {Context}";
        return new InvalidDataException($"WEIGHTED '{SourcePath}' at offset {Position}{where}: {message}.");
    }
}

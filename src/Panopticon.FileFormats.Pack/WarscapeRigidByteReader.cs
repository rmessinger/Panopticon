#nullable enable
using System;
using System.Buffers.Binary;
using System.IO;
using System.Text;

namespace Panopticon.FileFormats.Pack;

/// <summary>
/// Little-endian cursor over one legacy <c>.rigid_model</c>. Each read checks the remaining bytes first, so a
/// length taken from the file never reaches an allocation or an out-of-range read.
/// </summary>
internal sealed class WarscapeRigidByteReader
{
    private readonly byte[] _data;

    public WarscapeRigidByteReader(byte[] data, string sourcePath)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(sourcePath);

        _data = data;
        SourcePath = sourcePath;
    }

    public string SourcePath { get; }

    public int Position { get; private set; }

    public int Remaining => _data.Length - Position;

    public byte ReadByte()
    {
        Require(1, "byte");
        return _data[Position++];
    }

    public ushort ReadUInt16()
    {
        Require(2, "u16");
        ushort value = BinaryPrimitives.ReadUInt16LittleEndian(_data.AsSpan(Position, 2));
        Position += 2;
        return value;
    }

    public uint ReadUInt32()
    {
        Require(4, "u32");
        uint value = BinaryPrimitives.ReadUInt32LittleEndian(_data.AsSpan(Position, 4));
        Position += 4;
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
        Require(bytes, "padding");
        Position += bytes;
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
        return new InvalidDataException($"RIGID '{SourcePath}' at offset {Position}: {message}.");
    }
}

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Panopticon.FileFormats.Pack;

/// <summary>
/// A Total War DB table decoded with a <see cref="DbSchema"/>. The reader does not take ownership of
/// the stream; the caller keeps it open for the duration of <see cref="Read"/>.
/// </summary>
public sealed class DbTable
{
    private static readonly byte[] GuidMarker = { 0xFD, 0xFE, 0xFC, 0xFF };
    private static readonly byte[] VersionMarker = { 0xFC, 0xFD, 0xFE, 0xFF };
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
    private static readonly UnicodeEncoding StrictUtf16 = new(bigEndian: false, byteOrderMark: false, throwOnInvalidBytes: true);

    private DbTable(string path, DbSchema schema, string guid, int version, IReadOnlyList<DbRow> rows)
    {
        Path = path;
        Schema = schema;
        Guid = guid;
        Version = version;
        Rows = rows;
        RowCount = rows.Count;
    }

    /// <summary>Path the table was read from, used in error messages.</summary>
    public string Path { get; }

    /// <summary>Schema the rows were decoded with.</summary>
    public DbSchema Schema { get; }

    /// <summary>GUID text from the table header, or an empty string when the header has no GUID marker.</summary>
    public string Guid { get; }

    /// <summary>Table version from the header, or 0 when the header has no version marker.</summary>
    public int Version { get; }

    /// <summary>Number of rows in the table.</summary>
    public int RowCount { get; }

    /// <summary>Decoded rows in file order.</summary>
    public IReadOnlyList<DbRow> Rows { get; }

    /// <summary>
    /// Parses a DB table from the current position of <paramref name="stream"/> to its end and decodes every row with
    /// <paramref name="schema"/>. The stream is read but not disposed.
    /// </summary>
    /// <param name="stream">Readable and seekable stream positioned at the start of the table.</param>
    /// <param name="path">Path used in error messages.</param>
    /// <param name="schema">Schema whose version must match the table header.</param>
    /// <exception cref="InvalidDataException">The header or a row is malformed, or the table length does not match its rows.</exception>
    /// <exception cref="NotSupportedException">The table version differs from <paramref name="schema"/>.</exception>
    public static DbTable Read(Stream stream, string path, DbSchema schema)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(schema);
        if (!stream.CanRead || !stream.CanSeek)
        {
            throw new ArgumentException("Table stream must be readable and seekable.", nameof(stream));
        }

        string guid;
        int version;
        uint rowCount;
        try
        {
            guid = ReadGuid(stream, path);
            version = ReadVersion(stream);
            var unknownOffset = stream.Position;
            var unknown = ReadBytes(stream, 1)[0];
            if (unknown > 1)
            {
                throw new InvalidDataException($"Table '{path}' has header byte {unknown} at offset {unknownOffset}; expected 0 or 1.");
            }

            rowCount = BinaryPrimitives.ReadUInt32LittleEndian(ReadBytes(stream, 4));
        }
        catch (EndOfStreamException exception)
        {
            throw new InvalidDataException($"Table '{path}' ends at offset {stream.Length} inside its header.", exception);
        }

        if (version != schema.Version)
        {
            throw new NotSupportedException($"Table '{path}' is version {version}, but schema '{schema.TableName}' is version {schema.Version}.");
        }

        var remaining = (ulong)(stream.Length - stream.Position);
        var columnCount = (ulong)schema.Columns.Count;
        var minimumBytes = (ulong)rowCount * columnCount;
        if ((ulong)rowCount > int.MaxValue)
        {
            throw new InvalidDataException($"Table '{path}' declares {rowCount} rows, more than the supported maximum of {int.MaxValue}.");
        }

        if (minimumBytes > remaining)
        {
            throw new InvalidDataException($"Table '{path}' declares {rowCount} rows of {columnCount} columns, which needs at least {minimumBytes} bytes; {remaining} bytes remain.");
        }

        var rowTotal = (int)rowCount;
        var rows = new List<DbRow>(rowTotal);
        for (var row = 0; row < rowTotal; row++)
        {
            var values = new object?[schema.Columns.Count];
            for (var column = 0; column < values.Length; column++)
            {
                values[column] = ReadValue(stream, path, row, schema.Columns[column]);
            }

            rows.Add(new DbRow(schema, values));
        }

        if (stream.Position != stream.Length)
        {
            throw new InvalidDataException($"Table '{path}' has {rowCount} rows that end at offset {stream.Position}, but the table length is {stream.Length}.");
        }

        return new DbTable(path, schema, guid, version, rows);
    }

    private static string ReadGuid(Stream stream, string path)
    {
        if (!TryConsumeMarker(stream, GuidMarker))
        {
            return string.Empty;
        }

        var offset = stream.Position;
        var characters = BinaryPrimitives.ReadUInt16LittleEndian(ReadBytes(stream, 2));
        var bytes = ReadBytes(stream, characters * 2);
        try
        {
            return StrictUtf16.GetString(bytes);
        }
        catch (DecoderFallbackException exception)
        {
            throw new InvalidDataException($"Table '{path}' has an invalid UTF-16 GUID at offset {offset}.", exception);
        }
    }

    private static int ReadVersion(Stream stream)
    {
        if (!TryConsumeMarker(stream, VersionMarker))
        {
            return 0;
        }

        return BinaryPrimitives.ReadInt32LittleEndian(ReadBytes(stream, 4));
    }

    private static bool TryConsumeMarker(Stream stream, byte[] marker)
    {
        var position = stream.Position;
        var buffer = new byte[marker.Length];
        var read = stream.ReadAtLeast(buffer.AsSpan(), buffer.Length, throwOnEndOfStream: false);
        if (read < buffer.Length)
        {
            // A table shorter than a marker cannot hold the 5-byte minimum header.
            throw new EndOfStreamException();
        }

        if (buffer.AsSpan().SequenceEqual(marker))
        {
            return true;
        }

        stream.Position = position;
        return false;
    }

    private static byte[] ReadBytes(Stream stream, int count)
    {
        var buffer = new byte[count];
        stream.ReadExactly(buffer, 0, count);
        return buffer;
    }

    private static object? ReadValue(Stream stream, string path, int row, DbColumn column)
    {
        var offset = stream.Position;
        try
        {
            return column.Type switch
            {
                DbColumnType.Boolean => ReadBoolean(stream, path, row, column, offset),
                DbColumnType.Int32 => BinaryPrimitives.ReadInt32LittleEndian(ReadBytes(stream, 4)),
                DbColumnType.Int64 => BinaryPrimitives.ReadInt64LittleEndian(ReadBytes(stream, 8)),
                DbColumnType.Single => BinaryPrimitives.ReadSingleLittleEndian(ReadBytes(stream, 4)),
                DbColumnType.StringU8 or DbColumnType.StringU16 => ReadString(stream, column.Type),
                DbColumnType.OptionalStringU8 or DbColumnType.OptionalStringU16 => ReadOptionalString(stream, path, row, column, offset),
                _ => throw new NotSupportedException($"Column '{column.Name}' has unsupported type {column.Type}."),
            };
        }
        catch (EndOfStreamException exception)
        {
            throw RowError(path, row, column, offset, "table ends inside the value", exception);
        }
        catch (DecoderFallbackException exception)
        {
            var reason = column.Type is DbColumnType.StringU8 or DbColumnType.OptionalStringU8
                ? "invalid UTF-8 sequence"
                : "invalid UTF-16 sequence";
            throw RowError(path, row, column, offset, reason, exception);
        }
    }

    private static object ReadBoolean(Stream stream, string path, int row, DbColumn column, long offset)
    {
        var value = ReadBytes(stream, 1)[0];
        if (value > 1)
        {
            throw RowError(path, row, column, offset, $"boolean byte must be 0 or 1, found {value}.");
        }

        return value == 1;
    }

    private static object? ReadOptionalString(Stream stream, string path, int row, DbColumn column, long offset)
    {
        var flag = ReadBytes(stream, 1)[0];
        if (flag == 0)
        {
            return null;
        }

        if (flag != 1)
        {
            throw RowError(path, row, column, offset, $"optional string flag must be 0 or 1, found {flag}.");
        }

        var type = column.Type == DbColumnType.OptionalStringU8 ? DbColumnType.StringU8 : DbColumnType.StringU16;
        return ReadString(stream, type);
    }

    private static string ReadString(Stream stream, DbColumnType type)
    {
        if (type == DbColumnType.StringU8)
        {
            var byteCount = BinaryPrimitives.ReadUInt16LittleEndian(ReadBytes(stream, 2));
            return StrictUtf8.GetString(ReadBytes(stream, byteCount));
        }

        var characterCount = BinaryPrimitives.ReadUInt16LittleEndian(ReadBytes(stream, 2));
        return StrictUtf16.GetString(ReadBytes(stream, characterCount * 2));
    }

    private static InvalidDataException RowError(string path, int row, DbColumn column, long offset, string reason, Exception? inner = null)
    {
        return new InvalidDataException($"Table '{path}' row {row} column '{column.Name}' at offset {offset}: {reason}", inner);
    }
}

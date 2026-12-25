using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Text;
using Panopticon.FileFormats.Pack;

namespace Panopticon.Tests.Content.Importing.Shogun2;

/// <summary>
/// Builds DB table images in memory for install-free tests. The header and row encodings follow
/// the layout documented on <see cref="DbTable"/>.
/// </summary>
internal static class SyntheticDbTableBuilder
{
    internal const string DefaultGuid = "8a58c4d2-8d55-4251-bb85-d4735152cbbe";

    private static readonly byte[] GuidMarker = { 0xFD, 0xFE, 0xFC, 0xFF };
    private static readonly byte[] VersionMarker = { 0xFC, 0xFD, 0xFE, 0xFF };

    internal static byte[] Build(DbSchema schema, IReadOnlyList<object?[]> rows)
    {
        return Build(schema, rows, DefaultGuid, schema.Version > 0 ? schema.Version : (int?)null);
    }

    internal static byte[] Build(DbSchema schema, IReadOnlyList<object?[]> rows, string? guid, int? version, uint? rowCountOverride = null)
    {
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(rows);

        var bytes = new List<byte>();
        if (guid is not null)
        {
            bytes.AddRange(GuidMarker);
            AppendUInt16(bytes, guid.Length);
            bytes.AddRange(Encoding.Unicode.GetBytes(guid));
        }

        if (version is int tableVersion)
        {
            bytes.AddRange(VersionMarker);
            AppendInt32(bytes, tableVersion);
        }

        bytes.Add(1);
        AppendUInt32(bytes, rowCountOverride ?? (uint)rows.Count);
        foreach (var row in rows)
        {
            bytes.AddRange(EncodeRow(schema, row));
        }

        return bytes.ToArray();
    }

    internal static byte[] EncodeRow(DbSchema schema, object?[] values)
    {
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(values);
        if (values.Length != schema.Columns.Count)
        {
            throw new ArgumentException($"Row has {values.Length} values for {schema.Columns.Count} columns.");
        }

        var bytes = new List<byte>();
        for (var index = 0; index < values.Length; index++)
        {
            AppendValue(bytes, schema.Columns[index], values[index]);
        }

        return bytes.ToArray();
    }

    private static void AppendValue(List<byte> bytes, DbColumn column, object? value)
    {
        switch (column.Type)
        {
            case DbColumnType.Boolean:
                bytes.Add(ExpectValue<bool>(column, value) ? (byte)1 : (byte)0);
                return;
            case DbColumnType.Int32:
                AppendInt32(bytes, ExpectValue<int>(column, value));
                return;
            case DbColumnType.Single:
                AppendSingle(bytes, ExpectValue<float>(column, value));
                return;
            case DbColumnType.StringU8:
                AppendStringU8(bytes, ExpectValue<string>(column, value));
                return;
            case DbColumnType.StringU16:
                AppendStringU16(bytes, ExpectValue<string>(column, value));
                return;
            case DbColumnType.OptionalStringU8:
                AppendOptional(bytes, column, value, AppendStringU8);
                return;
            case DbColumnType.OptionalStringU16:
                AppendOptional(bytes, column, value, AppendStringU16);
                return;
            default:
                throw new ArgumentException($"Column '{column.Name}' has unsupported type {column.Type}.");
        }
    }

    private static void AppendOptional(List<byte> bytes, DbColumn column, object? value, Action<List<byte>, string> appendString)
    {
        if (value is null)
        {
            bytes.Add(0);
            return;
        }

        bytes.Add(1);
        appendString(bytes, ExpectValue<string>(column, value));
    }

    private static T ExpectValue<T>(DbColumn column, object? value)
    {
        if (value is T typed)
        {
            return typed;
        }

        throw new ArgumentException($"Column '{column.Name}' expects {typeof(T).Name}, found {value?.GetType().Name ?? "null"}.");
    }

    private static void AppendStringU8(List<byte> bytes, string value)
    {
        var encoded = Encoding.UTF8.GetBytes(value);
        if (encoded.Length > ushort.MaxValue)
        {
            throw new ArgumentException($"String '{value}' is {encoded.Length} UTF-8 bytes; StringU8 holds at most {ushort.MaxValue}.");
        }

        AppendUInt16(bytes, encoded.Length);
        bytes.AddRange(encoded);
    }

    private static void AppendStringU16(List<byte> bytes, string value)
    {
        AppendUInt16(bytes, value.Length);
        bytes.AddRange(Encoding.Unicode.GetBytes(value));
    }

    private static void AppendUInt16(List<byte> bytes, int value)
    {
        var buffer = new byte[2];
        BinaryPrimitives.WriteUInt16LittleEndian(buffer, checked((ushort)value));
        bytes.AddRange(buffer);
    }

    private static void AppendUInt32(List<byte> bytes, uint value)
    {
        var buffer = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(buffer, value);
        bytes.AddRange(buffer);
    }

    private static void AppendInt32(List<byte> bytes, int value)
    {
        var buffer = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(buffer, value);
        bytes.AddRange(buffer);
    }

    private static void AppendSingle(List<byte> bytes, float value)
    {
        var buffer = new byte[4];
        BinaryPrimitives.WriteSingleLittleEndian(buffer, value);
        bytes.AddRange(buffer);
    }
}

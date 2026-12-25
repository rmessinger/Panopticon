using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using Panopticon.FileFormats.Pack;
using Xunit;

namespace Panopticon.Tests.Content.Importing.Shogun2;

/// <summary>
/// Reads synthetic DB table images. Install-free: every table is built in memory by
/// <see cref="SyntheticDbTableBuilder"/>.
/// </summary>
public sealed class Shogun2DbTableReaderTests
{
    private const string SyntheticPath = @"db\synthetic_tables\synthetic";

    [Fact]
    public void Int64ReadsSignedLittleEndianValues()
    {
        var schema = new DbSchema("synthetic_tables", 0, new[] { new DbColumn("value", DbColumnType.Int64) });
        var data = SyntheticDbTableBuilder.Build(schema, Array.Empty<object?[]>(), SyntheticDbTableBuilder.DefaultGuid, null, 2)
            .Concat(EncodeInt64(long.MinValue))
            .Concat(EncodeInt64(1234567890123456789))
            .ToArray();

        var table = DbTable.Read(new MemoryStream(data), SyntheticPath, schema);

        Assert.Equal(long.MinValue, table.Rows[0].Get<long>("value"));
        Assert.Equal(1234567890123456789, table.Rows[1].Get<long>("value"));
    }

    [Fact]
    public void TruncatedInt64ThrowsWithRowAndColumn()
    {
        var schema = new DbSchema("synthetic_tables", 0, new[] { new DbColumn("value", DbColumnType.Int64) });
        var data = SyntheticDbTableBuilder.Build(schema, Array.Empty<object?[]>(), SyntheticDbTableBuilder.DefaultGuid, null, 1)
            .Concat(EncodeInt64(long.MaxValue)[..7])
            .ToArray();

        var exception = Assert.Throws<InvalidDataException>(() => DbTable.Read(new MemoryStream(data), SyntheticPath, schema));

        Assert.Contains(SyntheticPath, exception.Message);
        Assert.Contains("row 0 column 'value'", exception.Message);
        Assert.Contains("table ends inside the value", exception.Message);
    }

    private static byte[] EncodeInt64(long value)
    {
        var bytes = new byte[sizeof(long)];
        BinaryPrimitives.WriteInt64LittleEndian(bytes, value);
        return bytes;
    }

    [Fact]
    public void StringU8UsesU16ByteLengthAndSupportsLongUtf8Strings()
    {
        var schema = new DbSchema("synthetic_tables", 0, new[] { new DbColumn("value", DbColumnType.StringU8) });
        var value = new string('x', 300) + "界";
        var data = SyntheticDbTableBuilder.Build(schema, new[] { new object?[] { value } }, null, null);

        var table = DbTable.Read(new MemoryStream(data), SyntheticPath, schema);

        Assert.Equal(value, table.Rows[0].Get<string>("value"));
        Assert.Equal(303, BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(5, 2)));
    }

    [Fact]
    public void OptionalStringU8UsesU16ByteLengthAndSupportsNullAndLongValues()
    {
        var schema = new DbSchema("synthetic_tables", 0, new[] { new DbColumn("value", DbColumnType.OptionalStringU8) });
        var value = new string('y', 300);
        var data = SyntheticDbTableBuilder.Build(schema, new[] { new object?[] { value }, new object?[] { null } }, null, null);

        var table = DbTable.Read(new MemoryStream(data), SyntheticPath, schema);

        Assert.Equal(value, table.Rows[0].Get<string>("value"));
        Assert.Null(table.Rows[1].Get<string?>("value"));
    }

    [Fact]
    public void StringU8RejectsTruncatedPayloadAndInvalidUtf8()
    {
        var schema = new DbSchema("synthetic_tables", 0, new[] { new DbColumn("value", DbColumnType.StringU8) });
        var data = SyntheticDbTableBuilder.Build(schema, new[] { new object?[] { "abc" } }, null, null);
        var truncated = (byte[])data.Clone();
        BinaryPrimitives.WriteUInt16LittleEndian(truncated.AsSpan(5, 2), 20);
        var truncatedException = Assert.Throws<InvalidDataException>(() => DbTable.Read(new MemoryStream(truncated), SyntheticPath, schema));
        Assert.Contains("row 0 column 'value'", truncatedException.Message);
        Assert.Contains("table ends inside the value", truncatedException.Message);

        var invalidUtf8 = (byte[])data.Clone();
        invalidUtf8[7] = 0xFF;
        var invalidException = Assert.Throws<InvalidDataException>(() => DbTable.Read(new MemoryStream(invalidUtf8), SyntheticPath, schema));
        Assert.Contains("invalid UTF-8 sequence", invalidException.Message);
    }

    [Fact]
    public void EveryColumnTypeRoundTrips()
    {
        var schema = CreateSchema(7);
        var rows = EveryTypeRows();
        var data = SyntheticDbTableBuilder.Build(schema, rows);

        var table = DbTable.Read(new MemoryStream(data), SyntheticPath, schema);

        Assert.Equal(SyntheticPath, table.Path);
        Assert.Same(schema, table.Schema);
        Assert.Equal(SyntheticDbTableBuilder.DefaultGuid, table.Guid);
        Assert.Equal(7, table.Version);
        Assert.Equal(2, table.RowCount);

        var first = table.Rows[0];
        Assert.Same(schema, first.Schema);
        Assert.Equal("Inf_Spear_Yari_Ashigaru", first.Get<string>("key"));
        Assert.Equal(-12, first.Get<int>("count"));
        Assert.Equal(4.25f, first.Get<float>("speed"));
        Assert.True(first.Get<bool>("flag"));
        Assert.Equal("ammo_caisson", first.Get<string>("name"));
        Assert.Equal("infantry_generic", first.Get<string>("voice"));
        Assert.Equal("spear_infantry", first.Get<string>("icon"));
        Assert.Equal<object?>(-12, first[1]);
        Assert.Equal<object?>("spear_infantry", first["icon"]);

        var second = table.Rows[1];
        Assert.Same(schema, second.Schema);
        Assert.Equal("\u69CD Ashigaru", second.Get<string>("key"));
        Assert.Equal(int.MaxValue, second.Get<int>("count"));
        Assert.Equal(-1.5f, second.Get<float>("speed"));
        Assert.False(second.Get<bool>("flag"));
        Assert.Equal(string.Empty, second.Get<string>("name"));
        Assert.Null(second.Get<string?>("voice"));
        Assert.Null(second.Get<string?>("icon"));
        Assert.Null(second["voice"]);
    }

    [Fact]
    public void TableWithoutMarkersReadsAsVersionZeroWithoutGuid()
    {
        var schema = CreateSchema(0);
        var data = SyntheticDbTableBuilder.Build(schema, EveryTypeRows(), null, null);

        var table = DbTable.Read(new MemoryStream(data), SyntheticPath, schema);

        Assert.Equal(string.Empty, table.Guid);
        Assert.Equal(0, table.Version);
        Assert.Equal(2, table.RowCount);
        Assert.Equal("Inf_Spear_Yari_Ashigaru", table.Rows[0].Get<string>("key"));
        Assert.Equal("\u69CD Ashigaru", table.Rows[1].Get<string>("key"));
    }

    [Fact]
    public void VersionMarkerWithoutGuidReads()
    {
        var schema = CreateSchema(3);
        var data = SyntheticDbTableBuilder.Build(schema, EveryTypeRows(), null, 3);

        var table = DbTable.Read(new MemoryStream(data), SyntheticPath, schema);

        Assert.Equal(string.Empty, table.Guid);
        Assert.Equal(3, table.Version);
        Assert.Equal(2, table.RowCount);
        Assert.Equal("spear_infantry", table.Rows[0].Get<string>("icon"));
    }

    [Fact]
    public void EmptyTableReads()
    {
        var schema = CreateSchema(7);
        var data = SyntheticDbTableBuilder.Build(schema, Array.Empty<object?[]>());

        var table = DbTable.Read(new MemoryStream(data), SyntheticPath, schema);

        Assert.Equal(0, table.RowCount);
        Assert.Empty(table.Rows);
        Assert.Equal(SyntheticDbTableBuilder.DefaultGuid, table.Guid);
        Assert.Equal(7, table.Version);
    }

    [Fact]
    public void TruncatedRowsThrowWithRowAndColumn()
    {
        var schema = CreateSchema(7);
        var data = SyntheticDbTableBuilder.Build(schema, EveryTypeRows());

        var icon = ReadTruncatedMessage(data, 1, schema);
        Assert.Contains(SyntheticPath, icon);
        Assert.Contains("row 1", icon);
        Assert.Contains("column 'icon'", icon);

        var voice = ReadTruncatedMessage(data, 2, schema);
        Assert.Contains(SyntheticPath, voice);
        Assert.Contains("row 1", voice);
        Assert.Contains("column 'voice'", voice);

        var name = ReadTruncatedMessage(data, 3, schema);
        Assert.Contains(SyntheticPath, name);
        Assert.Contains("row 1", name);
        Assert.Contains("column 'name'", name);

        // Row 1 is only 34 bytes, so a 20-byte cut stays in row 1, but a 60-byte cut also removes row 0's tail.
        var twentyBytes = ReadTruncatedMessage(data, 20, schema);
        Assert.Contains(SyntheticPath, twentyBytes);
        Assert.Contains("row 1", twentyBytes);

        var sixtyBytes = ReadTruncatedMessage(data, 60, schema);
        Assert.Contains(SyntheticPath, sixtyBytes);
        Assert.Contains("row 0", sixtyBytes);

        var header = Assert.Throws<InvalidDataException>(() => DbTable.Read(new MemoryStream(data[..3]), SyntheticPath, schema));
        Assert.Contains(SyntheticPath, header.Message);
        Assert.Contains("inside its header", header.Message);

        // 80 bytes end inside the version marker (GUID block is 78 bytes), so the peek is short.
        var versionFragment = Assert.Throws<InvalidDataException>(() => DbTable.Read(new MemoryStream(data[..80]), SyntheticPath, schema));
        Assert.Contains(SyntheticPath, versionFragment.Message);
        Assert.Contains("inside its header", versionFragment.Message);
    }

    [Fact]
    public void TrailingBytesThrow()
    {
        var schema = CreateSchema(7);
        var data = SyntheticDbTableBuilder.Build(schema, EveryTypeRows());
        var withTrailing = data.Append((byte)0xFF).ToArray();

        var exception = Assert.Throws<InvalidDataException>(() => DbTable.Read(new MemoryStream(withTrailing), SyntheticPath, schema));

        Assert.Contains(SyntheticPath, exception.Message);
        Assert.Contains("2 rows", exception.Message);
    }

    [Fact]
    public void VersionMismatchThrows()
    {
        var data = SyntheticDbTableBuilder.Build(CreateSchema(7), EveryTypeRows());
        var wrongSchema = CreateSchema(0);

        var exception = Assert.Throws<NotSupportedException>(() => DbTable.Read(new MemoryStream(data), SyntheticPath, wrongSchema));

        Assert.Contains(SyntheticPath, exception.Message);
        Assert.Contains("7", exception.Message);
        Assert.Contains("synthetic_tables", exception.Message);
        Assert.Contains("0", exception.Message);
    }

    [Fact]
    public void RowCountBeyondDataThrows()
    {
        var schema = CreateSchema(7);
        var data = SyntheticDbTableBuilder.Build(schema, EveryTypeRows(), SyntheticDbTableBuilder.DefaultGuid, 7, rowCountOverride: 1_000_000u);

        var exception = Assert.Throws<InvalidDataException>(() => DbTable.Read(new MemoryStream(data), SyntheticPath, schema));

        Assert.Contains(SyntheticPath, exception.Message);
        Assert.Contains("1000000", exception.Message);
    }

    [Fact]
    public void InvalidBytesThrowWithOffsets()
    {
        var flagSchema = new DbSchema("synthetic_tables", 0, new[] { new DbColumn("flag", DbColumnType.Boolean) });
        var flagRows = new object?[][] { new object?[] { true } };
        var flagData = SyntheticDbTableBuilder.Build(flagSchema, flagRows, SyntheticDbTableBuilder.DefaultGuid, null);

        // Rows start at offset 83 for a GUID-marked, unversioned table.
        var badBoolean = (byte[])flagData.Clone();
        badBoolean[83] = 2;
        var booleanException = Assert.Throws<InvalidDataException>(() => DbTable.Read(new MemoryStream(badBoolean), SyntheticPath, flagSchema));
        Assert.Contains("row 0 column 'flag'", booleanException.Message);
        Assert.Contains("offset 83", booleanException.Message);

        var voiceSchema = new DbSchema("synthetic_tables", 0, new[] { new DbColumn("voice", DbColumnType.OptionalStringU16) });
        var voiceRows = new object?[][] { new object?[] { "abc" } };
        var voiceData = SyntheticDbTableBuilder.Build(voiceSchema, voiceRows, SyntheticDbTableBuilder.DefaultGuid, null);
        var badFlag = (byte[])voiceData.Clone();
        badFlag[83] = 2;
        var flagException = Assert.Throws<InvalidDataException>(() => DbTable.Read(new MemoryStream(badFlag), SyntheticPath, voiceSchema));
        Assert.Contains("row 0 column 'voice'", flagException.Message);

        var badUnknown = (byte[])flagData.Clone();
        badUnknown[78] = 2;
        var unknownException = Assert.Throws<InvalidDataException>(() => DbTable.Read(new MemoryStream(badUnknown), SyntheticPath, flagSchema));
        Assert.Contains(SyntheticPath, unknownException.Message);
        Assert.Contains("offset 78", unknownException.Message);
    }

    [Fact]
    public void SchemaRejectsInvalidDefinitions()
    {
        var duplicate = Assert.Throws<ArgumentException>(() => new DbSchema("synthetic_tables", 0, new[] { new DbColumn("key", DbColumnType.StringU16), new DbColumn("key", DbColumnType.Int32) }));
        Assert.Contains("'key'", duplicate.Message);

        Assert.Throws<ArgumentException>(() => new DbSchema(string.Empty, 0, new[] { new DbColumn("key", DbColumnType.StringU16) }));
        Assert.Throws<ArgumentException>(() => new DbSchema("synthetic_tables", 0, Array.Empty<DbColumn>()));
        Assert.Throws<ArgumentOutOfRangeException>(() => new DbSchema("synthetic_tables", -1, new[] { new DbColumn("key", DbColumnType.StringU16) }));

        var missing = Assert.Throws<ArgumentException>(() => CreateSchema(7).ColumnIndex("missing"));
        Assert.Contains("synthetic_tables", missing.Message);
        Assert.Contains("missing", missing.Message);
    }

    [Fact]
    public void GetRejectsWrongTypeAndUnknownColumn()
    {
        var schema = CreateSchema(7);
        var table = DbTable.Read(new MemoryStream(SyntheticDbTableBuilder.Build(schema, EveryTypeRows())), SyntheticPath, schema);
        var row = table.Rows[0];

        Assert.Throws<InvalidCastException>(() => row.Get<int>("key"));
        Assert.Throws<ArgumentOutOfRangeException>(() => row.Get<string>(99));
        Assert.Throws<ArgumentException>(() => row["missing"]);
    }

    private static string ReadTruncatedMessage(byte[] data, int cut, DbSchema schema)
    {
        var truncated = data[..^cut];
        var exception = Assert.Throws<InvalidDataException>(() => DbTable.Read(new MemoryStream(truncated), SyntheticPath, schema));
        return exception.Message;
    }

    private static DbSchema CreateSchema(int version)
    {
        return new DbSchema("synthetic_tables", version, new[]
        {
            new DbColumn("key", DbColumnType.StringU16),
            new DbColumn("count", DbColumnType.Int32),
            new DbColumn("speed", DbColumnType.Single),
            new DbColumn("flag", DbColumnType.Boolean),
            new DbColumn("name", DbColumnType.StringU8),
            new DbColumn("voice", DbColumnType.OptionalStringU16),
            new DbColumn("icon", DbColumnType.OptionalStringU8),
        });
    }

    private static object?[][] EveryTypeRows()
    {
        return new object?[][]
        {
            new object?[] { "Inf_Spear_Yari_Ashigaru", -12, 4.25f, true, "ammo_caisson", "infantry_generic", "spear_infantry" },
            new object?[] { "\u69CD Ashigaru", int.MaxValue, -1.5f, false, string.Empty, null, null },
        };
    }
}

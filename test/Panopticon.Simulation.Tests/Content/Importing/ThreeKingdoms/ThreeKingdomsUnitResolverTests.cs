using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using Panopticon.Content.Importing.ThreeKingdoms;
using Panopticon.FileFormats.Pack;
using Panopticon.IO;
using Panopticon.Tests.Content.Importing.Shogun2;
using Xunit;

namespace Panopticon.Tests.Content.Importing.ThreeKingdoms;

public sealed class ThreeKingdomsUnitResolverTests
{
    private const string UnitKey = "3k_main_unit_wood_spear_warriors";

    [Fact]
    public void ResolveJoinsUnitVariantComposedEntityManVariantAndMens()
    {
        var resolver = CreateResolver();

        var resolved = resolver.Resolve(UnitKey);

        Assert.Equal(UnitKey, resolved.UnitKey);
        Assert.Equal("man_variant", resolved.ManVariantKey);
        Assert.Equal("unit_wood_spear_warriors", resolved.ManVariantFilename);
        Assert.Null(resolved.MountVariantKey);
        Assert.Null(resolved.MountVariantFilename);
        Assert.Equal("man", resolved.MensKey);
        Assert.Equal("cavalry_2h250", resolved.AnimationKey);
    }

    [Fact]
    public void FactionSpecificRowWinsAndDuplicateFactionRowsAreAmbiguous()
    {
        var defaultRow = UnitVariantRow(null, "default_variant", null);
        var factionRow = UnitVariantRow("faction_a", "faction_variant", null);
        var resolver = CreateResolver(unitVariantRows: new[] { defaultRow, factionRow }, variantRows: new[]
        {
            VariantRow("default_variant", "default.vmd"),
            VariantRow("faction_variant", "faction.vmd"),
        });

        Assert.Equal("faction_variant", resolver.Resolve(UnitKey, "faction_a").ManVariantKey);
        Assert.Equal("default_variant", resolver.Resolve(UnitKey, "faction_b").ManVariantKey);
        Assert.Throws<InvalidOperationException>(() => CreateResolver(unitVariantRows: new[] { factionRow, factionRow }).Resolve(UnitKey, "faction_a"));
        Assert.Throws<InvalidOperationException>(() => CreateResolver(unitVariantRows: new[] { factionRow }).Resolve(UnitKey, "faction_b"));
    }

    [Fact]
    public void MissingRequiredReferencesAreReported()
    {
        AssertMissing("main_units.unit", CreateResolver(mainRows: Array.Empty<object?[]>()));
        AssertMissing("unit_variants.name", CreateResolver(unitVariantRows: Array.Empty<object?[]>()));
        AssertMissing("composed_entities.key", CreateResolver(composedRows: Array.Empty<object?[]>()));
        AssertMissing("composed_entities.man", CreateResolver(composedMan: null));
        AssertMissing("mens.key", CreateResolver(mensRows: Array.Empty<object?[]>()));
        AssertMissing("variants.variant_name", CreateResolver(variantRows: Array.Empty<object?[]>()));
        AssertMissing("variants.variant_filename", CreateResolver(manVariantFilename: null));
        AssertMissing("variants.variant_name", CreateResolver(mountVariantKey: "missing_mount", variantRows: new[]
        {
            VariantRow("man_variant", "man.vmd"),
        }));
    }

    [Fact]
    public void DuplicateUnitAndVariantRowsAreAmbiguous()
    {
        var duplicateMain = new[] { MainRow(), MainRow() };
        Assert.Throws<InvalidOperationException>(() => CreateResolver(mainRows: duplicateMain).Resolve(UnitKey));

        var duplicateVariant = new[] { VariantRow("man_variant", "one.vmd"), VariantRow("man_variant", "two.vmd") };
        Assert.Throws<InvalidOperationException>(() => CreateResolver(variantRows: duplicateVariant).Resolve(UnitKey));
    }

    [Fact]
    public void MalformedAndWrongVersionTablesAreRejected()
    {
        var schema = ThreeKingdomsDbSchema.MainUnits;
        var truncated = SyntheticDbTableBuilder.Build(schema, Array.Empty<object?[]>(), SyntheticDbTableBuilder.DefaultGuid, schema.Version, 1);
        Assert.Throws<InvalidDataException>(() => DbTable.Read(new MemoryStream(truncated), "main_units", schema));

        var data = BuildTableImage(schema, new[] { MainRow() });
        var wrongVersion = new DbSchema(schema.TableName, schema.Version - 1, schema.Columns);
        Assert.Throws<NotSupportedException>(() => DbTable.Read(new MemoryStream(data), "main_units", wrongVersion));
    }

    [Fact]
    public void ReadTableBoundsReadsAndRejectsTruncatedOrExtraData()
    {
        var schema = ThreeKingdomsDbSchema.MainUnits;
        var data = BuildTableImage(schema, new[] { MainRow() });
        using (var exact = new CountingStream(data))
        {
            var table = ThreeKingdomsUnitResolver.ReadTable(exact, schema.TableName, schema, data.Length);
            Assert.Single(table.Rows);
            Assert.Equal(data.Length, exact.BytesRead);
        }

        using (var truncated = new CountingStream(data[..^1]))
        {
            Assert.Throws<InvalidDataException>(() =>
                ThreeKingdomsUnitResolver.ReadTable(truncated, schema.TableName, schema, data.Length));
            Assert.Equal(data.Length - 1, truncated.BytesRead);
        }

        var oversizedBytes = data.Concat(Enumerable.Repeat((byte)0xA5, 100_000)).ToArray();
        using var oversized = new CountingStream(oversizedBytes);
        Assert.Throws<InvalidDataException>(() =>
            ThreeKingdomsUnitResolver.ReadTable(oversized, schema.TableName, schema, data.Length));
        Assert.Equal(data.Length + 1, oversized.BytesRead);
    }

    [Fact]
    public void MountVariantResolvesAndRepeatedResolutionIsDeterministic()
    {
        var resolver = CreateResolver(
            unitVariantRows: new[] { UnitVariantRow(null, "man_variant", "mount_variant") },
            variantRows: new[]
            {
                VariantRow("man_variant", "unit_wood_spear_warriors"),
                VariantRow("mount_variant", "horse_wood_spear"),
            });

        var first = resolver.Resolve(UnitKey);
        var second = resolver.Resolve(UnitKey);

        Assert.Equal(first, second);
        Assert.Equal("mount_variant", first.MountVariantKey);
        Assert.Equal("horse_wood_spear", first.MountVariantFilename);
    }

    [Fact]
    public void MissingAnimationKeyIsReported()
    {
        var resolver = CreateResolver(mensAnimation: string.Empty);

        var exception = Assert.Throws<InvalidOperationException>(() => resolver.Resolve(UnitKey));

        Assert.Contains("mens.animation", exception.Message, StringComparison.Ordinal);
    }

    [ThreeKingdomsFact]
    public void InstalledWoodSpearProofChainResolvesAnimationTable()
    {
        var dataDirectory = ThreeKingdomsInstall.GetDataDirectory();
        using var fileSystem = new PackFileSystem(dataDirectory);
        var resolver = ThreeKingdomsUnitResolver.Load(fileSystem);

        var resolved = resolver.Resolve(UnitKey);
        const string animationTablePath = @"animations\database\battle\tables\cavalry_2h250.txt";
        var animationTable = fileSystem.GetFile(animationTablePath);
        var meshPath = @"variantmeshes\variantmeshdefinitions\unit_wood_spear_warriors.variantmeshdefinition";
        var mesh = fileSystem.GetFile(meshPath);

        Assert.Equal(UnitKey, resolved.UnitKey);
        Assert.Equal("unit_wood_spear_warriors", resolved.ManVariantFilename);
        Assert.Equal("cavalry_2h250", resolved.AnimationKey);
        Assert.NotNull(animationTable);
        Assert.NotNull(mesh);
        Assert.Equal("variantmeshes/variantmeshdefinitions/unit_wood_spear_warriors.variantmeshdefinition", mesh!.FilePath);
        Assert.Equal("animations/database/battle/tables/cavalry_2h250.txt", animationTable!.FilePath);
        using var animationStream = animationTable!.Open();
        using var animationBytes = new MemoryStream();
        animationStream.CopyTo(animationBytes);
        var bytes = animationBytes.ToArray();
        Assert.False(bytes.AsSpan().StartsWith(Encoding.UTF8.GetPreamble()));
        var text = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetString(bytes);
        using var document = JsonDocument.Parse(text);
        var root = document.RootElement;
        Assert.Equal(2, root.GetProperty("Version").GetInt32());
        var properties = root.GetProperty("Properties");
        Assert.Equal("male01", properties.GetProperty("SkeletonName").GetString());
        Assert.Equal("horse_2h250", properties.GetProperty("MountTableName").GetString());
        Assert.Equal("infantry_2h250", properties.GetProperty("UnMountTableName").GetString());
        Assert.Equal("cavalry_2h250", properties.GetProperty("TableName").GetString());
    }

    private static void AssertMissing(string reference, ThreeKingdomsUnitResolver resolver)
    {
        var exception = Assert.Throws<InvalidOperationException>(() => resolver.Resolve(UnitKey));
        Assert.Contains(reference, exception.Message, StringComparison.Ordinal);
    }

    private static ThreeKingdomsUnitResolver CreateResolver(
        object?[][]? mainRows = null,
        object?[][]? unitVariantRows = null,
        object?[][]? variantRows = null,
        object?[][]? mensRows = null,
        object?[][]? composedRows = null,
        string? composedMan = "man",
        string? manVariantFilename = "unit_wood_spear_warriors",
        string? mountVariantKey = null,
        string? mensAnimation = "cavalry_2h250")
    {
        mainRows ??= new[] { MainRow() };
        unitVariantRows ??= new[] { UnitVariantRow(null, "man_variant", mountVariantKey) };
        variantRows ??= new[] { VariantRow("man_variant", manVariantFilename) };
        mensRows ??= new[] { MensRow(mensAnimation) };
        composedRows ??= new[] { ComposedRow(composedMan) };
        return new ThreeKingdomsUnitResolver(
            Read(ThreeKingdomsDbSchema.MainUnits, mainRows),
            Read(ThreeKingdomsDbSchema.UnitVariants, unitVariantRows),
            Read(ThreeKingdomsDbSchema.Variants, variantRows),
            Read(ThreeKingdomsDbSchema.Mens, mensRows),
            Read(ThreeKingdomsDbSchema.ComposedEntities, composedRows));
    }

    private static DbTable Read(DbSchema schema, object?[][] rows)
    {
        return DbTable.Read(new MemoryStream(BuildTableImage(schema, rows)), schema.TableName, schema);
    }

    private static byte[] BuildTableImage(DbSchema schema, object?[][] rows)
    {
        using var image = new MemoryStream();
        var header = SyntheticDbTableBuilder.Build(
            schema,
            Array.Empty<object?[]>(),
            SyntheticDbTableBuilder.DefaultGuid,
            schema.Version,
            (uint)rows.Length);
        image.Write(header);
        foreach (var row in rows)
        {
            for (var index = 0; index < schema.Columns.Count; index++)
            {
                AppendValue(image, schema.Columns[index].Type, row[index]);
            }
        }

        return image.ToArray();
    }

    private static void AppendValue(Stream stream, DbColumnType type, object? value)
    {
        switch (type)
        {
            case DbColumnType.Boolean:
                stream.WriteByte((bool)value! ? (byte)1 : (byte)0);
                return;
            case DbColumnType.Int32:
                WriteInt32(stream, (int)value!);
                return;
            case DbColumnType.Int64:
                WriteInt64(stream, (long)value!);
                return;
            case DbColumnType.Single:
                WriteSingle(stream, (float)value!);
                return;
            case DbColumnType.StringU8:
                WriteStringU8(stream, (string)value!);
                return;
            case DbColumnType.StringU16:
                WriteStringU16(stream, (string)value!);
                return;
            case DbColumnType.OptionalStringU8:
            case DbColumnType.OptionalStringU16:
                stream.WriteByte(value is null ? (byte)0 : (byte)1);
                if (value is string optionalValue)
                {
                    WriteString(stream, type == DbColumnType.OptionalStringU8 ? DbColumnType.StringU8 : DbColumnType.StringU16, optionalValue);
                }

                return;
            default:
                throw new ArgumentOutOfRangeException(nameof(type));
        }
    }

    private static void WriteString(Stream stream, DbColumnType type, string value)
    {
        if (type == DbColumnType.StringU8)
        {
            WriteStringU8(stream, value);
        }
        else
        {
            WriteStringU16(stream, value);
        }
    }

    private static void WriteStringU8(Stream stream, string value)
    {
        var bytes = Encoding.UTF8.GetBytes(value);
        WriteUInt16(stream, checked((ushort)bytes.Length));
        stream.Write(bytes);
    }

    private static void WriteStringU16(Stream stream, string value)
    {
        WriteUInt16(stream, checked((ushort)value.Length));
        stream.Write(Encoding.Unicode.GetBytes(value));
    }

    private static void WriteUInt16(Stream stream, ushort value)
    {
        Span<byte> bytes = stackalloc byte[sizeof(ushort)];
        BinaryPrimitives.WriteUInt16LittleEndian(bytes, value);
        stream.Write(bytes);
    }

    private static void WriteInt32(Stream stream, int value)
    {
        Span<byte> bytes = stackalloc byte[sizeof(int)];
        BinaryPrimitives.WriteInt32LittleEndian(bytes, value);
        stream.Write(bytes);
    }

    private static void WriteInt64(Stream stream, long value)
    {
        Span<byte> bytes = stackalloc byte[sizeof(long)];
        BinaryPrimitives.WriteInt64LittleEndian(bytes, value);
        stream.Write(bytes);
    }

    private static void WriteSingle(Stream stream, float value)
    {
        Span<byte> bytes = stackalloc byte[sizeof(float)];
        BinaryPrimitives.WriteSingleLittleEndian(bytes, value);
        stream.Write(bytes);
    }

    private static object?[] MainRow()
    {
        return Row(ThreeKingdomsDbSchema.MainUnits, ("unit", UnitKey));
    }

    private static object?[] UnitVariantRow(string? faction, string manVariant, string? mountVariant)
    {
        return Row(ThreeKingdomsDbSchema.UnitVariants,
            ("name", UnitKey), ("faction", faction), ("man_variant", manVariant),
            ("mount_variant", mountVariant), ("composed_entity", "composed"));
    }

    private static object?[] VariantRow(string key, string? filename)
    {
        return Row(ThreeKingdomsDbSchema.Variants, ("variant_name", key), ("variant_filename", filename));
    }

    private static object?[] MensRow(string? animation)
    {
        return Row(ThreeKingdomsDbSchema.Mens, ("key", "man"), ("animation", animation));
    }

    private static object?[] ComposedRow(string? man)
    {
        return Row(ThreeKingdomsDbSchema.ComposedEntities, ("key", "composed"), ("man", man));
    }

    private static object?[] Row(DbSchema schema, params (string Name, object? Value)[] overrides)
    {
        var values = schema.Columns.Select(column => column.Type switch
        {
            DbColumnType.Boolean => (object?)false,
            DbColumnType.Int32 => 0,
            DbColumnType.Int64 => 0L,
            DbColumnType.Single => 0f,
            DbColumnType.StringU8 or DbColumnType.StringU16 => string.Empty,
            DbColumnType.OptionalStringU8 or DbColumnType.OptionalStringU16 => null,
            _ => throw new ArgumentOutOfRangeException(nameof(schema)),
        }).ToArray();
        foreach (var (name, value) in overrides)
        {
            values[schema.ColumnIndex(name)] = value;
        }

        return values;
    }

    private sealed class CountingStream(byte[] bytes) : MemoryStream(bytes)
    {
        public long BytesRead { get; private set; }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var read = base.Read(buffer, offset, count);
            BytesRead += read;
            return read;
        }
    }
}

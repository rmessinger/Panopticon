#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Panopticon.FileFormats.Pack;
using Panopticon.IO;

namespace Panopticon.Content.Importing.ThreeKingdoms;

internal sealed record ThreeKingdomsResolvedUnit(
    string UnitKey,
    string? Faction,
    string ManVariantKey,
    string ManVariantFilename,
    string? MountVariantKey,
    string? MountVariantFilename,
    string MensKey,
    string AnimationKey);

/// <summary>Resolves a THREE KINGDOMS unit through the versioned unit-binding tables.</summary>
internal sealed class ThreeKingdomsUnitResolver
{
    private const long MaximumTableBytes = 16 * 1024 * 1024;

    private readonly DbTable _mainUnits;
    private readonly DbTable _unitVariants;
    private readonly DbTable _variants;
    private readonly DbTable _mens;
    private readonly DbTable _composedEntities;

    public ThreeKingdomsUnitResolver(
        DbTable mainUnits,
        DbTable unitVariants,
        DbTable variants,
        DbTable mens,
        DbTable composedEntities)
    {
        _mainUnits = Validate(mainUnits, ThreeKingdomsDbSchema.MainUnits);
        _unitVariants = Validate(unitVariants, ThreeKingdomsDbSchema.UnitVariants);
        _variants = Validate(variants, ThreeKingdomsDbSchema.Variants);
        _mens = Validate(mens, ThreeKingdomsDbSchema.Mens);
        _composedEntities = Validate(composedEntities, ThreeKingdomsDbSchema.ComposedEntities);
    }

    public static ThreeKingdomsUnitResolver Load(FileSystem fileSystem)
    {
        ArgumentNullException.ThrowIfNull(fileSystem);
        return new ThreeKingdomsUnitResolver(
            ReadTable(fileSystem, ThreeKingdomsDbSchema.MainUnits),
            ReadTable(fileSystem, ThreeKingdomsDbSchema.UnitVariants),
            ReadTable(fileSystem, ThreeKingdomsDbSchema.Variants),
            ReadTable(fileSystem, ThreeKingdomsDbSchema.Mens),
            ReadTable(fileSystem, ThreeKingdomsDbSchema.ComposedEntities));
    }

    public ThreeKingdomsResolvedUnit Resolve(string unitKey, string? faction = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(unitKey);

        var main = Unique(
            _mainUnits.Rows.Where(row => Same(row.Get<string>("unit"), unitKey)),
            $"main_units.unit '{unitKey}'");
        var variantBinding = SelectUnitVariant(unitKey, faction);
        var composedKey = variantBinding.Get<string>("composed_entity");
        var composed = Unique(
            _composedEntities.Rows.Where(row => Same(row.Get<string>("key"), composedKey)),
            $"composed_entities.key '{composedKey}'");

        var manKey = RequiredReference(composed.Get<string?>("man"), $"composed_entities.man for '{composedKey}'");
        var man = Unique(_mens.Rows.Where(row => Same(row.Get<string>("key"), manKey)), $"mens.key '{manKey}'");
        var manVariantKey = RequiredReference(variantBinding.Get<string>("man_variant"), $"unit_variants.man_variant for '{unitKey}'");
        var manVariant = FindVariant(manVariantKey, $"unit_variants.man_variant for '{unitKey}'");

        string? mountVariantKey = variantBinding.Get<string?>("mount_variant");
        string? mountFilename = null;
        if (!string.IsNullOrEmpty(mountVariantKey))
        {
            var mountVariant = FindVariant(mountVariantKey, $"unit_variants.mount_variant for '{unitKey}'");
            mountFilename = mountVariant.Get<string?>("variant_filename");
        }

        var manFilename = RequiredReference(manVariant.Get<string?>("variant_filename"), $"variants.variant_filename for '{manVariantKey}'");
        var animationKey = RequiredReference(man.Get<string>("animation"), $"mens.animation for '{manKey}'");
        return new ThreeKingdomsResolvedUnit(
            unitKey,
            string.IsNullOrEmpty(variantBinding.Get<string?>("faction")) ? null : variantBinding.Get<string?>("faction"),
            manVariantKey,
            manFilename,
            mountVariantKey,
            mountFilename,
            manKey,
            animationKey);
    }

    private DbRow SelectUnitVariant(string unitKey, string? faction)
    {
        var candidates = _unitVariants.Rows.Where(row => Same(row.Get<string>("name"), unitKey)).ToArray();
        if (!string.IsNullOrEmpty(faction))
        {
            var exact = candidates.Where(row => Same(row.Get<string?>("faction"), faction)).ToArray();
            if (exact.Length == 1)
            {
                return exact[0];
            }

            if (exact.Length > 1)
            {
                throw Ambiguous($"unit_variants for unit '{unitKey}' and faction '{faction}'", exact.Length);
            }
        }

        var defaults = candidates.Where(row => string.IsNullOrEmpty(row.Get<string?>("faction"))).ToArray();
        if (defaults.Length == 1)
        {
            return defaults[0];
        }

        if (defaults.Length > 1)
        {
            throw Ambiguous($"default unit_variants for unit '{unitKey}'", defaults.Length);
        }

        if (candidates.Length == 1 && string.IsNullOrEmpty(faction))
        {
            return candidates[0];
        }

        if (candidates.Length == 0)
        {
            throw Missing($"unit_variants.name '{unitKey}'");
        }

        if (!string.IsNullOrEmpty(faction))
        {
            throw Missing($"unit_variants for unit '{unitKey}' and faction '{faction}'");
        }

        throw Ambiguous($"unit_variants for unit '{unitKey}'", candidates.Length);
    }

    private DbRow FindVariant(string key, string reference)
    {
        return Unique(_variants.Rows.Where(row => Same(row.Get<string>("variant_name"), key)), $"variants.variant_name '{key}' referenced by {reference}");
    }

    private static DbTable ReadTable(FileSystem fileSystem, DbSchema schema)
    {
        var directory = $@"db\{schema.TableName}";
        var entries = fileSystem.GetFilesInDirectory(directory).ToArray();
        if (entries.Length != 1)
        {
            throw new InvalidDataException($"Expected one table file in '{directory}', found {entries.Length}.");
        }

        var entry = entries[0];
        if (entry.Length > MaximumTableBytes)
        {
            throw new InvalidDataException($"Table '{entry.FilePath}' is {entry.Length} bytes, above the {MaximumTableBytes}-byte resolver limit.");
        }

        using var source = entry.Open();
        return ReadTable(source, entry.FilePath, schema, entry.Length);
    }

    internal static DbTable ReadTable(Stream source, string path, DbSchema schema, long declaredLength)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(schema);
        if (declaredLength < 0 || declaredLength > MaximumTableBytes)
        {
            throw new InvalidDataException($"Table '{path}' has invalid declared length {declaredLength}; the supported range is 0 to {MaximumTableBytes} bytes.");
        }

        using var buffer = new MemoryStream(checked((int)declaredLength));
        var bytesRemaining = declaredLength + 1;
        var bytes = new byte[8192];
        while (bytesRemaining > 0)
        {
            var read = source.Read(bytes, 0, (int)Math.Min(bytes.Length, bytesRemaining));
            if (read == 0)
            {
                break;
            }

            buffer.Write(bytes, 0, read);
            bytesRemaining -= read;
        }

        if (buffer.Length < declaredLength)
        {
            throw new InvalidDataException($"Table '{path}' yielded {buffer.Length} bytes, expected {declaredLength}.");
        }

        if (buffer.Length > declaredLength)
        {
            throw new InvalidDataException($"Table '{path}' yielded more than its declared length of {declaredLength} bytes.");
        }

        buffer.Position = 0;
        return DbTable.Read(buffer, path, schema);
    }

    private static DbTable Validate(DbTable table, DbSchema expected)
    {
        ArgumentNullException.ThrowIfNull(table);
        if (table.Schema.TableName != expected.TableName || table.Version != expected.Version)
        {
            throw new InvalidDataException(
                $"Resolver expected '{expected.TableName}' version {expected.Version}, found '{table.Schema.TableName}' version {table.Version}.");
        }

        return table;
    }

    private static DbRow Unique(IEnumerable<DbRow> rows, string reference)
    {
        var matches = rows.Take(2).ToArray();
        return matches.Length switch
        {
            1 => matches[0],
            0 => throw Missing(reference),
            _ => throw Ambiguous(reference, 2),
        };
    }

    private static string RequiredReference(string? value, string reference)
    {
        return string.IsNullOrWhiteSpace(value) ? throw Missing(reference) : value;
    }

    private static bool Same(string? left, string? right)
    {
        return string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
    }

    private static InvalidOperationException Missing(string reference)
    {
        return new InvalidOperationException($"Missing required THREE KINGDOMS reference: {reference}.");
    }

    private static InvalidOperationException Ambiguous(string reference, int count)
    {
        return new InvalidOperationException($"Ambiguous THREE KINGDOMS reference: {reference} matched at least {count} rows.");
    }
}

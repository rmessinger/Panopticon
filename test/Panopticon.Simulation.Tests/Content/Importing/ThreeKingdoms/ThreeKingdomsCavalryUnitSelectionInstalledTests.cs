#nullable enable
using System;
using System.IO;
using System.Linq;
using Panopticon.Content.Importing.ThreeKingdoms;
using Panopticon.FileFormats.Pack;
using Panopticon.IO;
using Xunit;
using Xunit.Abstractions;

namespace Panopticon.Tests.Content.Importing.ThreeKingdoms;

/// <summary>
/// Confirms the cavalry unit choice from the installed tables. Stated rule: unit_variants rows whose name starts with
/// <c>3k_main_</c> and contains <c>lancer</c>, with no faction on the row, a non-null mount_variant, no standard_bearer,
/// captain, officer or veteran suffix, and a mens animation of <c>cavalry_2h250</c>. Exactly one row must pass, and
/// <see cref="ThreeKingdomsUnitResolver"/> must resolve it. Requires THREE_KINGDOMS_PATH.
/// </summary>
public sealed class ThreeKingdomsCavalryUnitSelectionInstalledTests
{
    private const string ExpectedUnit = "3k_main_unit_fire_mounted_lancer_militia";
    private const string ExpectedAnimation = "cavalry_2h250";
    private static readonly string[] ExcludedSuffixes = { "standard_bearer", "captain", "officer", "veteran" };

    private readonly ITestOutputHelper _output;

    public ThreeKingdomsCavalryUnitSelectionInstalledTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [ThreeKingdomsFact]
    public void LancerRuleSelectsExactlyOneUnitAndResolverAgrees()
    {
        using var fileSystem = new PackFileSystem(ThreeKingdomsInstall.GetDataDirectory());
        DbTable unitVariants = ReadTable(fileSystem, ThreeKingdomsDbSchema.UnitVariants);
        DbTable composed = ReadTable(fileSystem, ThreeKingdomsDbSchema.ComposedEntities);
        DbTable mens = ReadTable(fileSystem, ThreeKingdomsDbSchema.Mens);

        var candidates = unitVariants.Rows
            .Where(row => (row.Get<string?>("name") ?? string.Empty).StartsWith("3k_main_", StringComparison.Ordinal))
            .Where(row => (row.Get<string?>("name") ?? string.Empty).Contains("lancer", StringComparison.Ordinal))
            .Where(row => string.IsNullOrEmpty(row.Get<string?>("faction")))
            .Where(row => !string.IsNullOrEmpty(row.Get<string?>("mount_variant")))
            .Where(row => !ExcludedSuffixes.Any(suffix => (row.Get<string?>("name") ?? string.Empty).Contains(suffix, StringComparison.Ordinal)))
            .Where(row => AnimationOf(row, composed, mens) == ExpectedAnimation)
            .Select(row => row.Get<string>("name"))
            .ToArray();

        foreach (var name in candidates)
        {
            _output.WriteLine($"rule candidate: {name}");
        }

        Assert.Equal(new[] { ExpectedUnit }, candidates);

        ThreeKingdomsResolvedUnit resolved = ThreeKingdomsUnitResolver.Load(fileSystem).Resolve(ExpectedUnit);
        Assert.Equal(ExpectedAnimation, resolved.AnimationKey);
        Assert.Equal(ExpectedUnit, resolved.ManVariantKey);
        Assert.Equal("unit_fire_mounted_lancer_militia", resolved.ManVariantFilename);
        Assert.False(string.IsNullOrEmpty(resolved.MountVariantFilename));
        _output.WriteLine(
            $"resolved: man_variant '{resolved.ManVariantKey}' -> '{resolved.ManVariantFilename}'; " +
            $"mount_variant '{resolved.MountVariantKey}' -> '{resolved.MountVariantFilename}'; animation '{resolved.AnimationKey}'.");
    }

    private static string? AnimationOf(DbRow row, DbTable composed, DbTable mens)
    {
        var composedKey = row.Get<string?>("composed_entity");
        var composedRow = composed.Rows.FirstOrDefault(c => c.Get<string?>("key") == composedKey);
        var manKey = composedRow?.Get<string?>("man");
        return mens.Rows.FirstOrDefault(m => m.Get<string?>("key") == manKey)?.Get<string?>("animation");
    }

    private static DbTable ReadTable(PackFileSystem fileSystem, DbSchema schema)
    {
        var entry = fileSystem.GetFilesInDirectory($@"db\{schema.TableName}").Single();
        using var stream = entry.Open();
        return ThreeKingdomsUnitResolver.ReadTable(stream, entry.FilePath, schema, entry.Length);
    }
}

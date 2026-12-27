#nullable enable
using System;
using System.Globalization;
using System.Linq;
using Panopticon.Content.Importing.ThreeKingdoms;
using Panopticon.FileFormats.Pack;
using Panopticon.IO;
using Xunit;
using Xunit.Abstractions;

namespace Panopticon.Tests.Content.Importing.ThreeKingdoms;

/// <summary>
/// Reads the scale columns of the installed <c>variants</c> table for the C9d proof units. Read-only: the values are
/// pinned, never applied. Requires THREE_KINGDOMS_PATH.
/// </summary>
public sealed class ThreeKingdomsVariantScaleInstalledTests
{
    private const string LancerManVariant = "3k_main_unit_fire_mounted_lancer_militia";
    private const string LancerMountVariant = "3k_main_unit_set_mount_horse_unit_mixed_no_white";
    private const string WoodSpearManVariant = "3k_main_unit_wood_spear_warriors";

    private readonly ITestOutputHelper _output;

    public ThreeKingdomsVariantScaleInstalledTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [ThreeKingdomsFact]
    public void ScaleColumnsOfProofVariantsAreReadVerbatim()
    {
        using var fileSystem = new PackFileSystem(ThreeKingdomsInstall.GetDataDirectory());
        var entry = fileSystem.GetFilesInDirectory($@"db\{ThreeKingdomsDbSchema.Variants.TableName}").Single();
        using var stream = entry.Open();
        DbTable table = ThreeKingdomsUnitResolver.ReadTable(stream, entry.FilePath, ThreeKingdomsDbSchema.Variants, entry.Length);

        // Pinned from the installed table (read 2026-12-26). The proof applies none of these values; scale is fixed at 2.474.
        var expected = new[]
        {
            (Name: LancerManVariant, MountScale: 1f, Scale: 1f, ScaleVariation: 0.07500001f),
            (Name: LancerMountVariant, MountScale: 1f, Scale: 1f, ScaleVariation: 0f),
            (Name: WoodSpearManVariant, MountScale: 1f, Scale: 1f, ScaleVariation: 0.07500001f),
        };

        foreach (var want in expected)
        {
            var rows = table.Rows.Where(row => row.Get<string>("variant_name") == want.Name).ToArray();
            Assert.Single(rows);
            var row = rows[0];
            var mountScale = row.Get<float>("mount_scale");
            var scale = row.Get<float>("scale");
            var scaleVariation = row.Get<float>("scale_variation");
            _output.WriteLine(
                $"{want.Name}: mount_scale {mountScale.ToString("R", CultureInfo.InvariantCulture)}, " +
                $"scale {scale.ToString("R", CultureInfo.InvariantCulture)}, " +
                $"scale_variation {scaleVariation.ToString("R", CultureInfo.InvariantCulture)}");
            Assert.Equal(want.MountScale, mountScale);
            Assert.Equal(want.Scale, scale);
            Assert.Equal(want.ScaleVariation, scaleVariation);
        }
    }
}

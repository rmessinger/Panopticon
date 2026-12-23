using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Panopticon.FileFormats.Pack;
using Panopticon.FileFormats.Shogun2;
using Panopticon.IO;
using Xunit;
using Xunit.Abstractions;

namespace Panopticon.Tests.Content.Importing.Shogun2;

/// <summary>
/// Reads the installed SHOGUN 2 binding tables and resolves a proof unit and a mounted unit through
/// them to their variant files and animation tables. Interactive: requires SHOGUN2_PATH pointing at
/// the install root that holds data. Tests skip at discovery when it is unset.
/// </summary>
[Trait("Category", "Interactive")]
public sealed class Shogun2DbTableTests
{
    private const string UnitsDirectory = @"db\units_tables";
    private const string UnitStatsLandDirectory = @"db\unit_stats_land_tables";
    private const string BattleEntitiesDirectory = @"db\battle_entities_tables";
    private const string MountVariantsDirectory = @"db\mount_variants_tables";
    private const string UniformsDirectory = @"db\uniforms_tables";
    private const string AnimationTablesPath = @"animations\animation_tables\animation_tables.txt";
    private const string ProofUnit = "Inf_Spear_Yari_Ashigaru";
    private const string MountedUnit = "Cav_Spear_Yari_Cavalry";
    private const string MountedHorseKey = "shogun_horse_samurai";

    private static readonly (string Directory, int Version, int Rows, int Columns)[] Census =
    {
        (UnitsDirectory, 13, 432, 37),
        (UnitStatsLandDirectory, 16, 340, 113),
        (BattleEntitiesDirectory, 0, 42, 21),
        (MountVariantsDirectory, 0, 24, 3),
        (UniformsDirectory, 3, 331, 8),
    };

    private static readonly string[] MountDisplayKeys =
    {
        "Horse_Shogun_Cav_Samurai_Chestnut",
        "Horse_Shogun_Cav_Samurai_Brown",
        "Horse_Shogun_Cav_Samurai_Palomino",
        "Horse_Shogun_Cav_Samurai_Tan",
        "Horse_Shogun_Cav_Samurai_Bay",
        "Horse_Shogun_Cav_Samurai_Grey",
    };

    private readonly ITestOutputHelper _output;

    public Shogun2DbTableTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Shogun2Fact]
    public void InstalledBindingTablesReadExactlyWithMeasuredCounts()
    {
        using var fileSystem = Shogun2Install.CreateFileSystem();

        foreach (var (directory, version, rows, columns) in Census)
        {
            var entries = fileSystem.GetFilesInDirectory(directory).ToArray();
            Assert.Single(entries);

            var entry = entries[0];
            var tableName = TableNameOf(entry);
            Assert.True(Shogun2DbSchema.TryGet(tableName, out var schema), $"No schema for '{tableName}'.");

            using var stream = entry.Open();
            var table = DbTable.Read(stream, entry.FilePath, schema);

            Assert.Equal(version, table.Version);
            Assert.Equal(rows, table.RowCount);
            Assert.Equal(columns, schema.Columns.Count);
            Assert.Equal(table.RowCount, table.Rows.Count);
            Assert.Equal(36, table.Guid.Length);
            _output.WriteLine($"{tableName}: version {table.Version}, rows {table.RowCount}, columns {schema.Columns.Count}, guid {table.Guid}");
        }
    }

    [Shogun2Fact]
    public void ProofUnitResolvesThroughTablesToVariantFilesAndAnimationTable()
    {
        using var fileSystem = Shogun2Install.CreateFileSystem();
        var units = ReadTable(fileSystem, UnitsDirectory, Shogun2DbSchema.Units);
        var unitStats = ReadTable(fileSystem, UnitStatsLandDirectory, Shogun2DbSchema.UnitStatsLand);
        var battleEntities = ReadTable(fileSystem, BattleEntitiesDirectory, Shogun2DbSchema.BattleEntities);
        var uniforms = ReadTable(fileSystem, UniformsDirectory, Shogun2DbSchema.Uniforms);
        ReadTable(fileSystem, MountVariantsDirectory, Shogun2DbSchema.MountVariants);

        var unit = SingleRow(units, "key", ProofUnit);
        Assert.Equal("infantry_melee", unit.Get<string>("category"));
        Assert.Equal("infantry_spearman", unit.Get<string>("class"));
        Assert.Equal("ashigaru", unit.Get<string>("unit_caste"));

        var stats = SingleRow(unitStats, "key", ProofUnit);
        Assert.Equal(200, stats.Get<int>("men"));
        Assert.Equal("shogun_inf_yari_ash", stats.Get<string>("man_entity"));
        Assert.Equal("shogun_man_yari_pike", stats.Get<string>("man_animations_table"));
        Assert.Null(stats.Get<string?>("mount_model"));
        Assert.Null(stats.Get<string?>("mount_entity"));
        Assert.Null(stats.Get<string?>("mount_animations_table"));

        var entity = SingleRow(battleEntities, "key", "shogun_inf_yari_ash");
        Assert.Equal("infantry", entity.Get<string>("class_validation"));
        Assert.Equal("man", entity.Get<string>("type"));

        var uniform = SingleUniform(uniforms, ProofUnit);
        var soldierName = uniform.Get<string>("Filename");
        var officerName = uniform.Get<string>("officer_filename");
        var standardBearerName = uniform.Get<string>("standard_bearer_filename");
        Assert.Equal("Default_Yari_Ashigaru", uniform.Get<string>("Uniform_Name"));
        Assert.Equal("Ashigaru_Inf_Yari_Ashigaru", soldierName);
        Assert.Equal("Samurai_Inf_Yari_Ashigaru", officerName);
        Assert.Equal("Ashigaru_Inf_Yari_Ashigaru", standardBearerName);
        Assert.Null(uniform.Get<string?>("musician_filename"));

        AssertVariantSignature(fileSystem, $"{soldierName}.soldier");
        AssertVariantSignature(fileSystem, $"{officerName}.officer");
        AssertVariantSignature(fileSystem, $"{standardBearerName}.standard_bearer");
        Assert.Null(fileSystem.GetFile(UnitVariantPath($"{soldierName}.musician")));

        var animationText = ReadAnimationTables(fileSystem);
        var block = AnimationBlock(animationText, "shogun_man_yari_pike");
        Assert.Contains("man_shogun", block);
        Assert.Contains("shogun_man_yari_pike_combat_fragment", block);
        Assert.Contains("shogun_mount_horse_yari", block);

        _output.WriteLine($"{ProofUnit}: units category {unit.Get<string>("category")}, class {unit.Get<string>("class")}, unit_caste {unit.Get<string>("unit_caste")}");
        _output.WriteLine($"  unit_stats_land: men {stats.Get<int>("men")}, man_entity {stats.Get<string>("man_entity")}, man_animations_table {stats.Get<string>("man_animations_table")}");
        _output.WriteLine($"  battle_entities: {entity.Get<string>("key")} class_validation {entity.Get<string>("class_validation")}, type {entity.Get<string>("type")}");
        _output.WriteLine($"  uniforms: Uniform_Name {uniform.Get<string>("Uniform_Name")}");
        _output.WriteLine($"  soldier variant: {UnitVariantPath($"{soldierName}.soldier")}");
        _output.WriteLine($"  officer variant: {UnitVariantPath($"{officerName}.officer")}");
        _output.WriteLine($"  standard_bearer variant: {UnitVariantPath($"{standardBearerName}.standard_bearer")}");
        _output.WriteLine($"  musician variant: none (musician_filename is null)");
        _output.WriteLine($"  animation table: {block.Split('\n')[0].Trim()} ({block.Split('\n').Length} lines)");
    }

    [Shogun2Fact]
    public void MountedUnitResolvesToMountVariants()
    {
        using var fileSystem = Shogun2Install.CreateFileSystem();
        var unitStats = ReadTable(fileSystem, UnitStatsLandDirectory, Shogun2DbSchema.UnitStatsLand);
        var battleEntities = ReadTable(fileSystem, BattleEntitiesDirectory, Shogun2DbSchema.BattleEntities);
        var mountVariants = ReadTable(fileSystem, MountVariantsDirectory, Shogun2DbSchema.MountVariants);
        var uniforms = ReadTable(fileSystem, UniformsDirectory, Shogun2DbSchema.Uniforms);

        var stats = SingleRow(unitStats, "key", MountedUnit);
        Assert.Equal(MountedHorseKey, stats.Get<string>("mount_model"));
        Assert.Equal("shogun_horse_yari", stats.Get<string>("mount_entity"));
        Assert.Equal("shogun_mount_horse_yari", stats.Get<string>("mount_animations_table"));
        Assert.Equal("shogun_inf_samurai", stats.Get<string>("man_entity"));
        Assert.Equal("shogun_man_yari", stats.Get<string>("man_animations_table"));

        var horse = SingleRow(battleEntities, "key", "shogun_horse_yari");
        Assert.Equal("horse", horse.Get<string>("type"));

        var variants = mountVariants.Rows.Where(row => row.Get<string>("mount_key") == MountedHorseKey).ToArray();
        Assert.Equal(MountDisplayKeys.Length, variants.Length);
        Assert.All(variants, row => Assert.Equal(1f, row.Get<float>("weight")));

        var displayKeys = variants.Select(row => row.Get<string>("display_key")).OrderBy(key => key, StringComparer.Ordinal).ToArray();
        Assert.Equal(MountDisplayKeys.OrderBy(key => key, StringComparer.Ordinal).ToArray(), displayKeys);
        foreach (var displayKey in displayKeys)
        {
            AssertVariantSignature(fileSystem, displayKey);
        }

        var animationText = ReadAnimationTables(fileSystem);
        Assert.Contains("animation_table shogun_mount_horse_yari", animationText);

        var uniform = SingleUniform(uniforms, MountedUnit);
        Assert.Equal("Samurai_Cav_Yari_Cavalry", uniform.Get<string>("Filename"));

        _output.WriteLine($"{MountedUnit}: mount_model {MountedHorseKey}, mount_entity shogun_horse_yari, mount_animations_table shogun_mount_horse_yari");
        _output.WriteLine($"  mount_variants: {displayKeys.Length} display keys with weight 1 each");
    }

    [Shogun2Fact]
    public void EverySoldierVariantAndMountDisplayVariantExistsInThePacks()
    {
        using var fileSystem = Shogun2Install.CreateFileSystem();
        var uniforms = ReadTable(fileSystem, UniformsDirectory, Shogun2DbSchema.Uniforms);
        var mountVariants = ReadTable(fileSystem, MountVariantsDirectory, Shogun2DbSchema.MountVariants);

        var filename = CountRoleResolutions(fileSystem, uniforms, "Filename", "soldier");
        var officer = CountRoleResolutions(fileSystem, uniforms, "officer_filename", "officer");
        var standardBearer = CountRoleResolutions(fileSystem, uniforms, "standard_bearer_filename", "standard_bearer");
        var musician = CountRoleResolutions(fileSystem, uniforms, "musician_filename", "musician");

        var displayPresent = mountVariants.Rows.Count(row => fileSystem.GetFile(UnitVariantPath(row.Get<string>("display_key"))) is not null);

        _output.WriteLine($"Filename (soldier): present {filename.Present}, missing {filename.Missing} ({string.Join(", ", filename.MissingNames)})");
        _output.WriteLine($"officer_filename: present {officer.Present}, missing {officer.Missing} ({string.Join(", ", officer.MissingNames)})");
        _output.WriteLine($"standard_bearer_filename: present {standardBearer.Present}, missing {standardBearer.Missing}");
        _output.WriteLine($"musician_filename: present {musician.Present}, missing {musician.Missing}");
        _output.WriteLine($"mount_variants.display_key: present {displayPresent} of {mountVariants.Rows.Count}");

        Assert.Equal(331, filename.Present);
        Assert.Equal(0, filename.Missing);
        Assert.Equal(331, officer.Present + officer.Missing);
        Assert.Equal(329, officer.Present);
        Assert.Equal(2, officer.Missing);
        Assert.All(officer.MissingNames, name => Assert.Equal("Special_Inf_tercos", name));
        Assert.Equal(153, standardBearer.Present);
        Assert.Equal(30, standardBearer.Missing);
        Assert.Equal(11, musician.Present);
        Assert.Equal(0, musician.Missing);
        Assert.Equal(24, mountVariants.Rows.Count);
        Assert.Equal(24, displayPresent);
    }

    private static DbTable ReadTable(PackFileSystem fileSystem, string directory, DbSchema schema)
    {
        var entry = fileSystem.GetFilesInDirectory(directory).Single();
        using var stream = entry.Open();
        return DbTable.Read(stream, entry.FilePath, schema);
    }

    private static string TableNameOf(FileSystemEntry entry)
    {
        var directory = Path.GetDirectoryName(entry.FilePath) ?? throw new InvalidDataException($"'{entry.FilePath}' has no directory.");
        return Path.GetFileName(directory);
    }

    private static DbRow SingleRow(DbTable table, string columnName, string value)
    {
        return Assert.Single(table.Rows, row => row.Get<string?>(columnName) == value);
    }

    private static DbRow SingleUniform(DbTable uniforms, string unit)
    {
        return Assert.Single(uniforms.Rows, row => row.Get<string?>("Unit") == unit && row.Get<string?>("Faction") is null);
    }

    private static string UnitVariantPath(string stem)
    {
        return $@"variantmodels\units\{stem.ToLowerInvariant()}.unit_variant";
    }

    private static void AssertVariantSignature(PackFileSystem fileSystem, string stem)
    {
        var entry = fileSystem.GetFile(UnitVariantPath(stem));
        Assert.NotNull(entry);

        using var stream = entry!.Open();
        var signature = new byte[4];
        stream.ReadExactly(signature, 0, signature.Length);
        Assert.Equal("VRNT", Encoding.ASCII.GetString(signature));
    }

    private static (int Present, int Missing, List<string> MissingNames) CountRoleResolutions(PackFileSystem fileSystem, DbTable uniforms, string columnName, string role)
    {
        var present = 0;
        var missing = new List<string>();
        foreach (var row in uniforms.Rows)
        {
            var name = row.Get<string?>(columnName);
            if (name is null)
            {
                continue;
            }

            if (fileSystem.GetFile(UnitVariantPath($"{name}.{role}")) is null)
            {
                missing.Add(name);
            }
            else
            {
                present++;
            }
        }

        return (present, missing.Count, missing);
    }

    private static string ReadAnimationTables(PackFileSystem fileSystem)
    {
        var entry = fileSystem.GetFile(AnimationTablesPath);
        Assert.NotNull(entry);

        using var stream = entry!.Open();
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    private static string AnimationBlock(string text, string tableName)
    {
        var lines = text.Split('\n');
        var start = Array.FindIndex(lines, line => line.Trim() == $"animation_table {tableName}");
        Assert.True(start >= 0, $"animation_table {tableName} not found.");

        var end = Array.FindIndex(lines, start, line => line.Trim() == "}");
        Assert.True(end >= 0, $"No closing brace after animation_table {tableName}.");

        return string.Join('\n', lines[start..(end + 1)]);
    }
}

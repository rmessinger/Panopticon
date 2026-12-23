using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.Shogun2;
using Panopticon.FileFormats.Shogun2;
using Panopticon.IO;
using Xunit;
using Xunit.Abstractions;

namespace Panopticon.Tests.Content.Importing.Shogun2;

/// <summary>
/// Installed-pack checks for <c>.unit_variant</c> files: parse census, resolution of every mesh and texture,
/// the DB-driven proof unit, the uniforms census, and composition. Requires SHOGUN2_PATH.
/// </summary>
[Trait("Category", "Interactive")]
public sealed class Shogun2VariantTests
{
    private const string ProofUnit = "Inf_Spear_Yari_Ashigaru";
    private const string MountedUnit = "Cav_Spear_Yari_Cavalry";
    private const string ChestnutPath = @"variantmodels\units\horse_shogun_cav_samurai_chestnut.unit_variant";
    private const string ChestnutBodyStem = "variantmodels/unitparts/horse/_horseparts/chestnut/texture";
    private const int ExpectedVersion2Files = 974;
    private const int ExpectedVersion0Files = 268;
    private const int ExpectedChoices = 12833;
    private const int ExpectedSoldierSlots = 7;
    private const int ExpectedManBones = 48;
    private const int ExpectedHorseBones = 40;
    private const int ComposedSoldiers = 16;

    private static readonly string[] TextureSuffixes =
    {
        "_basecolor.dds",
        "_normal.dds",
        "_mra.dds",
        "_colour_mask.dds",
        "_diffuse.dds",
    };

    /// <summary>
    /// Choices whose texture stem has no file in the packs. All six sit in the version 0 file
    /// <c>horse_cav_.unit_variant</c>, whose stem <c>tex1_is</c> is stored as such; their meshes resolve.
    /// </summary>
    private static readonly string[] KnownUnresolvedStems =
    {
        @"variantmodels/units/horse_cav_.unit_variant (version 0) slot 'body' mesh variantmodels\unitparts\horse\_horseparts\body\horsebody\mesh.variant_part_mesh: stem VariantModels/UnitParts/HORSE/_HorseParts/tex1_is/texture",
        @"variantmodels/units/horse_cav_.unit_variant (version 0) slot 'hat' mesh variantmodels\unitparts\horse\_horseparts\hat\horsehat01\mesh.variant_part_mesh: stem VariantModels/UnitParts/HORSE/_HorseParts/tex1_is/texture",
        @"variantmodels/units/horse_cav_.unit_variant (version 0) slot 'hat' mesh variantmodels\unitparts\horse\_horseparts\hat\horsehat02\mesh.variant_part_mesh: stem VariantModels/UnitParts/HORSE/_HorseParts/tex1_is/texture",
        @"variantmodels/units/horse_cav_.unit_variant (version 0) slot 'head' mesh variantmodels\unitparts\horse\_horseparts\head\horsehead01\mesh.variant_part_mesh: stem VariantModels/UnitParts/HORSE/_HorseParts/tex1_is/texture",
        @"variantmodels/units/horse_cav_.unit_variant (version 0) slot 'head' mesh variantmodels\unitparts\horse\_horseparts\head\horsehead02\mesh.variant_part_mesh: stem VariantModels/UnitParts/HORSE/_HorseParts/tex1_is/texture",
        @"variantmodels/units/horse_cav_.unit_variant (version 0) slot 'head' mesh variantmodels\unitparts\horse\_horseparts\head\horsehead03\mesh.variant_part_mesh: stem VariantModels/UnitParts/HORSE/_HorseParts/tex1_is/texture",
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

    /// <summary>
    /// Distinct <c>role | path</c> unit variant files absent from the packs. Measured by <see cref="UniformsCensus"/>
    /// on the installed packs: one officer file and 14 standard bearer files, shared by 2 officer and 30
    /// standard bearer uniforms rows.
    /// </summary>
    private static readonly string[] KnownMissing =
    {
        @"officer | variantmodels\units\special_inf_tercos.officer.unit_variant",
        @"standard_bearer | variantmodels\units\boshin_modern_art_armstrong_guns.standard_bearer.unit_variant",
        @"standard_bearer | variantmodels\units\boshin_modern_art_coastal_guns.standard_bearer.unit_variant",
        @"standard_bearer | variantmodels\units\boshin_modern_art_gatling_guns.standard_bearer.unit_variant",
        @"standard_bearer | variantmodels\units\boshin_modern_art_parrot_guns.standard_bearer.unit_variant",
        @"standard_bearer | variantmodels\units\boshin_traditional_art_wooden_cannons.standard_bearer.unit_variant",
        @"standard_bearer | variantmodels\units\boshin_modern_cav_carbine_cavalry.standard_bearer.unit_variant",
        @"standard_bearer | variantmodels\units\boshin_modern_cav_imperial_guard_cavalry.standard_bearer.unit_variant",
        @"standard_bearer | variantmodels\units\boshin_modern_cav_revolver_cavalry.standard_bearer.unit_variant",
        @"standard_bearer | variantmodels\units\boshin_modern_cav_shogunate_guard_cavalry.standard_bearer.unit_variant",
        @"standard_bearer | variantmodels\units\boshin_traditional_cav_yari_ki.standard_bearer.unit_variant",
        @"standard_bearer | variantmodels\units\boshin_modern_cav_sabre_cavalry.standard_bearer.unit_variant",
        @"standard_bearer | variantmodels\units\boshin_modern_gen_generals_bodyguard.standard_bearer.unit_variant",
        @"standard_bearer | variantmodels\units\boshin_traditional_gen_hatamoto.standard_bearer.unit_variant",
        @"standard_bearer | variantmodels\units\special_inf_tercos.standard_bearer.unit_variant",
    };

    private readonly ITestOutputHelper _output;

    public Shogun2VariantTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Shogun2Fact]
    public void EveryUnitVariantFileParses()
    {
        using var fileSystem = Shogun2Install.CreateFileSystem();
        var entries = fileSystem.GetFilesInDirectory(string.Empty, "*.unit_variant", SearchOption.AllDirectories).ToList();

        var version0 = 0;
        var version2 = 0;
        var failures = new List<(string Path, string Reason)>();
        foreach (var entry in entries)
        {
            try
            {
                using var stream = entry.Open();
                var file = VrntFile.Read(stream, entry.FilePath);
                if (file.Version == 0)
                {
                    version0++;
                }
                else
                {
                    version2++;
                }
            }
            catch (InvalidDataException exception)
            {
                failures.Add((entry.FilePath, exception.Message));
            }
        }

        _output.WriteLine($"Unit variant files: {entries.Count} (version 2: {version2}, version 0: {version0}); failures: {failures.Count}.");
        foreach (var (path, reason) in failures)
        {
            _output.WriteLine($"  FAIL {path}: {reason}");
        }

        Assert.Equal(ExpectedVersion2Files, version2);
        Assert.Equal(ExpectedVersion0Files, version0);
        Assert.Empty(failures);
    }

    [Shogun2Fact]
    public void EveryMeshAndTextureStemResolvesInThePacks()
    {
        using var fileSystem = Shogun2Install.CreateFileSystem();
        var entries = fileSystem.GetFilesInDirectory(string.Empty, "*.unit_variant", SearchOption.AllDirectories).ToList();

        var choices = 0;
        var unresolvedMeshes = new List<string>();
        var unresolvedStems = new List<string>();
        foreach (var entry in entries)
        {
            using var stream = entry.Open();
            var file = VrntFile.Read(stream, entry.FilePath);
            foreach (var slot in file.Slots)
            {
                foreach (var choice in slot.Choices)
                {
                    choices++;
                    var mesh = Shogun2UnitVariantComposer.PartMeshPath(choice);
                    if (fileSystem.GetFile(mesh) is null)
                    {
                        unresolvedMeshes.Add($"{entry.FilePath}: {mesh}");
                    }

                    var stem = Shogun2UnitVariantComposer.TextureStemOf(choice);
                    if (!TextureSuffixes.Any(suffix => fileSystem.GetFile(stem + suffix) is not null))
                    {
                        unresolvedStems.Add(
                            $"{entry.FilePath} (version {file.Version}) slot '{slot.Name}' mesh {mesh}: stem {stem}");
                    }
                }
            }
        }

        _output.WriteLine($"Choices checked: {choices}. Unresolved meshes: {unresolvedMeshes.Count}. Unresolved texture stems: {unresolvedStems.Count}.");
        foreach (var line in unresolvedMeshes.Concat(unresolvedStems).Take(20))
        {
            _output.WriteLine($"  UNRESOLVED {line}");
        }

        Assert.Equal(ExpectedChoices, choices);
        Assert.Empty(unresolvedMeshes);
        Assert.Equal(
            KnownUnresolvedStems.OrderBy(s => s, StringComparer.Ordinal),
            unresolvedStems.OrderBy(s => s, StringComparer.Ordinal));
    }

    [Shogun2Fact]
    public void ProofUnitResolvesThroughTheDatabaseToVariantFilesAndMount()
    {
        using var fileSystem = Shogun2Install.CreateFileSystem();
        var resolver = Shogun2UnitVariantResolver.Load(fileSystem);

        var set = resolver.Resolve(ProofUnit, null);
        Assert.Equal(@"variantmodels\units\ashigaru_inf_yari_ashigaru.soldier.unit_variant", set.Soldier.Path);
        Assert.True(set.Soldier.Exists);
        Assert.NotNull(set.Officer);
        Assert.Equal(@"variantmodels\units\samurai_inf_yari_ashigaru.officer.unit_variant", set.Officer.Path);
        Assert.True(set.Officer.Exists);
        Assert.NotNull(set.StandardBearer);
        Assert.Equal(@"variantmodels\units\ashigaru_inf_yari_ashigaru.standard_bearer.unit_variant", set.StandardBearer.Path);
        _output.WriteLine($"Standard bearer {set.StandardBearer.Path}: exists {set.StandardBearer.Exists}.");
        Assert.Null(set.Musician);

        var mount = resolver.ResolveMount(MountedUnit, seed: 1, soldierIndex: 0);
        Assert.NotNull(mount);
        Assert.Contains(mount.DisplayKey, MountDisplayKeys);
        Assert.True(mount.File.Exists);
        _output.WriteLine($"Mount for {MountedUnit} (seed 1): {mount.DisplayKey} -> {mount.File.Path}.");

        var mountBodyStems = ReadBodyStems(fileSystem, mount.File.Path);
        _output.WriteLine($"  body texture stems: {string.Join(", ", mountBodyStems)}");
        var chestnutStems = ReadBodyStems(fileSystem, ChestnutPath);
        Assert.Contains(ChestnutBodyStem, chestnutStems, StringComparer.OrdinalIgnoreCase);
    }

    [Shogun2Fact]
    public void UniformsCensusMatchesTheKnownMissingFiles()
    {
        using var fileSystem = Shogun2Install.CreateFileSystem();
        var resolver = Shogun2UnitVariantResolver.Load(fileSystem);

        var census = UniformsCensus(resolver);
        _output.WriteLine($"Uniforms rows: {census.Rows}.");
        foreach (var role in new[] { "soldier", "officer", "standard_bearer", "musician" })
        {
            var (exists, missing) = census.Counts[role];
            _output.WriteLine($"  {role}: rows exist {exists}, rows missing {missing}.");
        }

        foreach (var line in census.MissingRows)
        {
            _output.WriteLine($"  MISSING ROW {line}");
        }

        _output.WriteLine($"Distinct missing files: {census.MissingFiles.Count}.");
        foreach (var line in census.MissingFiles)
        {
            _output.WriteLine($"  MISSING FILE {line}");
        }

        Assert.Equal(331, census.Rows);
        Assert.Equal(0, census.Counts["soldier"].Missing);
        Assert.Equal(2, census.Counts["officer"].Missing);
        Assert.Equal(30, census.Counts["standard_bearer"].Missing);
        Assert.Equal(0, census.Counts["musician"].Missing);
        Assert.Equal(KnownMissing.OrderBy(s => s, StringComparer.Ordinal), census.MissingFiles.OrderBy(s => s, StringComparer.Ordinal));
    }

    [Shogun2Fact]
    public void ComposesSixteenAshigaruSoldiersThroughOneCache()
    {
        using var fileSystem = Shogun2Install.CreateFileSystem();
        var resolver = Shogun2UnitVariantResolver.Load(fileSystem);
        var soldierPath = resolver.Resolve(ProofUnit, null).Soldier.Path;
        var slotCount = ReadVrnt(fileSystem, soldierPath).Slots.Count;
        Assert.Equal(ExpectedSoldierSlots, slotCount);

        var context = new AssetImportContext(fileSystem, null);
        var cache = new Shogun2PartCache();
        var first = ComposeRun(soldierPath, context, cache, out var timings);

        var signatures = first.Select(s => s.Signature).ToList();
        var distinct = signatures.Distinct(StringComparer.Ordinal).Count();
        _output.WriteLine($"Distinct composition signatures: {distinct} of {ComposedSoldiers}.");
        _output.WriteLine(
            $"Per-soldier composition ms: min {timings.Min():F2}, mean {timings.Average():F2}, max {timings.Max():F2}; total {timings.Sum():F2}.");
        _output.WriteLine($"Cache: {cache.Imports} parts imported, {cache.Hits} hits, {cache.Count} distinct keys.");

        foreach (var soldier in first)
        {
            var model = soldier.Model;
            Assert.Equal(ExpectedManBones, model.Skeleton.Bones.Count);
            Assert.Equal(ImportedSkeletonOrigin.Embedded, model.SkeletonOrigin);
            Assert.Equal(soldier.Picks.Count, model.SubObjects.Count);
            Assert.Equal(0, soldier.RigidPartCount);
            Assert.All(model.SubObjects, s => Assert.True(s.RenderObject is ImportedMesh { IsSkinned: true }));
        }

        Assert.True(distinct > 1, $"distinct signatures {distinct}");

        var repeatA = ComposeRun(soldierPath, context, cache, out _);
        var repeatB = ComposeRun(soldierPath, context, cache, out _);
        foreach (var repeat in new[] { repeatA, repeatB })
        {
            for (var i = 0; i < first.Count; i++)
            {
                Assert.Equal(first[i].Signature, repeat[i].Signature);
                Assert.Equal(SubObjectSummary(first[i].Model), SubObjectSummary(repeat[i].Model));
            }
        }
    }

    [Shogun2Fact]
    public void ComposesChestnutHorseVariantWithFortyBoneSkeleton()
    {
        using var fileSystem = Shogun2Install.CreateFileSystem();
        var context = new AssetImportContext(fileSystem, null);
        var file = ReadVrnt(fileSystem, ChestnutPath);
        Assert.Equal(0, file.Version);

        var cache = new Shogun2PartCache();
        var composed = Shogun2UnitVariantComposer.Compose(ChestnutPath, MountedUnit, "mount", 0, 1, context, cache);

        foreach (var pick in composed.Picks)
        {
            _output.WriteLine($"  pick {pick.Slot}:{pick.ChoiceIndex} mesh {pick.MeshPath} stem {pick.TextureStem}");
        }

        _output.WriteLine($"Horse: {composed.Model.Skeleton.Bones.Count} bones, {composed.Model.SubObjects.Count} sub-objects, rigid parts {composed.RigidPartCount}.");
        Assert.Equal(ExpectedHorseBones, composed.Model.Skeleton.Bones.Count);
        Assert.Equal(ImportedSkeletonOrigin.Embedded, composed.Model.SkeletonOrigin);
        Assert.Equal(composed.Picks.Count, composed.Model.SubObjects.Count);

        var expectedSlots = new[] { "body", "hat", "head", "saddle" }
            .Where(name => file.Slots.Any(s => string.Equals(s.Name, name, StringComparison.Ordinal)));
        foreach (var slot in expectedSlots)
        {
            Assert.Contains(composed.Picks, p => p.Slot == slot);
        }

        Assert.Equal(file.Slots.Count, composed.Picks.Count);
    }

    private static List<Shogun2ComposedSoldier> ComposeRun(
        string soldierPath,
        AssetImportContext context,
        Shogun2PartCache cache,
        out List<double> timings)
    {
        var soldiers = new List<Shogun2ComposedSoldier>(ComposedSoldiers);
        timings = new List<double>(ComposedSoldiers);
        for (var soldier = 0; soldier < ComposedSoldiers; soldier++)
        {
            var clock = Stopwatch.StartNew();
            soldiers.Add(Shogun2UnitVariantComposer.Compose(soldierPath, ProofUnit, "soldier", soldier, 1, context, cache));
            timings.Add(clock.Elapsed.TotalMilliseconds);
        }

        return soldiers;
    }

    private static string SubObjectSummary(ImportedModel model)
    {
        return string.Join(
            ";",
            model.SubObjects.Select(s => $"{s.FullName}:{((ImportedMesh)s.RenderObject).Vertices.Count}"));
    }

    private static VrntFile ReadVrnt(FileSystem fileSystem, string path)
    {
        using var stream = fileSystem.GetFile(path)!.Open();
        return VrntFile.Read(stream, path);
    }

    private static List<string> ReadBodyStems(FileSystem fileSystem, string path)
    {
        var file = ReadVrnt(fileSystem, path);
        return file.Slots
            .Where(s => s.Name == "body")
            .SelectMany(s => s.Choices)
            .Select(Shogun2UnitVariantComposer.TextureStemOf)
            .Distinct(StringComparer.Ordinal)
            .ToList();
    }

    private static UniformsCensusResult UniformsCensus(Shogun2UnitVariantResolver resolver)
    {
        var counts = new Dictionary<string, (int Exists, int Missing)>(StringComparer.Ordinal)
        {
            ["soldier"] = (0, 0),
            ["officer"] = (0, 0),
            ["standard_bearer"] = (0, 0),
            ["musician"] = (0, 0),
        };
        var missingRows = new List<string>();
        var missingFiles = new SortedSet<string>(StringComparer.Ordinal);
        var rows = resolver.ResolveAllRows();
        foreach (var set in rows)
        {
            Tally(set.UnitKey, "soldier", set.Soldier, counts, missingRows, missingFiles);
            Tally(set.UnitKey, "officer", set.Officer, counts, missingRows, missingFiles);
            Tally(set.UnitKey, "standard_bearer", set.StandardBearer, counts, missingRows, missingFiles);
            Tally(set.UnitKey, "musician", set.Musician, counts, missingRows, missingFiles);
        }

        return new UniformsCensusResult(rows.Count, counts, missingRows, missingFiles);
    }

    private static void Tally(
        string unit,
        string role,
        Shogun2VariantFile? file,
        Dictionary<string, (int Exists, int Missing)> counts,
        List<string> missingRows,
        SortedSet<string> missingFiles)
    {
        if (file is null)
        {
            return;
        }

        var (exists, absent) = counts[role];
        if (file.Exists)
        {
            counts[role] = (exists + 1, absent);
            return;
        }

        counts[role] = (exists, absent + 1);
        missingRows.Add($"{unit} | {role} | {file.Path}");
        missingFiles.Add($"{role} | {file.Path}");
    }

    private sealed record UniformsCensusResult(
        int Rows,
        Dictionary<string, (int Exists, int Missing)> Counts,
        List<string> MissingRows,
        SortedSet<string> MissingFiles);
}

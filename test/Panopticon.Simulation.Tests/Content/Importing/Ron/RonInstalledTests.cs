using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.Ron;
using Panopticon.Data;
using Panopticon.IO;
using Xunit;
using Xunit.Abstractions;

namespace Panopticon.Tests.Content.Importing.Ron;

/// <summary>
/// Installed Rise of Nations census (OP #1258): extension census over the whole install, the
/// full UNIT resolution census with classified outcomes, and exact XML binding checks for the
/// hoplite, horse archer, and medium tank proof units. Expected counts are the measured install
/// values; no .bh3/.bha/.tga payload is decoded and no XML or game asset is copied into the
/// source. Requires RON_PATH.
/// </summary>
[Trait("Category", "Interactive")]
[Collection("Ron install")]
public sealed class RonInstalledTests
{
    private const string HopliteKey = "HOPLITE-DEFAULT-AGE0";
    private const string HorseArcherKey = "HORSEARCHER-DEFAULT-AGE0";
    private const string MediumTankKey = "MEDIUMTANK-DEFAULT-AGE0";

    private const int ExpectedUnits = 1435;
    private const int ExpectedSkeletons = 14;
    private const int ExpectedImportedUnits = 1356;
    private const int ExpectedFailedUnits = 79;
    private const int ExpectedDiagnostics = 174;
    private const int ExpectedAnimationMissingDiagnostics = 160;
    private const int ExpectedAssetMissingDiagnostics = 14;
    private const int ExpectedSlots = 20505;
    private const int ExpectedResolvedClips = 20331;
    private const int ExpectedSkeletonReferences = 996;
    private const int ExpectedSpheres = 767;
    private const int ExpectedBoxes = 215;
    private const int ExpectedEvents = 16221;

    private const int ExpectedBh3Files = 1847;
    private const int ExpectedBhaFiles = 2062;
    private const int ExpectedTgaFiles = 2991;

    // One shared catalog for the class: the install tree is walked once for the probe verdict
    // and once for the asset index, not once per test.
    private static readonly RonUnitCatalog SharedCatalog = RonInstall.CreateCatalog();

    private readonly ITestOutputHelper _output;

    public RonInstalledTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [RonFact]
    public void EnvironmentLocator_ResolvesTheConfiguredRoot()
    {
        var root = RonInstall.GetRoot();

        var installations = new EnvironmentInstallationLocator()
            .FindInstallations(RonDefinition.Instance)
            .ToList();

        var installation = Assert.Single(installations);
        Assert.Same(RonDefinition.Instance, installation.Game);
        Assert.Equal(root, installation.Path);
    }

    [RonFact]
    public void ExtensionCensus_CountsEveryAssetCaseInsensitively()
    {
        var fileSystem = RonInstall.CreateFileSystem();

        var bh3 = CountFiles(fileSystem, "bh3");
        var bha = CountFiles(fileSystem, "bha");
        var tga = CountFiles(fileSystem, "tga");

        _output.WriteLine($"Extension census: .bh3 = {bh3}, .bha = {bha}, .tga = {tga}");

        Assert.Equal(ExpectedBh3Files, bh3);
        Assert.Equal(ExpectedBhaFiles, bha);
        Assert.Equal(ExpectedTgaFiles, tga);
    }

    [RonFact]
    public void UnitCensus_ResolvesEveryUnitWithClassifiedOutcomes()
    {
        var catalog = SharedCatalog;

        Assert.Equal(ExpectedUnits, catalog.UnitKeys.Count);
        Assert.Equal(ExpectedUnits, catalog.UnitKeys.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(ExpectedSkeletons, catalog.Skeletons.Count);

        var statusCounts = new Dictionary<ExternalImportStatus, int>();
        var reasonCounts = new Dictionary<string, int>();
        var failedUnitLines = new List<string>();
        var diagnostics = 0;
        var slots = 0;
        var resolvedClips = 0;
        var resolvedModels = 0;
        var resolvedTextures = 0;
        var skeletonReferences = 0;
        var spheres = 0;
        var boxes = 0;
        var events = 0;

        foreach (var unitKey in catalog.UnitKeys)
        {
            var result = catalog.ResolveUnit(unitKey);

            Assert.NotNull(result.Binding);
            var binding = result.Binding!;

            var status = SelectOutcomeStatus(result.Diagnostics.Entries);
            statusCounts[status] = statusCounts.GetValueOrDefault(status) + 1;

            foreach (var entry in result.Diagnostics.Entries)
            {
                Assert.False(string.IsNullOrEmpty(entry.Reason), $"Diagnostic without reason on UNIT '{unitKey}'.");
                Assert.False(string.IsNullOrEmpty(entry.Path), $"Diagnostic without path on UNIT '{unitKey}'.");
                Assert.Equal(unitKey, entry.UnitKey);
                Assert.NotNull(entry.Slot);
                Assert.Equal(ExternalImportStatus.Failed, entry.Status);

                reasonCounts[entry.Reason] = reasonCounts.GetValueOrDefault(entry.Reason) + 1;
                diagnostics++;
            }

            if (status == ExternalImportStatus.Failed)
            {
                var slotSummary = string.Join(
                    ", ",
                    result.Diagnostics.Entries.Select(entry => $"{entry.Reason} '{entry.Path}' slot {entry.Slot}"));
                failedUnitLines.Add($"{unitKey}: {slotSummary}");
            }

            slots += binding.Animations.Count;
            resolvedClips += binding.Animations.Count(animation => animation.ResolvedClipPath != null);
            resolvedModels += binding.ResolvedModelPath != null ? 1 : 0;
            resolvedTextures += binding.ResolvedTexturePath != null ? 1 : 0;
            skeletonReferences += binding.Skeleton != null ? 1 : 0;
            if (binding.BoundingVolumes != null)
            {
                spheres += binding.BoundingVolumes.Spheres.Count;
                boxes += binding.BoundingVolumes.Boxes.Count;
            }

            events += binding.Events.Count;
        }

        _output.WriteLine($"UNIT census: {ExpectedUnits} units, {diagnostics} failure diagnostics");
        _output.WriteLine(
            $"Statuses: Imported = {statusCounts.GetValueOrDefault(ExternalImportStatus.Imported)}, " +
            $"ImportedWithDiagnostics = {statusCounts.GetValueOrDefault(ExternalImportStatus.ImportedWithDiagnostics)}, " +
            $"Unsupported = {statusCounts.GetValueOrDefault(ExternalImportStatus.Unsupported)}, " +
            $"Failed = {statusCounts.GetValueOrDefault(ExternalImportStatus.Failed)}");
        _output.WriteLine("Diagnostics by reason:");
        foreach (var (reason, count) in reasonCounts.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            _output.WriteLine($"  {count,6}  {reason}");
        }

        _output.WriteLine($"Slots: {slots} ({resolvedClips} resolved clips)");
        _output.WriteLine($"Resolved models: {resolvedModels}, resolved textures: {resolvedTextures}");
        _output.WriteLine($"Skeleton references: {skeletonReferences} of {ExpectedSkeletons} definitions");
        _output.WriteLine($"Bounding volumes: {spheres} spheres, {boxes} boxes; events: {events}");
        _output.WriteLine("Failed units:");
        foreach (var line in failedUnitLines)
        {
            _output.WriteLine($"  {line}");
        }

        Assert.Equal(ExpectedImportedUnits, statusCounts.GetValueOrDefault(ExternalImportStatus.Imported));
        Assert.Equal(0, statusCounts.GetValueOrDefault(ExternalImportStatus.ImportedWithDiagnostics));
        Assert.Equal(0, statusCounts.GetValueOrDefault(ExternalImportStatus.Unsupported));
        Assert.Equal(ExpectedFailedUnits, statusCounts.GetValueOrDefault(ExternalImportStatus.Failed));
        Assert.Equal(ExpectedDiagnostics, diagnostics);
        Assert.Equal(ExpectedAnimationMissingDiagnostics, reasonCounts.GetValueOrDefault(RonUnitCatalog.AnimationMissingReason));
        Assert.Equal(ExpectedAssetMissingDiagnostics, reasonCounts.GetValueOrDefault(RonUnitCatalog.AssetMissingReason));
        Assert.Equal(
            0,
            reasonCounts
                .Where(pair => pair.Key is not RonUnitCatalog.AnimationMissingReason and not RonUnitCatalog.AssetMissingReason)
                .Sum(pair => pair.Value));
        Assert.Equal(ExpectedSlots, slots);
        Assert.Equal(ExpectedResolvedClips, resolvedClips);
        Assert.Equal(ExpectedUnits, resolvedModels);
        Assert.Equal(ExpectedUnits, resolvedTextures);
        Assert.Equal(ExpectedSkeletonReferences, skeletonReferences);
        Assert.Equal(ExpectedSpheres, spheres);
        Assert.Equal(ExpectedBoxes, boxes);
        Assert.Equal(ExpectedEvents, events);
    }

    [RonFact]
    public void HopliteBinding_BindsEverySlotWithoutDiagnostics()
    {
        var binding = ResolveProofUnit(HopliteKey);

        Assert.Equal("art/hoplite.bh3", binding.ModelPath);
        Assert.Equal("art/hoplite.bh3", binding.ResolvedModelPath);
        Assert.Equal("art/hoplite.tga", binding.TexturePath);
        Assert.Equal("art/hoplite.tga", binding.ResolvedTexturePath);
        Assert.Equal(1.15f, binding.Scale);

        Assert.NotNull(binding.Skeleton);
        Assert.Equal("Biped", binding.Skeleton!.Name);
        Assert.Equal("art/skeleton_biped.bh3", binding.Skeleton.ModelPath);
        Assert.Equal("art/skeleton_biped.tga", binding.Skeleton.TexturePath);

        var volumes = binding.BoundingVolumes;
        Assert.NotNull(volumes);
        var sphere = Assert.Single(volumes!.Spheres);
        Assert.Equal(0f, sphere.X);
        Assert.Equal(0f, sphere.Y);
        Assert.Equal(30f, sphere.Z);
        Assert.Equal(40f, sphere.Radius);
        Assert.Empty(volumes.Boxes);

        Assert.Equal(3, binding.Events.Count);
        Assert.Equal(16, binding.Animations.Count);

        foreach (var (slot, normalizedPath, actualPath) in HopliteSlots)
        {
            AssertSlot(binding, slot, normalizedPath, actualPath);
        }
    }

    [RonFact]
    public void HorseArcherBinding_BindsTheMountedMappingWithoutDiagnostics()
    {
        var binding = ResolveProofUnit(HorseArcherKey);

        Assert.Equal("art/horsearcher.bh3", binding.ModelPath);
        Assert.Equal("art/horsearcher.BH3", binding.ResolvedModelPath);
        Assert.Equal("art/horsearcher.tga", binding.TexturePath);
        Assert.Equal("art/horsearcher.tga", binding.ResolvedTexturePath);
        Assert.Equal(1.0f, binding.Scale);

        Assert.NotNull(binding.Skeleton);
        Assert.Equal("Knight", binding.Skeleton!.Name);
        Assert.Equal("art/skeleton_horse.bh3", binding.Skeleton.ModelPath);
        Assert.Equal("art/skeleton_horse.tga", binding.Skeleton.TexturePath);

        var volumes = binding.BoundingVolumes;
        Assert.NotNull(volumes);
        var sphere = Assert.Single(volumes!.Spheres);
        Assert.Equal(0f, sphere.X);
        Assert.Equal(0f, sphere.Y);
        Assert.Equal(40f, sphere.Z);
        Assert.Equal(60f, sphere.Radius);
        Assert.Empty(volumes.Boxes);

        Assert.Equal(12, binding.Events.Count);
        Assert.Equal(17, binding.Animations.Count);

        foreach (var (slot, normalizedPath, actualPath) in HorseArcherSlots)
        {
            AssertSlot(binding, slot, normalizedPath, actualPath);
        }

        // The XML's mounted mapping: SLOG resolves to the walk clip, WALK and JOG both resolve
        // to the run clip.
        AssertSlot(binding, "CHAR_SLOG", "art/horsearcher_walk.bha", "art/horsearcher_walk.BHa");
        AssertSlot(binding, "CHAR_WALK", "art/horsearcher_run.bha", "art/horsearcher_run.BHa");
        AssertSlot(binding, "CHAR_JOG", "art/horsearcher_run.bha", "art/horsearcher_run.BHa");
    }

    [RonFact]
    public void MediumTankBinding_PreservesXmlWithoutSkeletonOrDiagnostics()
    {
        var binding = ResolveProofUnit(MediumTankKey);

        Assert.Equal("art/Euro_Mtank.bh3", binding.ModelPath);
        Assert.Equal("art/Euro_MTank.BH3", binding.ResolvedModelPath);
        Assert.Equal("art/Euro_Mtank.tga", binding.TexturePath);
        Assert.Equal("art/Euro_MTank.tga", binding.ResolvedTexturePath);
        Assert.Equal(0.9f, binding.Scale);
        Assert.Null(binding.Skeleton);

        var volumes = binding.BoundingVolumes;
        Assert.NotNull(volumes);
        Assert.Empty(volumes!.Spheres);
        var box = Assert.Single(volumes.Boxes);
        Assert.Equal(0f, box.X);
        Assert.Equal(0f, box.Y);
        Assert.Equal(20f, box.Z);
        Assert.Equal(80f, box.XWidth);
        Assert.Equal(175f, box.YWidth);
        Assert.Equal(75f, box.ZWidth);

        Assert.Equal(16, binding.Animations.Count);

        foreach (var (slot, normalizedPath, actualPath) in MediumTankSlots)
        {
            AssertSlot(binding, slot, normalizedPath, actualPath);
        }
    }

    // Every UNIT CHAR slot of the three proof units with its normalized XML path and the actual
    // install path it resolves to (disk casing), measured directly against the install.
    private static readonly (string Slot, string NormalizedPath, string ActualPath)[] HopliteSlots =
    [
        ("CHAR_DEFAULT", "art/hoplite_default.bha", "art/hoplite_default.bha"),
        ("CHAR_IDLE1", "art/hoplite_idle1.bha", "art/hoplite_idle1.bha"),
        ("CHAR_IDLE2", "art/hoplite_idle2.bha", "art/hoplite_idle2.bha"),
        ("CHAR_IDLE3", "art/hoplite_idle3.bha", "art/hoplite_idle3.bha"),
        ("CHAR_SLOG", "art/hoplite_walk.bha", "art/hoplite_walk.bha"),
        ("CHAR_WALK", "art/hoplite_walk.bha", "art/hoplite_walk.bha"),
        ("CHAR_JOG", "art/phalanx_jog.bha", "art/phalanx_jog.bha"),
        ("CHAR_ATTACK1", "art/hoplite_attack1.bha", "art/hoplite_attack1.bha"),
        ("CHAR_ATTACK2", "art/hoplite_attack2.bha", "art/hoplite_attack2.bha"),
        ("CHAR_ATTACK3", "art/hoplite_attack3.bha", "art/hoplite_attack3.bha"),
        ("CHAR_DEATH_STAB1", "art/man_stabbed1.bha", "art/man_stabbed1.bha"),
        ("CHAR_DEATH_STAB2", "art/slinger_death3.bha", "art/slinger_death3.bha"),
        ("CHAR_DEATH_SHOT1", "art/man_shot1.bha", "art/man_shot1.bha"),
        ("CHAR_DEATH_SHOT2", "art/pikeman_shot2.bha", "art/pikeman_shot2.BHa"),
        ("CHAR_DEATH_SPLODED1", "art/man_sploded1.bha", "art/man_sploded1.bha"),
        ("CHAR_DEATH_SPLODED2", "art/man_sploded2.bha", "art/man_sploded2.bha"),
    ];

    private static readonly (string Slot, string NormalizedPath, string ActualPath)[] HorseArcherSlots =
    [
        ("CHAR_DEFAULT", "art/horsearcher_default.bha", "art/horsearcher_default.BHa"),
        ("CHAR_IDLE1", "art/horsearcher_idle1.bha", "art/horsearcher_idle1.BHa"),
        ("CHAR_IDLE2", "art/horsearcher_idle2.bha", "art/horsearcher_idle2.BHa"),
        ("CHAR_IDLE3", "art/horsearcher_idle3.bha", "art/horsearcher_idle3.BHa"),
        ("CHAR_SLOG", "art/horsearcher_walk.bha", "art/horsearcher_walk.BHa"),
        ("CHAR_WALK", "art/horsearcher_run.bha", "art/horsearcher_run.BHa"),
        ("CHAR_JOG", "art/horsearcher_run.bha", "art/horsearcher_run.BHa"),
        ("CHAR_ATTACKWALK", "art/horsearcher_attackrun.bha", "art/horsearcher_attackrun.BHa"),
        ("CHAR_ATTACK1", "art/horsearcher_attack1.bha", "art/horsearcher_attack1.BHa"),
        ("CHAR_ATTACK2", "art/horsearcher_attack2.bha", "art/horsearcher_attack2.BHa"),
        ("CHAR_ATTACK3", "art/horsearcher_attack3.bha", "art/horsearcher_attack3.BHa"),
        ("CHAR_DEATH_STAB1", "art/horsearcher_death1.bha", "art/horsearcher_death1.BHa"),
        ("CHAR_DEATH_STAB2", "art/horsearcher_death2.bha", "art/horsearcher_death2.BHa"),
        ("CHAR_DEATH_SHOT1", "art/horsearcher_death3.bha", "art/horsearcher_death3.BHa"),
        ("CHAR_DEATH_SHOT2", "art/horsearcher_death4.bha", "art/horsearcher_death4.BHa"),
        ("CHAR_DEATH_SPLODED1", "art/horsearcher_death5.bha", "art/horsearcher_death5.BHa"),
        ("CHAR_DEATH_SPLODED2", "art/horsearcher_death6.bha", "art/horsearcher_death6.BHa"),
    ];

    private static readonly (string Slot, string NormalizedPath, string ActualPath)[] MediumTankSlots =
    [
        ("CHAR_DEFAULT", "art/mediumtank_default.bha", "art/mediumtank_default.bha"),
        ("CHAR_IDLE1", "art/mediumtank_default.bha", "art/mediumtank_default.bha"),
        ("CHAR_IDLE2", "art/mediumtank_default.bha", "art/mediumtank_default.bha"),
        ("CHAR_IDLE3", "art/mediumtank_idle1.bha", "art/mediumtank_Idle1.BHa"),
        ("CHAR_SLOG", "art/mediumtank_default.bha", "art/mediumtank_default.bha"),
        ("CHAR_WALK", "art/mediumtank_default.bha", "art/mediumtank_default.bha"),
        ("CHAR_JOG", "art/mediumtank_default.bha", "art/mediumtank_default.bha"),
        ("CHAR_ATTACK1", "art/mediumtank_attack1.bha", "art/mediumtank_attack1.bha"),
        ("CHAR_ATTACK2", "art/mediumtank_attack2.bha", "art/mediumtank_attack2.BHa"),
        ("CHAR_ATTACK3", "art/mediumtank_attack3.bha", "art/mediumtank_attack3.BHa"),
        ("CHAR_DEATH_STAB1", "art/mediumtank_death1.bha", "art/mediumtank_death1.bha"),
        ("CHAR_DEATH_STAB2", "art/mediumtank_death2.bha", "art/mediumtank_death2.BHa"),
        ("CHAR_DEATH_SHOT1", "art/mediumtank_death3.bha", "art/mediumtank_death3.bha"),
        ("CHAR_DEATH_SHOT2", "art/mediumtank_death4.bha", "art/mediumtank_death4.bha"),
        ("CHAR_DEATH_SPLODED1", "art/mediumtank_death5.bha", "art/mediumtank_death5.BHa"),
        ("CHAR_DEATH_SPLODED2", "art/mediumtank_death6.bha", "art/mediumtank_death6.BHa"),
    ];

    private static RonUnitBinding ResolveProofUnit(string unitKey)
    {
        var result = SharedCatalog.ResolveUnit(unitKey);

        Assert.Empty(result.Diagnostics.Entries);
        Assert.NotNull(result.Binding);
        return result.Binding!;
    }

    private static void AssertSlot(RonUnitBinding binding, string slot, string normalizedPath, string actualPath)
    {
        var animation = Assert.Single(binding.Animations, candidate => candidate.Slot == slot);
        Assert.Equal(normalizedPath, animation.ClipPath);
        Assert.Equal(actualPath, animation.ResolvedClipPath);
    }

    private static ExternalImportStatus SelectOutcomeStatus(IReadOnlyList<ExternalImportDiagnostic> entries)
    {
        if (entries.Any(entry => entry.Status == ExternalImportStatus.Failed))
        {
            return ExternalImportStatus.Failed;
        }

        if (entries.Any(entry => entry.Status == ExternalImportStatus.Unsupported))
        {
            return ExternalImportStatus.Unsupported;
        }

        if (entries.Any(entry => entry.Status == ExternalImportStatus.ImportedWithDiagnostics))
        {
            return ExternalImportStatus.ImportedWithDiagnostics;
        }

        return ExternalImportStatus.Imported;
    }

    private static int CountFiles(FileSystem fileSystem, string extension)
    {
        return fileSystem
            .GetFilesInDirectory(string.Empty, "*." + extension, SearchOption.AllDirectories)
            .Count();
    }
}

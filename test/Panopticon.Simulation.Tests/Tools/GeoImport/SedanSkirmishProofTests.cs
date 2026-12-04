using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Panopticon.Content;
using Panopticon.Geospatial;
using Panopticon.Geospatial.Preview;
using Panopticon.Mods.BuiltIn;
using Panopticon.Tests;
using Panopticon.Tests.Benchmarks;
using Panopticon.Tests.Data;
using Xunit;
using Xunit.Abstractions;

namespace Panopticon.Tests.Tools.GeoImport;

/// <summary>Skirmish proof of the pinned Sedan area. The synthetic fact runs the configured import, the ordinary reopen, and the installed play on the Card24 fixture with no operator data. The pinned-root fact runs host-local on the operator root and skips when it is not mounted. Both write their receipt before asserting on the result.</summary>
[Collection("SerialGameTests")]
public sealed class SedanSkirmishProofTests(ITestOutputHelper output)
{
    private const string SyntheticScope = "Sedan skirmish proof: synthetic Card24 dry run (no operator data)";
    private const string OperatorScope = "Sedan skirmish proof: pinned Sedan area (host-local operator root)";
    private const string ReceiptDirVariable = "PANOPTICON_SEDAN_SKIRMISH_PROOF_RECEIPT_DIR";
    private const string CommitVariable = "PANOPTICON_GEO_PROOF_COMMIT";
    private const string KeepScratchVariable = "PANOPTICON_SEDAN_SKIRMISH_KEEP_SCRATCH";
    private const string SyntheticReceiptFileName = "sedan-skirmish-proof-synthetic-receipt.json";
    private const string CapturesDirectoryName = "captures";
    private const int ExpectedImageryControls = 2;
    private const string MapName = "sedanskirmishproof";

    [GameFact(SageGame.CncGenerals)]
    public void SedanSkirmishProof_SyntheticCard24_ImportsSavesReopensAndPlays()
    {
        using var project = B4bImportTestProject.Create();
        var inputs = new SedanSkirmishProofInputs
        {
            Scope = SyntheticScope,
            ManifestPath = WriteManifestWithoutAuthoredStarts(project.ManifestPath),
            TextureMap = project.TextureMap,
            MapName = "sedanskirmishsynth",
            Slots =
            [
                new SedanSkirmishSlotInput(1, "FactionAmerica", 100d, 100d, IsHuman: true),
                new SedanSkirmishSlotInput(2, "FactionGLA", 300d, 300d, IsHuman: false),
            ],
            MoveOrder = new SedanSkirmishMoveOrder(1, 220d, 100d),
        };
        var scratch = Path.Combine(Path.GetTempPath(), "opencode", "sedan-skirmish-proof-synthetic", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scratch);

        try
        {
            RunAndAssert(inputs, scratch, Array.Empty<SedanPackageProofPinCheck>(), null, null, null, null, SyntheticReceiptFileName);
        }
        finally
        {
            if (Directory.Exists(scratch))
            {
                Directory.Delete(scratch, recursive: true);
            }
        }
    }

    [SedanSkirmishOperatorFact]
    [Trait("Category", "Interactive")]
    public void SedanSkirmishProof_PinnedSedanRoot_ImportsSavesReopensAndPlays()
    {
        var root = Environment.GetEnvironmentVariable(SedanProofRootFactAttribute.ProofRootVariable)!;
        var before = InventoryOperatorRoot(root);
        using var loadout = SedanProofArtifacts.Load(root, SedanPackageProofPins.ExpectedFreeze);
        var pins = SedanPackageProofPins.Verify(root);
        Assert.True(SedanPackageProofPins.AllMatched(pins), "A pinned operator source does not match: " + string.Join("; ", pins.Where(pin => pin.Status != SedanPackageProofPinStatus.Matched)));

        var catalog = new NamedTerrainTextureCatalog(TerrainTextureCatalog.LoadNames(InstalledFilesTestData.GetInstallation(SageGame.CncGenerals)));
        var textureMap = PreviewTextureMap.FromJson(File.ReadAllText(loadout.PreviewTexturesPath, Encoding.UTF8), catalog, new GeoDiagnosticBag());
        Assert.NotNull(textureMap);
        Assert.Equal(5, loadout.PrimarySites.Count);
        var sites = loadout.PrimarySites.Select(site => new SedanSkirmishSiteInput(site.Id, site.TruthZ, site.GameX, site.GameY)).ToArray();
        var controls = new List<SedanSkirmishImageryInput>();

        foreach (var point in loadout.PreparedManifest.RootElement.GetProperty("controlPoints").EnumerateArray())
        {
            if (!point.TryGetProperty("imageryRgb", out var rgb))
            {
                continue;
            }

            var channels = rgb.EnumerateArray().Select(value => value.GetInt32()).ToArray();
            controls.Add(new SedanSkirmishImageryInput(
                point.GetProperty("name").GetString()!,
                point.GetProperty("longitude").GetDouble(),
                point.GetProperty("latitude").GetDouble(),
                channels[0],
                channels[1],
                channels[2],
                point.GetProperty("imageryToleranceBytes").GetInt32()));
        }

        Assert.Equal(ExpectedImageryControls, controls.Count);
        var inputs = new SedanSkirmishProofInputs
        {
            Scope = OperatorScope,
            ManifestPath = loadout.PreparedManifestPath,
            TextureMap = textureMap!,
            MapName = MapName,
            Slots =
            [
                new SedanSkirmishSlotInput(1, "FactionAmerica", 1200d, 1200d, IsHuman: true),
                new SedanSkirmishSlotInput(2, "FactionGLA", 3000d, 2800d, IsHuman: false),
            ],
            MoveOrder = new SedanSkirmishMoveOrder(1, 1320d, 1200d),
            Sites = sites,
            ImageryControls = controls,
        };
        var scratch = Path.Combine(Path.GetTempPath(), "opencode", "sedan-skirmish-proof", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scratch);
        var unchanged = false;

        try
        {
            unchanged = RunAndAssert(inputs, scratch, pins, root, before.Count, null, before, null);
            unchanged &= SameInventory(before, InventoryOperatorRoot(root));
            Assert.True(unchanged, "The operator root changed during the run.");
        }
        finally
        {
            if (Environment.GetEnvironmentVariable(KeepScratchVariable) != "1" && Directory.Exists(scratch))
            {
                Directory.Delete(scratch, recursive: true);
            }
        }
    }

    private bool RunAndAssert(
        SedanSkirmishProofInputs inputs,
        string scratch,
        IReadOnlyList<SedanPackageProofPinCheck> pins,
        string? proofRoot,
        int? rootFileCount,
        bool? rootUnchanged,
        IReadOnlyDictionary<string, string>? rootInventoryBefore,
        string? syntheticReceiptName)
    {
        var receiptDirectory = Environment.GetEnvironmentVariable(ReceiptDirVariable);
        var captureDirectory = string.IsNullOrWhiteSpace(receiptDirectory)
            ? Path.Combine(scratch, CapturesDirectoryName)
            : Path.Combine(receiptDirectory, CapturesDirectoryName);
        var timer = Stopwatch.StartNew();
        SedanSkirmishPackageProofResult package;
        try
        {
            package = SedanSkirmishProofFlow.Run(inputs, scratch);
        }
        catch (Exception exception)
        {
            var failedReceipt = BuildFlowFailureReceipt(inputs, pins, proofRoot, rootFileCount, CompareRoot(proofRoot, rootInventoryBefore), exception);
            var failedPath = WriteReceipt(failedReceipt, scratch, receiptDirectory, syntheticReceiptName);
            output.WriteLine($"receipt: {failedPath}");
            output.WriteLine($"captures: {captureDirectory}");
            output.WriteLine($"flow threw: {exception}");
            throw;
        }

        output.WriteLine($"flow: {timer.Elapsed}");
        timer.Restart();
        SedanSkirmishPlayResult? play = null;
        var notes = new List<string>();

        try
        {
            play = SedanSkirmishPlayRuntime.Play(inputs, package.PackageDirectory, package.TerrainAt, captureDirectory, Path.Combine(scratch, "user"));
            output.WriteLine($"play: {timer.Elapsed}");
        }
        catch (Exception exception)
        {
            notes.Add($"installed play failed: {exception.GetType().Name}: {exception.Message}");
            var failedReceipt = BuildReceipt(inputs, package, null, pins, proofRoot, rootFileCount, CompareRoot(proofRoot, rootInventoryBefore), notes);
            var path = WriteReceipt(failedReceipt, scratch, receiptDirectory, syntheticReceiptName);
            output.WriteLine($"receipt: {path}");
            output.WriteLine($"captures: {captureDirectory}");
            output.WriteLine($"play threw: {exception}");
            throw;
        }

        var finalRootUnchanged = CompareRoot(proofRoot, rootInventoryBefore);
        var receipt = BuildReceipt(inputs, package, play, pins, proofRoot, rootFileCount, finalRootUnchanged, notes);
        var receiptPath = WriteReceipt(receipt, scratch, receiptDirectory, syntheticReceiptName);
        output.WriteLine($"receipt: {receiptPath}");
        output.WriteLine($"captures: {captureDirectory}");

        foreach (var failure in package.FailedChecks)
        {
            output.WriteLine($"failed check: {failure}");
        }

        foreach (var failure in play.FailedChecks)
        {
            output.WriteLine($"failed play check: {failure}");
        }

        Assert.True(package.AllPassed, "Failed checks: " + string.Join("; ", package.FailedChecks));
        Assert.True(play.AllPassed, "Failed play checks: " + string.Join("; ", play.FailedChecks));
        Assert.Contains(play.ScenePlayers, player => player.Side == "FactionAmerica" && player.IsHuman);
        Assert.Contains(play.ScenePlayers, player => player.Side == "FactionGLA" && !player.IsHuman);
        Assert.Equal(inputs.LogicFrames, play.LogicFramesAdvanced);
        Assert.All(play.Samples, sample => Assert.True(sample.Passable, $"The ordered unit stood on impassable ground at frame {sample.LogicFrame}."));
        Assert.Equal(inputs.LogicFrames / inputs.CaptureStride, play.CaptureFrames.Count);

        if (inputs.Scope == OperatorScope)
        {
            Assert.All(package.BudgetA, budget => Assert.True(budget.Passed));
            Assert.Equal(ExpectedImageryControls, package.Imagery.Count);
            Assert.All(package.Imagery, sample => Assert.True(sample.Passed));
        }

        return finalRootUnchanged ?? true;
    }

    private static bool? CompareRoot(string? proofRoot, IReadOnlyDictionary<string, string>? rootInventoryBefore)
    {
        return proofRoot is null || rootInventoryBefore is null ? null : SameInventory(rootInventoryBefore, InventoryOperatorRoot(proofRoot));
    }

    private static SedanSkirmishProofReceipt BuildReceipt(
        SedanSkirmishProofInputs inputs,
        SedanSkirmishPackageProofResult package,
        SedanSkirmishPlayResult? play,
        IReadOnlyList<SedanPackageProofPinCheck> pins,
        string? proofRoot,
        int? rootFileCount,
        bool? rootUnchanged,
        IReadOnlyList<string> notes)
    {
        return new SedanSkirmishProofReceipt
        {
            Scope = inputs.Scope,
            TimestampLocal = DateTimeOffset.Now.ToString("O", CultureInfo.InvariantCulture),
            Commit = Environment.GetEnvironmentVariable(CommitVariable),
            Availability = new SedanSkirmishProofReceipt.ProofAvailability(proofRoot is null ? null : true, true, proofRoot is null ? notes.Append("synthetic run: no operator root").ToArray() : notes),
            Inputs = new SedanSkirmishProofReceipt.ProofInputs(
                inputs.Slots.Select(slot => new SedanSkirmishProofReceipt.ProofSlot(slot.Slot, slot.FactionTemplateName, slot.IsHuman, slot.GameX, slot.GameY)).ToArray(),
                new SedanSkirmishProofReceipt.ProofMoveOrder(inputs.MoveOrder.Slot, inputs.MoveOrder.TargetGameX, inputs.MoveOrder.TargetGameY),
                inputs.LogicFrames,
                inputs.CaptureStride),
            Pins = pins,
            FrozenSelectionDigest = SedanPackageProofPins.FrozenSelectionDigest,
            ProofRoot = proofRoot,
            OperatorRootFileCount = rootFileCount,
            OperatorRootUnchanged = rootUnchanged,
            Sites = inputs.Sites.Select(site =>
            {
                var budget = package.BudgetA.FirstOrDefault(item => item.SiteId == site.Id);
                var sample = package.Samples.FirstOrDefault(item => item.SiteId == site.Id);
                return new SedanSkirmishProofReceipt.ProofSite(site.Id, site.TruthMeters, site.GameX, site.GameY, budget?.ResidualMeters, budget?.Passed, sample);
            }).ToArray(),
            Imagery = package.ImageryPlacements.Select(placement =>
            {
                var sample = package.Imagery.FirstOrDefault(item => item.Name == placement.Name);
                return new SedanSkirmishProofReceipt.ProofImagery(placement.Name, placement.GameX, placement.GameY, sample);
            }).ToArray(),
            ImportReportChecks = package.ImportReportChecks,
            Package = new SedanSkirmishProofReceipt.ProofPackage(
                new SedanSkirmishProofReceipt.ProofMemberCounts(package.MemberCounts.Materials, package.MemberCounts.Masks, package.MemberCounts.Imagery, package.MemberCounts.ChunkCount),
                package.RetentionEngaged,
                package.Players.Select(player => new SedanSkirmishProofReceipt.ProofPlayer(player.Name, player.Faction)).ToArray(),
                package.StartWaypoints.Select(point => new SedanSkirmishProofReceipt.ProofStartWaypoint(point.Name, point.X, point.Y, point.Matches, point.Carrier)).ToArray()),
            Terrain = new SedanSkirmishProofReceipt.ProofTerrain(
                new SedanSkirmishProofReceipt.ProofTransform(package.Transform.MetersPerGameUnit, package.Transform.VerticalOriginMeters, package.Transform.VerticalExaggeration, package.Transform.OriginEastingMeters, package.Transform.OriginNorthingMeters),
                package.Terrain.Starts.Select(MapTerrain).ToArray(),
                package.Terrain.MoveSlot,
                MapTerrain(package.Terrain.MoveTarget),
                package.Terrain.MoveLine.Select(MapTerrainPoint).ToArray(),
                package.Terrain.MoveLineAllPassable),
            Play = play is null ? null : MapPlay(play),
            Capture = new SedanSkirmishProofReceipt.ProofCapture(
                Environment.GetEnvironmentVariable(ReceiptDirVariable) is { Length: > 0 } directory ? Path.Combine(directory, CapturesDirectoryName) : string.Empty,
                play?.CaptureFrames ?? Array.Empty<string>(),
                play?.OverviewFrame ?? string.Empty,
                play?.Luminance is { } luminance ? MapLuminance(luminance) : null,
                play?.FinalOverviewFrame,
                play?.HighOverviewFrame,
                play?.FinalOverviewLuminance is { } finalLuminance ? MapLuminance(finalLuminance) : null,
                play?.HighOverviewLuminance is { } highLuminance ? MapLuminance(highLuminance) : null),
            NotEvaluated =
            [
                "Budget B (standalone payload against the frozen truth): carried from the G2 proof (PR #398) on the same import pipeline; not re-evaluated here.",
                "Horizontal accuracy: no claim.",
                "SidesList byte stability across resave: tracked by WP1055; this flow saves once and reopens ordinarily.",
                "AI opponents acting: AI is disabled for every player; there is no attack or weapon scenario.",
                "Real-area timing and scale (group 4).",
                "KML-authored Player_N_Start waypoints together with declared skirmish slots: refused at save in the WorldBuilder path (retained-waypoints-conflict); not evaluated.",
            ],
            Limitations =
            [
                "Move path feasibility reads the saved passability layer on the straight line every 10 game units; the engine pathfinder may route differently.",
                "Captures are taken at camera heights 300 (tactical), 560 (overview), and 2000 (high overview); none uses the 900-1500 terrain-void band (docs/screenshots.md).",
                "The captures show the terrain drawn with Generals terrain tiles; the imagery layer is verified numerically at the controls and is not claimed to be drawn on screen.",
                "One ordered unit of the slot 1 faction is tracked; the other starting units are only counted.",
            ],
            FailedChecks = package.FailedChecks.Concat(play is null ? Array.Empty<string>() : play.FailedChecks).ToArray(),
            AllPassed = package.AllPassed && play is not null && play.AllPassed,
        };
    }

    private static SedanSkirmishProofReceipt BuildFlowFailureReceipt(
        SedanSkirmishProofInputs inputs,
        IReadOnlyList<SedanPackageProofPinCheck> pins,
        string? proofRoot,
        int? rootFileCount,
        bool? rootUnchanged,
        Exception exception)
    {
        return new SedanSkirmishProofReceipt
        {
            Scope = inputs.Scope,
            TimestampLocal = DateTimeOffset.Now.ToString("O", CultureInfo.InvariantCulture),
            Commit = Environment.GetEnvironmentVariable(CommitVariable),
            Availability = new SedanSkirmishProofReceipt.ProofAvailability(proofRoot is null ? null : true, true, proofRoot is null
                ? ["the package flow threw before any check was recorded; see failedChecks", "synthetic run: no operator root"]
                : ["the package flow threw before any check was recorded; see failedChecks"]),
            Inputs = new SedanSkirmishProofReceipt.ProofInputs(
                inputs.Slots.Select(slot => new SedanSkirmishProofReceipt.ProofSlot(slot.Slot, slot.FactionTemplateName, slot.IsHuman, slot.GameX, slot.GameY)).ToArray(),
                new SedanSkirmishProofReceipt.ProofMoveOrder(inputs.MoveOrder.Slot, inputs.MoveOrder.TargetGameX, inputs.MoveOrder.TargetGameY),
                inputs.LogicFrames,
                inputs.CaptureStride),
            Pins = pins,
            FrozenSelectionDigest = SedanPackageProofPins.FrozenSelectionDigest,
            ProofRoot = proofRoot,
            OperatorRootFileCount = rootFileCount,
            OperatorRootUnchanged = rootUnchanged,
            Sites = Array.Empty<SedanSkirmishProofReceipt.ProofSite>(),
            Imagery = Array.Empty<SedanSkirmishProofReceipt.ProofImagery>(),
            ImportReportChecks = Array.Empty<SedanPackageProofReceipt.ProofCheck>(),
            Package = null,
            Terrain = null,
            Play = null,
            Capture = null,
            NotEvaluated =
            [
                "Budget B (standalone payload against the frozen truth): carried from the G2 proof (PR #398) on the same import pipeline; not re-evaluated here.",
                "Horizontal accuracy: no claim.",
                "SidesList byte stability across resave: tracked by WP1055; this flow saves once and reopens ordinarily.",
                "AI opponents acting: AI is disabled for every player; there is no attack or weapon scenario.",
                "Real-area timing and scale (group 4).",
                "KML-authored Player_N_Start waypoints together with declared skirmish slots: refused at save in the WorldBuilder path (retained-waypoints-conflict); not evaluated.",
            ],
            Limitations = Array.Empty<string>(),
            FailedChecks = [$"package flow threw: {exception.GetType().Name}: {exception.Message}"],
            AllPassed = false,
        };
    }

    private static string WriteManifestWithoutAuthoredStarts(string manifestPath)
    {
        var manifest = JsonObject.Parse(File.ReadAllText(manifestPath))!;
        var featureMappings = (JsonArray)manifest["featureMappings"]!;

        for (var index = featureMappings.Count - 1; index >= 0; index--)
        {
            var mapping = (JsonObject)featureMappings[index]!;
            if (mapping["target"]?.GetValue<string>() == "waypoint"
                && mapping["value"]?.GetValue<string>() is "Player_1_Start" or "Player_2_Start")
            {
                featureMappings.RemoveAt(index);
            }
        }

        Assert.Equal(4, featureMappings.Count);
        var path = Path.Combine(Path.GetDirectoryName(manifestPath)!, "manifest-skirmish-slots.json");
        File.WriteAllText(path, manifest.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
        return path;
    }

    private static SedanSkirmishProofReceipt.ProofStartTerrain MapTerrain(SedanSkirmishStartTerrain terrain)
    {
        return new SedanSkirmishProofReceipt.ProofStartTerrain(terrain.Name, MapTerrainPoint(terrain.Point), terrain.Block5x5Passable);
    }

    private static SedanSkirmishProofReceipt.ProofTerrainPoint MapTerrainPoint(SedanSkirmishTerrainPoint point)
    {
        return new SedanSkirmishProofReceipt.ProofTerrainPoint(point.Name, point.GameX, point.GameY, point.CellX, point.CellY, point.Passable, point.RestoredMeters);
    }

    private static SedanSkirmishProofReceipt.ProofPlay MapPlay(SedanSkirmishPlayResult play)
    {
        return new SedanSkirmishProofReceipt.ProofPlay(
            play.ScenePlayers.Select(player => new SedanSkirmishProofReceipt.ProofScenePlayer(player.Index, player.Side, player.IsHuman, player.AiPlayerAttached)).ToArray(),
            play.StartWaypoints.Select(point => new SedanSkirmishProofReceipt.ProofPlayStart(point.Slot, point.X, point.Y, point.Matches)).ToArray(),
            play.StartBuildings.Select(building => new SedanSkirmishProofReceipt.ProofStartBuilding(building.Faction, building.DistanceToStart)).ToArray(),
            play.Unit is { } unit ? new SedanSkirmishProofReceipt.ProofUnit(unit.TypeName, unit.OwnerSide, unit.StartX, unit.StartY, unit.DestroyedAtStart, unit.EndX, unit.EndY, unit.DestroyedAtEnd) : null,
            new SedanSkirmishProofReceipt.ProofMoveOrder(play.MoveOrder.Slot, play.MoveOrder.TargetGameX, play.MoveOrder.TargetGameY),
            play.Samples.Select(sample => new SedanSkirmishProofReceipt.ProofPlaySample(sample.LogicFrame, sample.X, sample.Y, sample.Passable, sample.RestoredMeters, sample.IsDestroyed)).ToArray(),
            play.Displacement,
            play.InitialDistanceToTarget,
            play.FinalDistanceToTarget,
            play.StartLogicFrame,
            play.LogicFramesAdvanced,
            play.ObjectCounts.Select(count => new SedanSkirmishProofReceipt.ProofObjectCount(count.Slot, count.Faction, count.Start, count.End)).ToArray());
    }

    private static string WriteReceipt(SedanSkirmishProofReceipt receipt, string scratch, string? receiptDirectory, string? syntheticName)
    {
        var path = SedanSkirmishProofReceipt.WriteTo(receipt, scratch);
        if (syntheticName is not null)
        {
            path = Path.Combine(scratch, syntheticName);
            File.WriteAllText(path, SedanSkirmishProofReceipt.Serialize(receipt) + "\n", new UTF8Encoding(false));
        }

        if (!string.IsNullOrWhiteSpace(receiptDirectory))
        {
            var receiptFileName = syntheticName ?? SedanSkirmishProofReceipt.FileName;
            var copy = Path.Combine(receiptDirectory, receiptFileName);
            Directory.CreateDirectory(receiptDirectory);
            File.WriteAllText(copy, SedanSkirmishProofReceipt.Serialize(receipt) + "\n", new UTF8Encoding(false));
        }

        return path;
    }

    private static SedanSkirmishProofReceipt.ProofLuminance MapLuminance(SedanSkirmishLuminance luminance)
    {
        return new SedanSkirmishProofReceipt.ProofLuminance(luminance.BrightFraction, luminance.Minimum, luminance.Maximum, luminance.Mean, luminance.Distinct, luminance.StandardDeviation);
    }

    private static IReadOnlyDictionary<string, string> InventoryOperatorRoot(string root)
    {
        var inventory = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
            var hashed = !relative.Contains('/') || relative.StartsWith("prepared/", StringComparison.Ordinal) || relative.StartsWith("freeze/", StringComparison.Ordinal);
            if (hashed)
            {
                inventory[relative] = SedanProofHashing.Sha256FileHex(file);
                continue;
            }

            var info = new FileInfo(file);
            inventory[relative] = info.Length.ToString(CultureInfo.InvariantCulture) + "|" + info.LastWriteTimeUtc.Ticks.ToString(CultureInfo.InvariantCulture);
        }

        return inventory;
    }

    private static bool SameInventory(IReadOnlyDictionary<string, string> before, IReadOnlyDictionary<string, string> after)
    {
        return before.Count == after.Count && before.All(pair => after.TryGetValue(pair.Key, out var value) && string.Equals(value, pair.Value, StringComparison.Ordinal));
    }

    private sealed class NamedTerrainTextureCatalog(IReadOnlyCollection<string> names) : ITerrainTextureCatalog
    {
        public IReadOnlyCollection<string> TerrainTextureNames { get; } = names;
    }
}

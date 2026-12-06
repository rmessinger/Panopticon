#nullable enable

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using Panopticon.Content.Importing.MapSources.Package;
using Panopticon.Geospatial.Features;
using Panopticon.Geospatial.Interchange;
using Panopticon.Geospatial.Payload.Models;
using Panopticon.Graphics;
using Panopticon.Mathematics;
using Panopticon.Tests.Data;
using Panopticon.Tools.GeoImport;
using Panopticon.Tools.WorldBuilder.Core;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Xunit;

namespace Panopticon.Tests.Tools.GeoImport;

internal static class SedanWaterProofFlow
{
    private static readonly string[] WaterDeltaMembers = ["manifest.json", "retained/PolygonTriggers.bin"];

    private static readonly string[] Reaches = ["south", "weir", "central", "lower", "north"];

    private static readonly double[] LevelsMeters = [150.99, 150.40, 150.27, 149.70, 149.63];

    private static readonly int[] NativeLevels = [5, 3, 3, 1, 1];

    private static readonly int[] ReachCounts = [1, 2, 2, 2, 2];

    public static void Run()
    {
        var root = SedanWaterProofFactAttribute.ProofRoot;
        var run = Path.Combine(root, "run");
        Assert.False(Directory.Exists(run), $"Refusing to overwrite evidence: {run}");
        Assert.Equal("53d167952c263e7bc809257f28a3378ad83dd5f4a44537ce6e245ed275e34970",
            Sha256(File.ReadAllBytes(Path.Combine(root, "prepared", "sedan-proof-water.kml"))));
        Assert.Equal("13858d8373329f8e24229e790a411bcabb977669e2eb35c1a26dfccc5ce85ec5",
            Sha256(File.ReadAllBytes(Path.Combine(root, "reach-features.json"))));
        Directory.CreateDirectory(run);
        var payloadPath = Path.Combine(run, "payload");
        RunCli(["import", "--manifest", Path.Combine(root, "manifest-water.json"), "--out", payloadPath]);

        var diagnostics = new Panopticon.Geospatial.GeoDiagnosticBag();
        using var payload = Panopticon.Geospatial.Payload.GeneratedMapPayloadReader.Open(payloadPath, diagnostics);
        Assert.NotNull(payload);
        Assert.False(diagnostics.HasErrors, string.Join(Environment.NewLine, diagnostics.Items.Select(item => item.Message)));
        var sourceWater = payload!.Metadata.Features.Where(feature => feature.SourceId == "sedan-proof-water").ToArray();
        Assert.Equal(9, sourceWater.Length);
        Assert.All(sourceWater, feature => Assert.Equal(Panopticon.Geospatial.Features.GeneratedFeatureKind.Water, feature.Kind));
        Assert.DoesNotContain(sourceWater, feature => feature.Kind == Panopticon.Geospatial.Features.GeneratedFeatureKind.Annotation);
        const string retenueCleabs = "SURF_EAU0000002007232431";
        Assert.DoesNotContain(sourceWater, feature => feature.FeatureId.Contains(retenueCleabs, StringComparison.Ordinal));
        Assert.DoesNotContain(payload.Metadata.Features, feature => feature.FeatureId.Contains(retenueCleabs, StringComparison.Ordinal));
        var featureCounts = sourceWater.GroupBy(feature => ReachOf(feature.FeatureId))
            .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);
        for (var index = 0; index < Reaches.Length; index++)
        {
            Assert.Equal(ReachCounts[index], featureCounts[Reaches[index]]);
            Assert.All(sourceWater.Where(feature => ReachOf(feature.FeatureId) == Reaches[index]), feature =>
            {
                var requested = double.Parse(feature.Attributes["waterLevelMeters"], CultureInfo.InvariantCulture);
                Assert.Equal(LevelsMeters[index], requested, 1e-9);
                Assert.Equal("NGF-IGN69", feature.Attributes["waterLevelDatum"]);
            });
        }

        var candidate = Path.Combine(run, "candidate");
        var frames = Path.Combine(candidate, "frames");
        var receipts = Path.Combine(candidate, "receipts");
        Directory.CreateDirectory(frames);
        Directory.CreateDirectory(receipts);
        WriteJson(Path.Combine(receipts, "payload-features.json"), new
        {
            source = "sedan-proof-water",
            kindCounts = sourceWater.GroupBy(feature => feature.Kind.ToString()).ToDictionary(group => group.Key, group => group.Count()),
            featureCountsByReach = featureCounts,
            featureIds = sourceWater.Select(feature => feature.FeatureId).Order(StringComparer.Ordinal).ToArray(),
        });

        var off = Path.Combine(run, "off");
        var on = Path.Combine(run, "on");
        Package(payloadPath, off, root, false);
        Package(payloadPath, on, root, true);
        var offFiles = Files(off);
        var onFiles = Files(on);
        var delta = offFiles.Keys.Union(onFiles.Keys).Where(name =>
            !offFiles.TryGetValue(name, out var before) || !onFiles.TryGetValue(name, out var after) || !before.SequenceEqual(after))
            .Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(WaterDeltaMembers, delta);
        AssertPackageCategoriesIdentical(offFiles, onFiles);
        WriteJson(Path.Combine(receipts, "package-members.json"), new
        {
            delta,
            offSha256 = HashFiles(offFiles),
            onSha256 = HashFiles(onFiles),
            offMembers = offFiles.ToDictionary(pair => pair.Key, pair => Sha256(pair.Value)),
            onMembers = onFiles.ToDictionary(pair => pair.Key, pair => Sha256(pair.Value)),
        });

        var offInterchange = new PackageReader(off).Read();
        var onInterchange = new PackageReader(on).Read();
        var offNative = Panopticon.Data.Map.MapFile.FromInterchange(offInterchange);
        var onNative = Panopticon.Data.Map.MapFile.FromInterchange(onInterchange);
        Assert.Equal((ushort)4, onNative.PolygonTriggers!.Version);
        var offTriggers = offNative.PolygonTriggers?.Triggers ?? [];
        Assert.DoesNotContain(offTriggers, trigger => trigger.IsWater);
        var triggers = onNative.PolygonTriggers!.Triggers;
        Assert.Equal(9, triggers.Count);
        Assert.All(triggers, trigger =>
        {
            Assert.True(trigger.IsWater);
            Assert.False(trigger.IsRiver);
        });
        Assert.Equal(9, triggers.Select(trigger => trigger.TriggerId).Distinct().Count());
        Assert.Equal(9, triggers.Select(trigger => trigger.Name).Distinct(StringComparer.Ordinal).Count());
        Assert.DoesNotContain(triggers, trigger => trigger.Name.Contains(retenueCleabs, StringComparison.Ordinal));
        AssertNativeTriggerZ(triggers);
        WriteJson(Path.Combine(receipts, "native-triggers.json"), new
        {
            version = onNative.PolygonTriggers.Version,
            count = triggers.Count,
            triggers = triggers.Select(trigger => new { trigger.Name, trigger.TriggerId, trigger.IsWater, trigger.IsRiver, z = trigger.Points.Select(point => point.Z).Distinct().ToArray() }),
        });

        var h6Failures = new List<string>();
        var h6HeightChanges = new Dictionary<string, object>(StringComparer.Ordinal);
        var h6 = ExerciseEditorRetention(on, Path.Combine(run, "h6"), h6Failures, h6HeightChanges);
        WriteJson(Path.Combine(receipts, "h6-retention.json"), new { h6, h6Failures, heightApronChanges = h6HeightChanges });
        var pixelFailures = new List<string>();
        var render = Render(off, Path.Combine(run, "h6", "original-on"), frames, receipts, run, sourceWater, payload.Metadata.Grid.Transform.OriginEastingNorthing.X,
            payload.Metadata.Grid.Transform.OriginEastingNorthing.Y, payload.Metadata.Grid.Transform.MetersPerGameUnit, pixelFailures);
        var renderReceipt = JsonSerializer.SerializeToElement(render);

        var packageHashes = new { off = HashFiles(offFiles), on = HashFiles(onFiles) };
        var payloadKinds = sourceWater.GroupBy(feature => feature.Kind.ToString()).ToDictionary(group => group.Key, group => group.Count());
        var levels = Reaches.Select((reach, index) => new
        {
            reach,
            featureCount = ReachCounts[index],
            requestedMeters = LevelsMeters[index],
            storedNativeZ = NativeLevels[index],
            storedMeters = payload.Metadata.Grid.Transform.VerticalOriginMeters
                + NativeLevels[index] * payload.Metadata.Grid.Transform.MetersPerGameUnit / payload.Metadata.Grid.Transform.VerticalExaggeration,
            quantizationErrorMeters = payload.Metadata.Grid.Transform.VerticalOriginMeters
                + NativeLevels[index] * payload.Metadata.Grid.Transform.MetersPerGameUnit / payload.Metadata.Grid.Transform.VerticalExaggeration
                - LevelsMeters[index],
            provisional = true,
        }).ToArray();
        var receipt = new SedanWaterProofReceipt(
            root,
            run,
            HashFiles(offFiles),
            HashFiles(onFiles),
            delta,
            triggers.Count,
            renderReceipt.GetProperty("offItems").GetInt32(),
            renderReceipt.GetProperty("onItems").GetInt32(),
            "Reach elevations are provisional rendering estimates, not survey truth. North has a same-day gauge cross-check; other reaches have no independent same-day gauge level. Under the 25 m direct centerline gate, two surfaces exceed it at 28.671 m and 47.250 m; they are accepted only through positive shared boundaries with the main surface, 26.683 m and 19.485 m. Excluded Retenue cleabs SURF_EAU0000002007232431 has no water feature or native trigger. Shoreline supervised-classification land-FPR gate failed and is outside this native package/render proof. No aerial positional residual is claimed.");
        receipt.Write(Path.Combine(receipts, "candidate-receipt.json"));
        WriteJson(Path.Combine(receipts, "water-proof-details.json"), new
        {
            payload = new { featureCounts = payloadKinds, sourceCount = sourceWater.Length },
            packages = new { hashes = packageHashes, memberDelta = delta, memberHashes = new { off = offFiles.ToDictionary(pair => pair.Key, pair => Sha256(pair.Value)), on = onFiles.ToDictionary(pair => pair.Key, pair => Sha256(pair.Value)) } },
            native = new
            {
                triggerCount = triggers.Count,
                triggers = triggers.Select(trigger => new { trigger.Name, trigger.TriggerId, trigger.IsWater, trigger.IsRiver, z = trigger.Points.Select(point => point.Z).Distinct().ToArray() }),
                reaches = levels,
                noRetenueTrigger = true,
                noTerrainGrading = true,
            },
            h6,
            render,
            h6Failures,
            pixelFailures,
            h6HeightChanges,
            caveats = receipt.Caveat,
        });
        Assert.True(h6Failures.Count == 0 && pixelFailures.Count == 0,
            $"Proof assertion failures:{Environment.NewLine}{string.Join(Environment.NewLine, h6Failures.Concat(pixelFailures))}");
    }

    private static string ReachOf(string featureId)
    {
        foreach (var reach in Reaches)
        {
            if (featureId.Contains($"/{reach}/", StringComparison.Ordinal)
                || featureId.Contains($"_{reach}_", StringComparison.Ordinal))
            {
                return reach;
            }
        }

        throw new InvalidOperationException($"Unknown water reach feature ID: {featureId}");
    }

    private static void AssertNativeTriggerZ(IReadOnlyList<Panopticon.Logic.Map.PolygonTrigger> triggers)
    {
        for (var index = 0; index < Reaches.Length; index++)
        {
            var reachTriggers = triggers.Where(trigger => ReachOf(trigger.Name) == Reaches[index]).ToArray();
            Assert.Equal(ReachCounts[index], reachTriggers.Length);
            Assert.All(reachTriggers, trigger => Assert.All(trigger.Points, point => Assert.Equal(NativeLevels[index], point.Z)));
        }
    }

    private static object ExerciseEditorRetention(
        string on,
        string h6,
        List<string> failures,
        Dictionary<string, object> heightChanges)
    {
        Directory.CreateDirectory(h6);
        var original = Files(on);
        var waterBytes = original["retained/PolygonTriggers.bin"];
        const string sidesListPath = "retained/SidesList.bin";
        if (original.ContainsKey(sidesListPath))
        {
            failures.Add($"Original ON package unexpectedly contains {sidesListPath}.");
        }

        DirectoryCopy(on, Path.Combine(h6, "original-on"));
        var originalGeometry = WaterGeometry(on);
        var ordinary = EditorMap.OpenPackage(on);
        if (ordinary.PackageContext?.Generated is null)
        {
            failures.Add("Ordinary EditorMap.OpenPackage did not engage Generated retention.");
        }

        ordinary.Save();
        var afterSave = Files(on);
        var sidesListBytes = afterSave.TryGetValue(sidesListPath, out var savedSidesList) ? savedSidesList : [];
        if (sidesListBytes.Length == 0)
        {
            failures.Add($"In-place save omitted {sidesListPath}.");
        }

        var sidesListSha256 = Sha256(sidesListBytes);
        if (sidesListSha256 != "67c4bd87f6f0e0eff974174338fe9110d95b419d994871f6725f78c834f81f00")
        {
            failures.Add($"In-place save {sidesListPath} SHA-256 was {sidesListSha256}, expected 67c4bd87f6f0e0eff974174338fe9110d95b419d994871f6725f78c834f81f00.");
        }

        var inPlaceHeightChanges = new List<object>();
        var geometryAndCountZStable = RecordH6Stage(original, afterSave, on, waterBytes, originalGeometry, "in-place save", sidesListBytes, failures, inPlaceHeightChanges);
        heightChanges["inPlaceSave"] = SummarizeHeightChanges(inPlaceHeightChanges);
        var fresh = EditorMap.OpenPackage(on);
        if (fresh.PackageContext?.Generated is null)
        {
            failures.Add("Reopened EditorMap.OpenPackage did not engage Generated retention.");
        }

        var freshFiles = Files(on);
        var reopenHeightChanges = new List<object>();
        geometryAndCountZStable &= RecordH6Stage(original, freshFiles, on, waterBytes, originalGeometry, "fresh open", sidesListBytes, failures, reopenHeightChanges);
        heightChanges["freshOpen"] = SummarizeHeightChanges(reopenHeightChanges);
        var savedAs = Path.Combine(h6, "save-as");
        fresh.SaveAsPackage(savedAs);
        var copied = Files(savedAs);
        var saveAsSidesListBytes = copied.TryGetValue(sidesListPath, out var savedAsSidesList) ? savedAsSidesList : [];
        var saveAsSidesListSha256 = Sha256(saveAsSidesListBytes);
        if (saveAsSidesListSha256 != "c4c91ec2ce084ddc489bdcce3ec49d1d05555e6fe32cd10bb32f3ad49b0a27ee")
        {
            failures.Add($"SaveAsPackage {sidesListPath} SHA-256 was {saveAsSidesListSha256}, expected c4c91ec2ce084ddc489bdcce3ec49d1d05555e6fe32cd10bb32f3ad49b0a27ee.");
        }

        var saveAsHeightChanges = new List<object>();
        geometryAndCountZStable &= RecordH6Stage(original, copied, savedAs, waterBytes, originalGeometry, "SaveAsPackage", saveAsSidesListBytes, failures, saveAsHeightChanges);
        heightChanges["saveAsPackage"] = SummarizeHeightChanges(saveAsHeightChanges);
        var reload = EditorMap.OpenPackage(savedAs);
        if (reload.PackageContext?.Generated is null)
        {
            failures.Add("Fresh SaveAs package reload did not engage Generated retention.");
        }

        var reloaded = Files(savedAs);
        var reloadedSidesListBytes = reloaded.TryGetValue(sidesListPath, out var reloadedSides) ? reloadedSides : [];
        var reloadedSidesListSha256 = Sha256(reloadedSidesListBytes);
        if (!reloadedSidesListBytes.SequenceEqual(saveAsSidesListBytes))
        {
            failures.Add("Fresh reload did not retain the SaveAsPackage SidesList bytes.");
        }

        var reloadHeightChanges = new List<object>();
        geometryAndCountZStable &= RecordH6Stage(original, reloaded, savedAs, waterBytes, originalGeometry, "fresh reload", saveAsSidesListBytes, failures, reloadHeightChanges);
        heightChanges["freshReload"] = SummarizeHeightChanges(reloadHeightChanges);

        DirectoryCopy(on, Path.Combine(h6, "in-place-save"));
        DirectoryCopy(savedAs, Path.Combine(h6, "save-as-package"));
        return new
        {
            retainedSha256 = Sha256(waterBytes),
            originalOnMemberCount = original.Count,
            originalOnPackageSha256 = HashFiles(original),
            afterSaveMemberCount = afterSave.Count,
            afterSavePackageSha256 = HashFiles(afterSave),
            saveAsMemberCount = copied.Count,
            saveAsPackageSha256 = HashFiles(copied),
            freshReloadMemberCount = reloaded.Count,
            freshReloadPackageSha256 = HashFiles(reloaded),
            manifestChangedOnSaveAs = !original["manifest.json"].SequenceEqual(reloaded["manifest.json"]),
            sidesList = new
            {
                path = sidesListPath,
                inPlaceSaveSha256 = sidesListSha256,
                saveAsSha256 = saveAsSidesListSha256,
                freshReloadSha256 = reloadedSidesListSha256,
                inPlaceSaveToSaveAsTransition = "67c4bd87f6f0e0eff974174338fe9110d95b419d994871f6725f78c834f81f00 -> c4c91ec2ce084ddc489bdcce3ec49d1d05555e6fe32cd10bb32f3ad49b0a27ee",
                saveAsBytesRetainedByFreshReload = reloadedSidesListBytes.SequenceEqual(saveAsSidesListBytes),
                allowedBecause = "This exact editor-generated SidesList transition is an accepted repository behavior; no other member additions or changes are allowed, and it is not part of the initial OFF/ON package delta.",
            },
            heightApronRegeneration = new
            {
                reason = "EditorMap.Save regenerates only the outer apron samples; all height chunks are decoded as 131x131 little-endian float arrays and interior samples are required to remain byte-identical.",
                inPlaceSave = heightChanges["inPlaceSave"],
                freshOpen = heightChanges["freshOpen"],
                saveAsPackage = heightChanges["saveAsPackage"],
                freshReload = heightChanges["freshReload"],
            },
            ordinaryOpenRetentionEngaged = ordinary.PackageContext?.Generated is not null,
            reopenedRetentionEngaged = fresh.PackageContext?.Generated is not null,
            reloadRetentionEngaged = reload.PackageContext?.Generated is not null,
            geometryAndCountZStable,
        };
    }

    private static bool RecordH6Stage(
        SortedDictionary<string, byte[]> original,
        SortedDictionary<string, byte[]> stage,
        string stageRoot,
        byte[] waterBytes,
        string originalGeometry,
        string stageName,
        byte[] expectedSidesListBytes,
        List<string> failures,
        List<object> heightChanges)
    {
        var expectedMembers = original.Keys.Append("retained/SidesList.bin").ToHashSet(StringComparer.Ordinal);
        var actualMembers = stage.Keys.ToHashSet(StringComparer.Ordinal);
        foreach (var added in actualMembers.Except(expectedMembers).Order(StringComparer.Ordinal))
        {
            failures.Add($"H6 {stageName} added unexpected member {added}.");
        }

        foreach (var removed in expectedMembers.Except(actualMembers).Order(StringComparer.Ordinal))
        {
            failures.Add($"H6 {stageName} omitted required member {removed}.");
        }

        if (!stage.ContainsKey("manifest.json"))
        {
            failures.Add($"H6 {stageName} omitted manifest.json.");
        }

        if (!stage.TryGetValue("retained/SidesList.bin", out var stageSidesList)
            || !stageSidesList.SequenceEqual(expectedSidesListBytes))
        {
            failures.Add($"H6 {stageName} changed or omitted retained/SidesList.bin.");
        }

        if (!stage.TryGetValue("retained/PolygonTriggers.bin", out var stageWater)
            || !stageWater.SequenceEqual(waterBytes))
        {
            failures.Add($"H6 {stageName} changed retained/PolygonTriggers.bin.");
        }

        var waterGeometryStable = stage.ContainsKey("manifest.json")
            && string.Equals(originalGeometry, WaterGeometry(stageRoot), StringComparison.Ordinal);
        if (!waterGeometryStable)
        {
            failures.Add($"H6 {stageName} changed water geometry, count, or Z.");
        }

        foreach (var pair in original)
        {
            if (pair.Key is "manifest.json" or "retained/PolygonTriggers.bin")
            {
                continue;
            }

            if (pair.Key.StartsWith("layers/heights_", StringComparison.Ordinal) && pair.Key.EndsWith(".bin", StringComparison.Ordinal))
            {
                if (stage.TryGetValue(pair.Key, out var heightBytes))
                {
                    var change = AnalyzeHeightChunk(pair.Key, pair.Value, heightBytes, stageName, failures);
                    heightChanges.Add(change.Receipt);
                }
                else
                {
                    failures.Add($"H6 {stageName} omitted required member {pair.Key}.");
                }

                continue;
            }

            if (!stage.TryGetValue(pair.Key, out var bytes) || !pair.Value.SequenceEqual(bytes))
            {
                failures.Add($"H6 {stageName} changed unexpected member {pair.Key}.");
            }
        }

        return waterGeometryStable;
    }

    private static (object Receipt, int ChangedApronSamples, int ChangedInteriorSamples, double MaxAbsApronDeltaGameUnits) AnalyzeHeightChunk(
        string member,
        byte[] original,
        byte[] stage,
        string stageName,
        List<string> failures)
    {
        const int samplesPerAxis = 131;
        const int expectedBytes = samplesPerAxis * samplesPerAxis * sizeof(float);
        if (original.Length != expectedBytes || stage.Length != expectedBytes)
        {
            failures.Add($"H6 {stageName} {member} length changed or is invalid: original={original.Length}, stage={stage.Length}, expected={expectedBytes}.");
            return (new { member, validLength = false, originalBytes = original.Length, stageBytes = stage.Length }, 0, 0, 0);
        }

        var changedApronSamples = 0;
        var changedInteriorSamples = 0;
        var maxAbsApronDeltaGameUnits = 0d;
        for (var index = 0; index < samplesPerAxis * samplesPerAxis; index++)
        {
            var offset = index * sizeof(float);
            if (original.AsSpan(offset, sizeof(float)).SequenceEqual(stage.AsSpan(offset, sizeof(float))))
            {
                continue;
            }

            var x = index % samplesPerAxis;
            var y = index / samplesPerAxis;
            var before = BinaryPrimitives.ReadSingleLittleEndian(original.AsSpan(offset, sizeof(float)));
            var after = BinaryPrimitives.ReadSingleLittleEndian(stage.AsSpan(offset, sizeof(float)));
            if (x == 0 || x == samplesPerAxis - 1 || y == 0 || y == samplesPerAxis - 1)
            {
                changedApronSamples++;
                if (float.IsFinite(before) && float.IsFinite(after))
                {
                    maxAbsApronDeltaGameUnits = Math.Max(maxAbsApronDeltaGameUnits, Math.Abs((double)after - before));
                }
                else
                {
                    failures.Add($"H6 {stageName} {member} has non-finite apron sample at ({x},{y}).");
                }
            }
            else
            {
                changedInteriorSamples++;
            }
        }

        if (changedInteriorSamples != 0)
        {
            failures.Add($"H6 {stageName} {member} changed {changedInteriorSamples} interior height samples.");
        }

        var receipt = new
        {
            member,
            changedApronSamples,
            changedInteriorSamples,
            maxAbsApronDeltaGameUnits,
            maxAbsApronDeltaMeters = maxAbsApronDeltaGameUnits * 0.3048,
        };
        return (receipt, changedApronSamples, changedInteriorSamples, maxAbsApronDeltaGameUnits);
    }

    private static object SummarizeHeightChanges(IReadOnlyList<object> chunks)
    {
        var jsonChunks = chunks.Select(chunk => JsonSerializer.SerializeToElement(chunk)).ToArray();
        var changedApronSamples = jsonChunks.Sum(chunk => chunk.TryGetProperty("changedApronSamples", out var value) ? value.GetInt32() : 0);
        var changedInteriorSamples = jsonChunks.Sum(chunk => chunk.TryGetProperty("changedInteriorSamples", out var value) ? value.GetInt32() : 0);
        var maxAbsApronDeltaGameUnits = jsonChunks.Select(chunk => chunk.TryGetProperty("maxAbsApronDeltaGameUnits", out var value) ? value.GetDouble() : 0).DefaultIfEmpty().Max();
        return new
        {
            chunks,
            totalChangedApronSamples = changedApronSamples,
            totalChangedInteriorSamples = changedInteriorSamples,
            maxAbsApronDeltaGameUnits,
            maxAbsApronDeltaMeters = maxAbsApronDeltaGameUnits * 0.3048,
        };
    }


    private static string WaterGeometry(string package)
    {
        var interchange = new PackageReader(package).Read();
        var native = Panopticon.Data.Map.MapFile.FromInterchange(interchange);
        Assert.Equal((ushort)4, native.PolygonTriggers!.Version);
        var water = native.PolygonTriggers.Triggers.Where(trigger => trigger.IsWater).ToArray();
        Assert.Equal(9, water.Length);
        return JsonSerializer.Serialize(water
            .OrderBy(trigger => trigger.Name, StringComparer.Ordinal)
            .Select(trigger => new
            {
                trigger.Name,
                trigger.TriggerId,
                trigger.IsWater,
                trigger.IsRiver,
                Points = trigger.Points.Select(point => new { point.X, point.Y, point.Z }).ToArray(),
            }));
    }

    private static object Render(
        string off,
        string on,
        string frames,
        string receipts,
        string run,
        IReadOnlyList<GeneratedFeature> waterFeatures,
        double originEast,
        double originNorth,
        double metersPerGameUnit,
        List<string> pixelFailures)
    {
        var userDataRoot = Path.Combine(run, "user");
        Directory.CreateDirectory(userDataRoot);
        using var game = new Panopticon.Game(InstalledFilesTestData.GetInstallation(SageGame.CncGenerals), preferredBackend: null,
            new Configuration { NoAudio = true, SkipStartingBuildings = true, UserDataRootPath = userDataRoot }, window: null);
        var result = new List<object>();
        var itemCounts = new List<int>();
        var grids = new List<object>();
        var gridPaths = new List<string>();
        Matrix4x4? camera = null;
        foreach (var (package, suffix) in new[] { (off, "off"), (on, "on") })
        {
            game.LoadMap(package, [], GameType.SinglePlayer);
            var view = game.Scene3D.TacticalView;
            view.InitHeightForMap();
            view.SetAngleAndPitchToDefault();
            view.SetPitch(-0.6283f);
            view.SnapHeightAboveGround(4500);
            view.LookAt(new Vector3(1804.462f, 1804.4622f, 0));
            for (var i = 0; i < 3; i++)
            {
                game.Panel.EnsureFrame(new Panopticon.Mathematics.Rectangle(0, 0, 1600, 1600));
                game.Render();
            }

            var framePath = Path.Combine(frames, $"water-{suffix}.png");
            FrameCapturer.CaptureToPng(game.GraphicsDevice, game.Panel.Framebuffer.ColorTargets[0].Target, framePath);
            var items = game.Graphics.RenderPipeline!.Statistics.ItemsWater;
            Assert.Equal(suffix == "off" ? 0 : 9, items);
            itemCounts.Add(items);
            var sideGrid = BuildControlGrid(game, originEast, originNorth, metersPerGameUnit);
            camera = game.Scene3D.Camera.ViewProjection;
            grids.Add(sideGrid);
            var gridPathForSide = Path.Combine(receipts, $"game-control-grid-water-{suffix}.json");
            WriteJson(gridPathForSide, sideGrid);
            gridPaths.Add(gridPathForSide);

            result.Add(new
            {
                side = suffix,
                itemsWater = game.Graphics.RenderPipeline!.Statistics.ItemsWater,
                frame = framePath,
                frameSha256 = Sha256(File.ReadAllBytes(framePath)),
                viewProjection = MatrixRows(game.Scene3D.Camera.ViewProjection),
                view = MatrixRows(game.Scene3D.Camera.View),
                projection = MatrixRows(game.Scene3D.Camera.Projection),
                cameraPosition = VectorValues(game.Scene3D.Camera.Position),
                pitch = view.Pitch,
                angle = view.Angle,
                lookAt = new[] { 1804.462f, 1804.4622f, 0f },
                height = 4500f,
                width = 1600,
                heightPixels = 1600,
            });
        }

        var parsed = JsonSerializer.SerializeToElement(result);
        var offDetails = parsed[0];
        var onDetails = parsed[1];
        Assert.Equal(offDetails.GetProperty("view").GetRawText(), onDetails.GetProperty("view").GetRawText());
        Assert.Equal(offDetails.GetProperty("projection").GetRawText(), onDetails.GetProperty("projection").GetRawText());
        Assert.Equal(offDetails.GetProperty("viewProjection").GetRawText(), onDetails.GetProperty("viewProjection").GetRawText());
        Assert.Equal(offDetails.GetProperty("cameraPosition").GetRawText(), onDetails.GetProperty("cameraPosition").GetRawText());
        Assert.Equal(JsonSerializer.Serialize(grids[0]), JsonSerializer.Serialize(grids[1]));
        var gridHashes = gridPaths.Select(path => Sha256(File.ReadAllBytes(path))).ToArray();
        WriteJson(Path.Combine(receipts, "render-captures.json"), new
        {
            captures = result,
            grids = gridPaths.Select((path, index) => new { path, sha256 = gridHashes[index] }).ToArray(),
        });
        var pixels = VerifyPixels(frames, waterFeatures, camera!.Value, receipts, run, originEast, originNorth, metersPerGameUnit, pixelFailures);
        return new { captures = result, offItems = itemCounts[0], onItems = itemCounts[1], grids = gridPaths, gridHashes, pixels };
    }

    private static float[][] MatrixRows(Matrix4x4 matrix) =>
    [
        [matrix.M11, matrix.M12, matrix.M13, matrix.M14],
        [matrix.M21, matrix.M22, matrix.M23, matrix.M24],
        [matrix.M31, matrix.M32, matrix.M33, matrix.M34],
        [matrix.M41, matrix.M42, matrix.M43, matrix.M44],
    ];

    private static float[] VectorValues(Vector3 vector) => [vector.X, vector.Y, vector.Z];

    private static object BuildControlGrid(Panopticon.Game game, double originEast, double originNorth, double metersPerGameUnit)
    {
        var points = new List<float[]>(33 * 33);
        for (var j = 32; j >= 0; j--)
        {
            for (var i = 0; i <= 32; i++)
            {
                var u = i / 32f;
                var v = j / 32f;
                var easting = originEast + u * 1100d;
                var northing = originNorth + v * 1100d;
                var x = (float)((easting - originEast) / metersPerGameUnit);
                var y = (float)((northing - originNorth) / metersPerGameUnit);
                var z = game.TerrainLogic.GetGroundHeight(x, y);
                var clip = Vector4.Transform(new Vector4(x, y, z, 1), game.Scene3D.Camera.ViewProjection);
                var sx = (clip.X / clip.W + 1) * 800;
                var sy = (1 - clip.Y / clip.W) * 800;
                points.Add([u, v, sx, sy, z]);
            }
        }

        return new { n = 33, points };
    }

    private static object VerifyPixels(
        string frames,
        IReadOnlyList<GeneratedFeature> features,
        Matrix4x4 camera,
        string receipts,
        string run,
        double originEast,
        double originNorth,
        double metersPerGameUnit,
        List<string> failures)
    {
        var offPath = Path.Combine(frames, "water-off.png");
        var onPath = Path.Combine(frames, "water-on.png");
        using var off = Image.Load<Rgba32>(offPath);
        using var on = Image.Load<Rgba32>(onPath);
        Assert.Equal(off.Size, on.Size);
        const int width = 1600;
        const int height = 1600;
        var waterMask = new bool[width * height];
        foreach (var feature in features)
        {
            var polygon = Assert.IsType<GeoPolygon>(feature.Geometry);
            var nativeZ = NativeLevels[Array.IndexOf(Reaches, ReachOf(feature.FeatureId))];
            FillPolygon(waterMask, width, height, Project(polygon.OuterRing.Positions.Select(position =>
                (position.Coordinate.X, position.Coordinate.Y)), nativeZ, camera));
            foreach (var hole in polygon.InnerRings)
            {
                FillPolygon(waterMask, width, height, Project(hole.Positions.Select(position =>
                    (position.Coordinate.X, position.Coordinate.Y)), nativeZ, camera), false);
            }
        }

        var rawWaterPath = Path.Combine(SedanWaterProofFactAttribute.ProofRoot, "raw", "water-surfaces.json");
        var island = ReadSourceRing(rawWaterPath, "SURF_EAU0000000026821990", 1);
        var islandMask = new bool[width * height];
        var islandSouth = ClipRingAtNorthing(island, 5507325, keepNorth: false)
            .Select(point => ((point.X - originEast) / metersPerGameUnit, (point.Y - originNorth) / metersPerGameUnit));
        var islandNorth = ClipRingAtNorthing(island, 5507325, keepNorth: true)
            .Select(point => ((point.X - originEast) / metersPerGameUnit, (point.Y - originNorth) / metersPerGameUnit));
        FillPolygon(islandMask, width, height, Project(islandNorth, 3, camera));
        FillPolygon(islandMask, width, height, Project(islandSouth, 1, camera));
        var islandCoreMask = ErodeMask(islandMask, width, height);
        var basin = ReadSourceRing(rawWaterPath, "SURF_EAU0000002007232431", 0)
            .Select(point => ((point.X - originEast) / metersPerGameUnit, (point.Y - originNorth) / metersPerGameUnit));
        var basinMask = new bool[width * height];
        FillPolygon(basinMask, width, height, Project(basin, 1, camera));

        long inside = 0;
        long outside = 0;
        long islandChanges = 0;
        long islandCorePixelCount = 0;
        long islandCoreChanges = 0;
        long islandEdgeChangedPixels = 0;
        long islandChangedOutsideWaterBand = 0;
        long basinChanges = 0;
        long islandPixelsOn = 0;
        long basinPixels = 0;
        long waterPixelsOn = 0;
        long outsideAfterDilation = 0;
        long edgeAntialiasPixels = 0;
        var islandChangedCoordinates = new List<object>();
        var maxIslandRgbDelta = 0;
        var dilatedWaterMask = DilateMask(waterMask, width, height);
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var index = y * width + x;
                var a = off[x, y];
                var b = on[x, y];
                var changed = a.R != b.R || a.G != b.G || a.B != b.B || a.A != b.A;
                var rgbDelta = Math.Max(Math.Max(Math.Abs(a.R - b.R), Math.Abs(a.G - b.G)), Math.Abs(a.B - b.B));
                if (waterMask[index])
                {
                    waterPixelsOn++;
                    if (changed)
                    {
                        inside++;
                    }
                }
                else if (changed)
                {
                    outside++;
                    if (dilatedWaterMask[index])
                    {
                        edgeAntialiasPixels++;
                    }
                    else
                    {
                        outsideAfterDilation++;
                    }
                }

                if (islandMask[index])
                {
                    islandPixelsOn++;
                    if (changed)
                    {
                        islandChanges++;
                        islandChangedCoordinates.Add(new { x, y, rgbDelta, alphaDelta = Math.Abs(a.A - b.A) });
                        maxIslandRgbDelta = Math.Max(maxIslandRgbDelta, rgbDelta);
                        if (islandCoreMask[index])
                        {
                            islandCoreChanges++;
                        }
                        else
                        {
                            islandEdgeChangedPixels++;
                        }

                        if (!dilatedWaterMask[index])
                        {
                            islandChangedOutsideWaterBand++;
                        }
                    }
                }

                if (islandCoreMask[index])
                {
                    islandCorePixelCount++;
                }

                if (basinMask[index])
                {
                    basinPixels++;
                    if (changed)
                    {
                        basinChanges++;
                    }
                }
            }
        }

        var details = new
        {
            imageWidth = width,
            imageHeight = height,
            nonzeroDifferencesInsideWater = inside,
            nonzeroDifferencesOutsideWater = outside,
            nonzeroDifferencesOutsideOnePixelDilatedWaterMask = outsideAfterDilation,
            edgeAntialiasPixels,
            projectedWaterPixelCount = waterPixelsOn,
            projectedIslandPixelCount = islandPixelsOn,
            islandCorePixelCount,
            islandCoreChangedPixels = islandCoreChanges,
            projectedExcludedBasinPixelCount = basinPixels,
            islandChangedPixels = islandChanges,
            islandEdgeChangedPixels,
            islandChangedOutsideOnePixelWaterBand = islandChangedOutsideWaterBand,
            islandChangedCoordinates,
            maxIslandRgbDelta,
            excludedBasinChangedPixels = basinChanges,
            antialiasDilationPixels = outside == 0 ? 0 : 1,
            comparison = "exact RGBA inequality; all differences outside the source water mask are reported, and only a one-pixel Chebyshev dilation is permitted if it contains every outside difference; no tolerance elsewhere",
            islandClassification = "require a nonempty one-pixel-eroded island core with zero changes; the expected 14 changed boundary pixels are recorded with coordinates/RGB deltas and must lie inside the one-pixel water antialias band",
            gameXYQuantization = "signed integer round-half-to-even before camera projection",
            maskSource = "imported geometries produced from pinned derived KML Folder water; source KML hash verified",
            islandSource = "raw/water-surfaces.json SURF_EAU0000000026821990 interior ring, clipped at N=5507325; north/central projected at native Z=3, south/lower at native Z=1",
            excludedBasinSource = "raw/water-surfaces.json SURF_EAU0000002007232431 exterior ring",
        };
        WriteJson(Path.Combine(receipts, "pixel-proof.json"), details);
        if (inside <= 1000)
        {
            failures.Add($"Water mask has too few changed pixels: {inside}.");
        }

        if (islandPixelsOn == 0 || islandCorePixelCount == 0)
        {
            failures.Add($"Island mask/core is empty: mask={islandPixelsOn}, core={islandCorePixelCount}.");
        }

        if (islandChanges != 14)
        {
            failures.Add($"Island boundary changed-pixel count was {islandChanges}; expected 14.");
        }

        if (islandCoreChanges != 0)
        {
            failures.Add($"Island core changed pixels: {islandCoreChanges}.");
        }

        if (islandEdgeChangedPixels != islandChanges)
        {
            failures.Add($"Not all island changes were on the one-pixel boundary: total={islandChanges}, edge={islandEdgeChangedPixels}.");
        }

        if (islandChangedOutsideWaterBand != 0)
        {
            failures.Add($"Island boundary changes outside the one-pixel water antialias band: {islandChangedOutsideWaterBand}.");
        }

        if (basinPixels == 0 || basinChanges != 0)
        {
            failures.Add($"Excluded basin mask/count gate failed: pixels={basinPixels}, changed={basinChanges}.");
        }

        if (outsideAfterDilation != 0)
        {
            failures.Add($"Differences remain outside the one-pixel water dilation: {outsideAfterDilation}.");
        }

        return details;
    }

    private static bool[] ErodeMask(bool[] source, int width, int height)
    {
        var result = new bool[source.Length];
        for (var y = 1; y < height - 1; y++)
        {
            for (var x = 1; x < width - 1; x++)
            {
                var keep = true;
                for (var dy = -1; dy <= 1 && keep; dy++)
                {
                    for (var dx = -1; dx <= 1; dx++)
                    {
                        if (!source[(y + dy) * width + x + dx])
                        {
                            keep = false;
                            break;
                        }
                    }
                }

                result[y * width + x] = keep;
            }
        }

        return result;
    }

    private static bool[] DilateMask(bool[] source, int width, int height)
    {
        var result = new bool[source.Length];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                if (!source[y * width + x])
                {
                    continue;
                }

                for (var dy = -1; dy <= 1; dy++)
                {
                    for (var dx = -1; dx <= 1; dx++)
                    {
                        var neighborX = x + dx;
                        var neighborY = y + dy;
                        if (neighborX >= 0 && neighborX < width && neighborY >= 0 && neighborY < height)
                        {
                            result[neighborY * width + neighborX] = true;
                        }
                    }
                }
            }
        }

        return result;
    }

    private static Vector2[] Project(IEnumerable<(double X, double Y)> positions, float nativeZ, Matrix4x4 camera)
    {
        return positions.Select(position =>
        {
            var x = checked((int)Math.Round(position.X, MidpointRounding.ToEven));
            var y = checked((int)Math.Round(position.Y, MidpointRounding.ToEven));
            var clip = Vector4.Transform(new Vector4(x, y, nativeZ, 1), camera);
            return new Vector2((clip.X / clip.W + 1) * 800, (1 - clip.Y / clip.W) * 800);
        }).ToArray();
    }

    private static IReadOnlyList<Vector2d> ClipRingAtNorthing(IReadOnlyList<Vector2d> closedRing, double northing, bool keepNorth)
    {
        var input = closedRing.Count > 1 && closedRing[0] == closedRing[^1] ? closedRing.Take(closedRing.Count - 1).ToArray() : closedRing.ToArray();
        var output = new List<Vector2d>();
        var previous = input[^1];
        var previousInside = keepNorth ? previous.Y >= northing : previous.Y <= northing;
        foreach (var current in input)
        {
            var currentInside = keepNorth ? current.Y >= northing : current.Y <= northing;
            if (currentInside != previousInside)
            {
                var fraction = (northing - previous.Y) / (current.Y - previous.Y);
                output.Add(new Vector2d(previous.X + fraction * (current.X - previous.X), northing));
            }

            if (currentInside)
            {
                output.Add(current);
            }

            previous = current;
            previousInside = currentInside;
        }

        return output;
    }

    private static void FillPolygon(bool[] mask, int width, int height, IReadOnlyList<Vector2> polygon, bool value = true)
    {
        if (polygon.Count < 3)
        {
            return;
        }

        var minX = Math.Clamp((int)MathF.Floor(polygon.Min(point => point.X)), 0, width - 1);
        var maxX = Math.Clamp((int)MathF.Ceiling(polygon.Max(point => point.X)), 0, width - 1);
        var minY = Math.Clamp((int)MathF.Floor(polygon.Min(point => point.Y)), 0, height - 1);
        var maxY = Math.Clamp((int)MathF.Ceiling(polygon.Max(point => point.Y)), 0, height - 1);
        for (var y = minY; y <= maxY; y++)
        {
            for (var x = minX; x <= maxX; x++)
            {
                if (Contains(polygon, x + 0.5f, y + 0.5f))
                {
                    mask[y * width + x] = value;
                }
            }
        }
    }

    private static bool Contains(IReadOnlyList<Vector2> points, float x, float y)
    {
        var inside = false;
        for (int i = 0, j = points.Count - 1; i < points.Count; j = i++)
        {
            var a = points[i];
            var b = points[j];
            if ((a.Y > y) != (b.Y > y) && x < ((b.X - a.X) * (y - a.Y) / (b.Y - a.Y)) + a.X)
            {
                inside = !inside;
            }
        }

        return inside;
    }

    private static IReadOnlyList<Vector2d> ReadSourceRing(string path, string cleabs, int ringIndex)
    {
        using var document = JsonDocument.Parse(File.ReadAllBytes(path));
        var feature = document.RootElement.GetProperty("features").EnumerateArray()
            .Single(item => item.GetProperty("properties").GetProperty("cleabs").GetString() == cleabs);
        var polygon = feature.GetProperty("geometry").GetProperty("coordinates")[0];
        return polygon[ringIndex].EnumerateArray()
            .Select(point => new Vector2d(point[0].GetDouble(), point[1].GetDouble())).ToArray();
    }

    private static void AssertPackageCategoriesIdentical(SortedDictionary<string, byte[]> off, SortedDictionary<string, byte[]> on)
    {
        foreach (var (category, predicate) in new (string Name, Func<string, bool> Matches)[]
        {
            ("height", name => name.StartsWith("layers/heights_", StringComparison.Ordinal)),
            ("material", name => name.StartsWith("layers/materials_", StringComparison.Ordinal)),
            ("mask", name => name.StartsWith("layers/masks_", StringComparison.Ordinal)),
            ("imagery", name => name.StartsWith("layers/imagery_", StringComparison.Ordinal)),
            ("vector", name => name.StartsWith("vectors/", StringComparison.Ordinal)),
            ("building", name => name.StartsWith("buildings/", StringComparison.Ordinal)),
            ("road", name => name == "vectors/vector-features.json"),
        })
        {
            var members = off.Keys.Union(on.Keys).Where(predicate).ToArray();
            Assert.NotEmpty(members);
            foreach (var name in members)
            {
                Assert.True(off.TryGetValue(name, out var a) && on.TryGetValue(name, out var b) && a.SequenceEqual(b), $"Changed {category} member {name}");
            }
        }

        Assert.DoesNotContain(on.Keys, name => name.Contains("grade", StringComparison.OrdinalIgnoreCase));
    }

    private static void Package(string payload, string output, string root, bool water)
    {
        var args = new List<string> { "package", "--payload", payload, "--textures", Path.Combine(root, "textures-water.json"), "--out", output, "--name", "sedan-water" };
        if (water)
        {
            args.AddRange(["--water-source", "sedan-proof-water"]);
        }

        RunCli(args.ToArray());
    }

    private static void RunCli(string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var result = GeoImportCli.Run(args, output, error, CancellationToken.None);
        if (result != 0 && args[0] == "package")
        {
            var outputIndex = Array.IndexOf(args, "--out");
            if (outputIndex >= 0 && outputIndex + 1 < args.Length)
            {
                var runRoot = Directory.GetParent(Path.GetFullPath(args[outputIndex + 1]))!.FullName;
                var failureDirectory = Path.Combine(runRoot, "candidate", "receipts");
                Directory.CreateDirectory(failureDirectory);
                WriteJson(Path.Combine(failureDirectory, "package-cli-failure.json"), new
                {
                    arguments = args,
                    exitCode = result,
                    standardError = error.ToString(),
                    standardOutput = output.ToString(),
                });
            }
        }

        Assert.True(result == 0, $"GeoImport {args[0]} failed: {error}\n{output}");
    }

    private static SortedDictionary<string, byte[]> Files(string root) =>
        new(Directory.GetFiles(root, "*", SearchOption.AllDirectories)
            .ToDictionary(file => Path.GetRelativePath(root, file).Replace('\\', '/'), File.ReadAllBytes), StringComparer.Ordinal);

    private static void DirectoryCopy(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (var file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(destination, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }
    }

    private static string HashFiles(SortedDictionary<string, byte[]> files)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var pair in files)
        {
            hash.AppendData(Encoding.UTF8.GetBytes(pair.Key));
            hash.AppendData(pair.Value);
        }

        return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
    }

    private static string Sha256(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    private static void WriteJson(string path, object value) =>
        File.WriteAllText(path, JsonSerializer.Serialize(value, new JsonSerializerOptions { WriteIndented = true }) + "\n");
}

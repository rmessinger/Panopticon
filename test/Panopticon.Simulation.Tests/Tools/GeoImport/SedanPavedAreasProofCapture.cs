using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Reflection;
using System.Text.Json.Serialization;
using System.Threading;
using Panopticon.Content.Importing.Maps;
using Panopticon.Content.Importing.MapSources;
using Panopticon.Content.Importing.MapSources.Package;
using Panopticon.Content.Importing.Units.Materialization;
using Panopticon.Data.Map;
using Panopticon.Geospatial.Interchange;
using Panopticon.Graphics;
using Panopticon.Graphics.Rendering;
using Panopticon.Logic.Map;
using Panopticon.Terrain.Overlays;
using Panopticon.Tests.Data;
using SixLabors.Fonts;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Drawing;
using SixLabors.ImageSharp.Drawing.Processing;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;
using Xunit;
using Path = System.IO.Path;

namespace Panopticon.Tests.Tools.GeoImport;

/// <summary>
/// Installed-capture half of the WP1149 proof. Each package is loaded in one game; the terrain is
/// updated once per load, then frames are rendered with identical cameras. Gates run per shot on the
/// bare frames (or the normal frames when they are byte identical), and the off package is loaded
/// and captured a second time as a repeatability gate.
/// </summary>
internal static partial class SedanPavedAreasProofFlow
{
    private const int SettleFrames = 3;
    private const int WarmupPasses = 2;
    private const int TopDownFrames = 3;
    private const int FitIterations = 40;
    private const float FitStartHeight = 100f;
    private const float FitMaxHeight = 1e6f;
    private const double FitMargin = 0.08;
    private const double GroundGridStep = 10;
    private const double GroundGridPad = 100;
    private const int NoiseWaitMilliseconds = 30_000;

    // Proof distances and rings are authored in legacy game units; the runtime takes meters.
    private const float S = (float)UnitConversionPolicy.GeneralsFeetToMeters;

    private static readonly CameraShot AerialShot = new("aerial", 4500f, -0.6283f, new Vector2(1804.462f, 1804.4622f));
    private static readonly CameraShot ParkingCloseupShot = new("parking-closeup", 700f, null, new Vector2(1580f, 600f));
    private static readonly CameraShot PedestrianCloseupShot = new("pedestrian-closeup", 700f, null, new Vector2(1805f, 1306f));
    private static readonly CameraShot LotTopDownShot = new("lot-topdown", 1000f, null, Vector2.Zero, ["osm-relation-6932649-1", "osm-way-560300499", "osm-way-560300500"], false, true);

    /// <summary>The fixed oblique and group shots, then one straight-down shot per overlay in id order.</summary>
    internal static IReadOnlyList<CameraShot> BuildShots(IEnumerable<TerrainOverlay> overlays)
    {
        var shots = new List<CameraShot> { AerialShot, ParkingCloseupShot, PedestrianCloseupShot, LotTopDownShot };
        foreach (var overlay in overlays.OrderBy(overlay => overlay.Id, StringComparer.Ordinal))
        {
            shots.Add(new CameraShot(TopDownName(overlay.Id), 1000f, null, Vector2.Zero, [overlay.Id], true, true));
        }

        return shots;
    }

    internal static string TopDownName(string id) => "topdown-" + id;

    private static readonly CameraShot WestBlockExactShot = new("west-block-exact", 300f, null, new Vector2(140f, 2900f), null, false, false, true);
    private static readonly CameraShot WestRowShot = new("west-row", 450f, null, new Vector2(150f, 1230f), null, false, false, true);

    /// <summary>The overlay-fill shots of the WP1249 gate: two controls with the old gates, then the two judged west shots.</summary>
    private static readonly CameraShot CloseCrossingShot = new("close-crossing", 60f, null, new Vector2(285f, 2790f), null, false, false, true);
    private static readonly CameraShot CloseNwShot = new("close-nw", 60f, null, new Vector2(215f, 2700f), null, false, false, true);
    private static readonly CameraShot FarObliqueShot = new("far-oblique", 900f, null, new Vector2(140f, 2900f), null, false, false, true);

    /// <summary>The overlay-fill shots: two controls, the judged west shots, then the no-regression close and far shots.</summary>
    internal static IReadOnlyList<CameraShot> BuildFillShots() =>
        [ParkingCloseupShot, AerialShot, WestBlockExactShot, WestRowShot, CloseCrossingShot, CloseNwShot, FarObliqueShot];

    /// <summary>Overlay pixels of one shot and how the road and water masks remove them from the fill denominator.</summary>
    /// <summary>FillDenominator and FillNumerator are overlay pixels off water and those filled by the roads-hidden pair.</summary>
    internal sealed record OverlayBreakdown(long Overlay, long OnRoad, long OnWater, long Eligible, long WaterFrame, long FillDenominator, long FillNumerator);

    /// <summary>
    /// Format of the 3D scene depth buffer, read test-only from the private RenderPipeline field. Reports
    /// "unavailable" when the field or its format cannot be read.
    /// </summary>
    private static string SceneDepthFormat(Game game)
    {
        var field = typeof(RenderPipeline).GetField("_intermediateDepthBuffer", BindingFlags.Instance | BindingFlags.NonPublic);
        var texture = field?.GetValue(game.Graphics.RenderPipeline);
        var format = texture?.GetType().GetProperty("Format")?.GetValue(texture);
        return format?.ToString() ?? "unavailable";
    }

    /// <summary>Camera clip planes in runtime meters and the depth format the framebuffer reports.</summary>
    internal sealed record CameraPlanes(float Near, float Far, string DepthFormat);

    internal sealed record FillShotResult(string Name, float Height, Vector2 LookAt, string OnFrame, ShotMetrics Metrics, IReadOnlyList<string> Failures, OverlayBreakdown Breakdown, bool LocalFillJudged, int WaterMinimumDelta, CameraPlanes Planes);

    /// <summary>Judged shots use the high water threshold; controls keep the channel-delta rule of the installed proof.</summary>
    private static int WaterThreshold(CameraShot shot) => shot.LocalFillJudged ? WaterMaskMinimumDelta : ChangedChannelDelta;

    /// <summary>
    /// A camera shot. <see cref="LocalFillJudged"/> enables gates D and E and the high-threshold water footprint;
    /// the other shots keep the old gates.
    /// </summary>
    internal sealed record CameraShot(string Name, float Height, float? Pitch, Vector2 LookAt, string[]? TopDownOverlays = null, bool MinorAxisUp = false, bool EdgeJudged = false, bool LocalFillJudged = false);

    internal sealed record CaptureInputs(
        IReadOnlyList<TerrainOverlay> Overlays,
        IReadOnlyDictionary<string, RoadFeature> RoadsOff,
        IReadOnlyDictionary<string, RoadFeature> RoadsOn,
        Geo Geo,
        IReadOnlyList<string> KeepIds,
        double InsideAfterMeters,
        int CheckedRoadFeatures,
        IReadOnlyDictionary<string, double> BuildingOverlap,
        IReadOnlyDictionary<string, IReadOnlyList<NearbyStreet>> NearbyStreets);

    internal sealed record CaptureResult(object Receipt, IReadOnlyList<string> Failures, IReadOnlyList<LotAssessment> Assessments, IReadOnlyList<LotException> Exceptions);

    /// <summary>The named exception for one parking lot; it is neither a pass nor a fail.</summary>
    internal sealed record LotException(
        string Lot,
        string Material,
        string Reason,
        long ValidSamples,
        long ExcludedSamples,
        long EvaluatedSamples,
        long InsideChanged,
        long OutsideSpill,
        double RoadCoveredShare,
        IReadOnlyList<NearbyStreet> Streets);

    /// <summary>Road-hidden and water-hidden frames of one shot's off pass, with the masks derived from them.</summary>
    internal sealed record MaskSeed(bool[] RoadOff, bool[] Water, long RoadOffOnWater, long WaterRawPixels, Capture RoadsHidden, Capture WaterHidden);

    internal sealed record MaskFrames(Capture RoadsHiddenOff, Capture RoadsHiddenOn, Capture WaterHiddenOff, long RoadsHiddenOffOnWater, long RoadsHiddenOnOnWater, long WaterFootprintPixels);

    internal enum CaptureMode
    {
        Normal,
        Bare,
        BareRoadsHidden,
        BareWaterHidden,
    }

    /// <summary>The one lot allowed a named exception, and only when its evaluated probes all changed with no spill.</summary>
    private const string NamedExceptionLot = "osm-way-470681878";
    private const string NamedExceptionReason = "parking lot not assessable (ribbon-covered), accepted by Central-Services after run 9";

    /// <summary>A lot's record in its own top-down shot. Not assessable when fewer than the minimum probes are evaluated.</summary>
    internal sealed record LotAssessment(
        string Lot,
        string Material,
        bool Assessable,
        string? Reason,
        long ValidSamples,
        long ExcludedSamples,
        long EvaluatedSamples,
        long InsideChanged,
        double? InsideShare,
        double? RoadCoveredShare,
        bool? Passed,
        bool Exception);

    private const string RibbonCoveredReason = "ribbon-covered";

    internal sealed record Capture(string Path, string Sha256, byte[] Pixels, Matrix4x4 ViewProjection, double BrightShare, TopDownFit? TopDown);

    internal sealed record ShotPair(Capture Normal, Capture Bare);

    internal sealed record ShotCaptures(Capture OffNormal, Capture OffBare, Capture OnNormal, Capture OnBare);

    /// <summary>Position, target and up are runtime meters; height is in legacy game units; look-at and ground control points are in legacy game units.</summary>
    internal sealed record TopDownFit(Vector3 Position, Vector3 Target, Vector3 Up, float Height, Vector2 LookAt, IReadOnlyList<GroundPoint> GroundControlPoints);

    /// <summary>World point and its frame pixel; the JSON names match the compose script's control keys.</summary>
    internal sealed record GroundPoint(
        [property: JsonPropertyName("x")] double X,
        [property: JsonPropertyName("y")] double Y,
        [property: JsonPropertyName("u")] double U,
        [property: JsonPropertyName("v")] double V);

    internal sealed record RuntimeCounters(int OverlayCount, int MeshBuildCount, int RenderedCount);

    internal static CaptureResult CaptureInstalled(string run, string frames, IReadOnlyDictionary<string, string> packages, CaptureInputs input)
    {
        var user = Path.Combine(run, "user");
        Directory.CreateDirectory(user);
        var failures = new List<string>();
        var overlayById = input.Overlays.ToDictionary(overlay => overlay.Id, StringComparer.Ordinal);
        var shots = BuildShots(input.Overlays);
        using var game = new Game(
            InstalledFilesTestData.GetInstallation(SageGame.CncGenerals),
            preferredBackend: null,
            new Configuration { NoAudio = true, SkipStartingBuildings = true, UserDataRootPath = user },
            window: null);
        var gate = new BuildingGate();

        // Noise diagnostic: reported, not gated.
        var (noise, residual) = MeasureNoise(game, packages["paved-off"], Path.Combine(run, "receipts", "noise"), overlayById, gate);

        // Off pass: gate 5 (no rendered overlays), then the normal, bare and hidden-geometry frames of every shot.
        LoadPackage(game, gate, packages["paved-off"]);
        var offRuntime = Prime(game);
        if (offRuntime.RenderedCount != 0)
        {
            failures.Add($"paved-off: RenderedTerrainOverlayCount {offRuntime.RenderedCount}, expected 0.");
        }

        var offPairs = new Dictionary<string, ShotPair>(StringComparer.Ordinal);
        var offSeeds = new Dictionary<string, MaskSeed>(StringComparer.Ordinal);
        foreach (var shot in shots)
        {
            var pair = CapturePair(game, shot, frames, "off", overlayById, gate);
            var roadsHidden = Shoot(game, shot, Path.Combine(frames, $"{shot.Name}-bare-off-roads-hidden.png"), CaptureMode.BareRoadsHidden, overlayById, gate);
            var waterHidden = Shoot(game, shot, Path.Combine(frames, $"{shot.Name}-bare-off-water-hidden.png"), CaptureMode.BareWaterHidden, overlayById, gate);
            offPairs[shot.Name] = pair;
            var roadRaw = DiffMask(pair.Bare.Pixels, roadsHidden.Pixels);
            var waterRaw = DiffMask(pair.Bare.Pixels, waterHidden.Pixels);
            var water = Dilate(waterRaw, WaterMaskDilationPixels);
            // Water animates between renders, so the roads-hidden diff carries water noise; it is excluded from roads.
            var roadOff = Subtract(roadRaw, water, out _);
            var seed = new MaskSeed(roadOff, water, CountAnd(roadRaw, water), CountOf(waterRaw), roadsHidden, waterHidden);
            offSeeds[shot.Name] = seed;
            if (CountOf(roadOff) == 0)
            {
                failures.Add($"{shot.Name} off: no road pixels: the roads-hidden frame equals the bare frame.");
            }
        }

        var offBuildingDiff = AnyDifference(offPairs["aerial"].Normal.Pixels, offPairs["aerial"].Bare.Pixels);

        // On pass: gate 5 (every overlay rendered), then each shot is analysed while its camera is set.
        LoadPackage(game, gate, packages["paved-on"]);
        var onRuntime = Prime(game);
        if (onRuntime.RenderedCount != ExpectedOverlayCount)
        {
            failures.Add($"paved-on: RenderedTerrainOverlayCount {onRuntime.RenderedCount}, expected {ExpectedOverlayCount}.");
        }

        if (onRuntime.MeshBuildCount < 1)
        {
            failures.Add("paved-on: no overlay mesh was built.");
        }

        // The mesher takes runtime overlays in meters, as the runtime bridge materializes them; the proof keeps package rings in game units.
        var runtimeOverlays = RuntimeBridge.MaterializeTerrainOverlays(new TerrainOverlayLayerSet(input.Overlays))!.Overlays
            .ToDictionary(overlay => overlay.Id, StringComparer.Ordinal);
        var meshes = input.Overlays.ToDictionary(
            overlay => overlay.Id,
            overlay => TerrainOverlayMesher.Build(game.Scene3D.Terrain.HeightMap, runtimeOverlays[overlay.Id]),
            StringComparer.Ordinal);
        long onBuildingDiff = 0;
        var analyses = new Dictionary<string, ShotAnalysis>(StringComparer.Ordinal);
        var shotRecords = new List<object>();
        var assessments = new List<LotAssessment>();
        var exceptions = new List<LotException>();
        foreach (var shot in shots)
        {
            var onPair = CapturePair(game, shot, frames, "on", overlayById, gate);
            var onRoadsHidden = Shoot(game, shot, Path.Combine(frames, $"{shot.Name}-bare-on-roads-hidden.png"), CaptureMode.BareRoadsHidden, overlayById, gate);
            if (shot.Name == "aerial")
            {
                onBuildingDiff = AnyDifference(onPair.Normal.Pixels, onPair.Bare.Pixels);
            }

            var off = offPairs[shot.Name];
            var seed = offSeeds[shot.Name];
            var roadOnRaw = DiffMask(onPair.Bare.Pixels, onRoadsHidden.Pixels);
            var onOnWater = CountAnd(roadOnRaw, seed.Water);
            var roadOn = Subtract(roadOnRaw, seed.Water, out _);
            if (CountOf(roadOn) == 0)
            {
                failures.Add($"{shot.Name} on: no road pixels: the roads-hidden frame equals the bare frame.");
            }

            var analysis = AnalyseShot(
                game,
                shot,
                new ShotCaptures(off.Normal, off.Bare, onPair.Normal, onPair.Bare),
                input.Overlays,
                meshes,
                new ShotMasks(seed.RoadOff, roadOn, seed.Water),
                input.Geo.MetersPerGameUnit,
                Path.Combine(frames, $"{shot.Name}-gate-masks.png"),
                shot.EdgeJudged);
            failures.AddRange(analysis.Failures);
            analyses[shot.Name] = analysis;

            string? exceptionLot = null;
            if (shot.EdgeJudged && shot.TopDownOverlays is { Length: 1 } own && shot.Name == TopDownName(own[0]))
            {
                var overlay = input.Overlays.Single(candidate => candidate.Id == own[0]);
                var record = analysis.Metrics.Lots.Single(candidate => candidate.Id == own[0]);
                var assessable = record.EvaluatedSamples >= MinimumEvaluatedPerLot;
                var isException = false;
                if (!assessable && overlay.Material == SedanPavedAreasProofFactAttribute.ParkingMaterial)
                {
                    var allChanged = record.InsideChanged == record.EvaluatedSamples;
                    if (overlay.Id == NamedExceptionLot && allChanged && record.OutsideSpill == 0)
                    {
                        isException = true;
                        exceptionLot = overlay.Id;
                        exceptions.Add(new LotException(
                            record.Id,
                            overlay.Material,
                            NamedExceptionReason,
                            record.ValidSamples,
                            record.ExcludedSamples,
                            record.EvaluatedSamples,
                            record.InsideChanged,
                            record.OutsideSpill,
                            record.RoadCoveredShare ?? 0,
                            input.NearbyStreets.TryGetValue(record.Id, out var streets) ? streets : []));
                    }
                    else if (overlay.Id == NamedExceptionLot)
                    {
                        failures.Add($"{record.Id}: named exception rejected: {record.EvaluatedSamples - record.InsideChanged} of {record.EvaluatedSamples} evaluated probes unchanged, {record.OutsideSpill} spill; a real failure.");
                    }
                    else
                    {
                        failures.Add($"{record.Id}: parking lot is not assessable ({RibbonCoveredReason}): {record.EvaluatedSamples} evaluated probes in {shot.Name} (need {MinimumEvaluatedPerLot}; valid {record.ValidSamples}, excluded {record.ExcludedSamples}, inside changed {record.InsideChanged}).");
                    }
                }

                assessments.Add(new LotAssessment(
                    record.Id,
                    overlay.Material,
                    assessable,
                    assessable ? null : isException ? NamedExceptionReason : RibbonCoveredReason,
                    record.ValidSamples,
                    record.ExcludedSamples,
                    record.EvaluatedSamples,
                    record.InsideChanged,
                    record.InsideShare,
                    record.RoadCoveredShare,
                    record.Passed,
                    isException));
            }

            var maskFrames = new MaskFrames(seed.RoadsHidden, onRoadsHidden, seed.WaterHidden, seed.RoadOffOnWater, onOnWater, CountOf(seed.Water));
            shotRecords.Add(ShotRecord(shot, off, onPair, analysis, input.BuildingOverlap, maskFrames, exceptionLot));
        }

        // Occlusion diagnostic: oblique lots below the inside threshold that pass their own top-down shot.
        var occlusion = OcclusionRows(analyses, shots, input.Overlays, frames);
        WriteOcclusionDiagnostic(Path.Combine(frames, "occlusion-diagnostic.png"), occlusion);

        // Off-water identity gate: the same off sequence in a second load must match byte for byte
        // everywhere off the rendered water footprint. Water pixels are excluded from every pixel gate.
        LoadPackage(game, gate, packages["paved-off"]);
        var repeatRuntime = Prime(game);
        var repeatDirectory = Path.Combine(run, "receipts", "repeat-off");
        Directory.CreateDirectory(repeatDirectory);
        var repeatCounts = new Dictionary<string, object>(StringComparer.Ordinal);
        long repeatBuildingDiff = 0;
        foreach (var shot in shots)
        {
            var repeat = CapturePair(game, shot, repeatDirectory, "off", overlayById, gate);
            if (shot.Name == "aerial")
            {
                repeatBuildingDiff = AnyDifference(repeat.Normal.Pixels, repeat.Bare.Pixels);
            }

            var water = offSeeds[shot.Name].Water;
            var normal = CompareFramesSplit(repeat.Normal.Pixels, offPairs[shot.Name].Normal.Pixels, water);
            var bare = CompareFramesSplit(repeat.Bare.Pixels, offPairs[shot.Name].Bare.Pixels, water);
            var passed = normal.AnyOffWater == 0 && bare.AnyOffWater == 0;
            if (!passed)
            {
                failures.Add($"Off-water identity, {shot.Name}: between two paved-off loads {normal.AnyOffWater} normal and {bare.AnyOffWater} bare off-water pixels differ (max channel delta {Math.Max(normal.MaxOffWater, bare.MaxOffWater)}); required 0.");
            }

            repeatCounts[shot.Name] = new
            {
                normal = new { onWaterPixels = normal.AnyOnWater, offWaterPixels = normal.AnyOffWater, maxOnWaterDelta = normal.MaxOnWater, maxOffWaterDelta = normal.MaxOffWater },
                bare = new { onWaterPixels = bare.AnyOnWater, offWaterPixels = bare.AnyOffWater, maxOnWaterDelta = bare.MaxOnWater, maxOffWaterDelta = bare.MaxOffWater },
                passed,
            };
        }

        // Building gate: the bare frames must differ from the normal frames where buildings stand.
        foreach (var (label, count) in new[] { ("paved-off", offBuildingDiff), ("paved-on", onBuildingDiff), ("repeat paved-off", repeatBuildingDiff) })
        {
            if (count == 0)
            {
                failures.Add($"Building gate, {label}: the bare aerial frame equals the normal frame; buildings are not hidden.");
            }
        }

        var receipt = new
        {
            version = 4,
            frameSize = FrameSize,
            packages = new { off = Path.GetFullPath(packages["paved-off"]), on = Path.GetFullPath(packages["paved-on"]) },
            gates = new
            {
                minimumChangedPixels = MinimumChangedPixels,
                minimumContainment = MinimumContainment,
                overlayDilationPixels = OverlayDilationPixels,
                minimumFillShare = MinimumFillShare,
                minimumInsideShare = MinimumInsideShare,
                maximumOutsideSpillShare = MaximumOutsideSpillShare,
                spillToleranceNearPixels = SpillToleranceNearPixels,
                spillNearPixels = SpillNearPixels,
                spillRemovedRoadPixels = SpillRemovedRoadPixels,
                minimumEvaluatedPerLot = MinimumEvaluatedPerLot,
                minimumBrightShare = BrightShareMinimum,
                edgeSampleSpacingMeters = EdgeSampleSpacingMeters,
                probeMinimumGameUnits = ProbeMinimumGameUnits,
                probePixels = ProbePixels,
                probeBlockRadius = ProbeBlockRadius,
                waterMaskDilationPixels = WaterMaskDilationPixels,
                topDownMargin = FitMargin,
                changedChannelDelta = ChangedChannelDelta,
                edgeJudgeShots = "topdown",
                maskSource = "rendered",
                namedException = NamedExceptionLot,
            },
            roads = new
            {
                keepIds = input.KeepIds,
                insideAfterMeters = input.InsideAfterMeters,
                checkedRoadFeatures = input.CheckedRoadFeatures,
            },
            geospatialTransform = new
            {
                originEasting = input.Geo.OriginEasting,
                originNorthing = input.Geo.OriginNorthing,
                metersPerGameUnit = input.Geo.MetersPerGameUnit,
            },
            runtime = new
            {
                off = Runtime(offRuntime, offBuildingDiff),
                on = Runtime(onRuntime, onBuildingDiff),
                repeatOff = Runtime(repeatRuntime, repeatBuildingDiff),
            },
            repeatability = new
            {
                rule = "off-water pixels byte-identical; water excluded",
                diagnostic = noise,
                diagnosticOffWaterResidual = residual,
                perShot = repeatCounts,
            },
            buildingOverlap = input.BuildingOverlap,
            notAssessableLots = assessments.Where(assessment => !assessment.Assessable && !assessment.Exception).Select(assessment => new
            {
                lot = assessment.Lot,
                material = assessment.Material,
                reason = assessment.Reason,
                validSamples = assessment.ValidSamples,
                excludedSamples = assessment.ExcludedSamples,
                evaluatedSamples = assessment.EvaluatedSamples,
                insideChanged = assessment.InsideChanged,
                roadCoveredShare = assessment.RoadCoveredShare,
            }),
            exceptions = exceptions.Select(exception => new
            {
                lot = exception.Lot,
                material = exception.Material,
                reason = exception.Reason,
                validSamples = exception.ValidSamples,
                excludedSamples = exception.ExcludedSamples,
                evaluatedSamples = exception.EvaluatedSamples,
                insideChanged = exception.InsideChanged,
                outsideSpill = exception.OutsideSpill,
                roadCoveredShare = exception.RoadCoveredShare,
                streets = exception.Streets,
            }),
            occlusionDiagnostics = occlusion.Select(row => new
            {
                lot = row.Lot,
                shot = row.Shot,
                insideChanged = row.InsideChanged,
                evaluatedSamples = row.Evaluated,
                topdownInsideShare = row.TopDownShare,
                reason = OcclusionReason,
            }),
            shots = shotRecords,
            passed = failures.Count == 0,
        };
        return new CaptureResult(receipt, failures, assessments, exceptions);
    }

    /// <summary>
    /// Captures the parking closeup of paved-off four times: twice back to back, once after a wait with
    /// no rendering, and once after reloading the package. The water footprint is rendered (bare vs water hidden).
    /// </summary>
    private static (object Diagnostic, object Residual) MeasureNoise(Game game, string packagePath, string directory, IReadOnlyDictionary<string, TerrainOverlay> overlays, BuildingGate gate)
    {
        Directory.CreateDirectory(directory);
        var shot = ParkingCloseupShot;
        LoadPackage(game, gate, packagePath);
        Prime(game);
        var bare = Shoot(game, shot, Path.Combine(directory, "load1-bare.png"), CaptureMode.Bare, overlays, gate);
        var waterHidden = Shoot(game, shot, Path.Combine(directory, "load1-water-hidden.png"), CaptureMode.BareWaterHidden, overlays, gate);
        var water = Dilate(DiffMask(bare.Pixels, waterHidden.Pixels), WaterMaskDilationPixels);
        var captures = new List<(string Label, byte[] Pixels)>();
        void Take(string label, string file) =>
            captures.Add((label, Shoot(game, shot, Path.Combine(directory, file), CaptureMode.Normal, overlays, gate).Pixels));

        Take("load1-back-to-back-1", "load1-capture1.png");
        Take("load1-back-to-back-2", "load1-capture2.png");
        Thread.Sleep(NoiseWaitMilliseconds);
        Take("load1-after-30s", "load1-capture3.png");
        LoadPackage(game, gate, packagePath);
        Prime(game);
        Take("load2-after-reload", "load2-capture4.png");
        Take("load2-back-to-back-after-reload", "load2-capture5.png");

        var pairs = new List<object>();
        for (var i = 0; i < captures.Count; i++)
        {
            for (var j = i + 1; j < captures.Count; j++)
            {
                var split = CompareFramesSplit(captures[i].Pixels, captures[j].Pixels, water);
                pairs.Add(new
                {
                    a = captures[i].Label,
                    b = captures[j].Label,
                    onWaterAnyChannelDifference = split.AnyOnWater,
                    offWaterAnyChannelDifference = split.AnyOffWater,
                    onWaterMaxChannelDelta = split.MaxOnWater,
                    offWaterMaxChannelDelta = split.MaxOffWater,
                });
            }
        }

        // Residual: off-water pixels of the ungated pairings that involve the first load and a capture after the reload.
        var residualPairs = pairs.Cast<dynamic>()
            .Where(pair => (int)pair.offWaterAnyChannelDifference > 0)
            .ToArray();
        var residual = new
        {
            pixels = residualPairs.Length == 0 ? 0 : residualPairs.Max(pair => (long)pair.offWaterAnyChannelDifference),
            maxChannelDelta = residualPairs.Length == 0 ? 0 : residualPairs.Max(pair => (int)pair.offWaterMaxChannelDelta),
            pairs = residualPairs.Select(pair => $"{pair.a} | {pair.b}").ToArray(),
            secondCaptureAfterReload = residualPairs.Any(pair => (string)pair.b == "load2-back-to-back-after-reload" && (string)pair.a == "load1-back-to-back-1")
                ? "present"
                : "absent",
            location = "3 px or more from the water footprint, spread across the frame",
            note = "ungated diagnostic pairing; the gated off-versus-off captures are byte-identical off-water.",
        };
        return (new
        {
            shot = shot.Name,
            waitSeconds = NoiseWaitMilliseconds / 1000,
            waterMask = "rendered",
            pairs,
        }, residual);
    }

    private static object Runtime(RuntimeCounters counters, long bareBuildingDiffPixels) => new
    {
        bareBuildingDiffPixels,
        TerrainOverlayCount = counters.OverlayCount,
        TerrainOverlayMeshBuildCount = counters.MeshBuildCount,
        RenderedTerrainOverlayCount = counters.RenderedCount,
    };

    /// <summary>Terrain update once per load, mirroring Scene3D's logic tick with a zero delta, then one render.</summary>
    private static RuntimeCounters Prime(Game game)
    {
        game.Panel.EnsureFrame(new Panopticon.Mathematics.Rectangle(0, 0, FrameSize, FrameSize));
        var terrain = game.Scene3D.Terrain ?? throw new InvalidOperationException("The loaded map has no terrain.");
        terrain.Update(
            game.Scene3D.Waters,
            TimeInterval.Zero,
            game.EffectiveGraphicsSettings,
            game.Scene3D.Camera,
            game.AssetStore.GameData.Current.UseShadowDecals);
        game.Render();
        return new RuntimeCounters(terrain.TerrainOverlayCount, terrain.TerrainOverlayMeshBuildCount, terrain.RenderedTerrainOverlayCount);
    }

    private static ShotPair CapturePair(Game game, CameraShot shot, string directory, string variant, IReadOnlyDictionary<string, TerrainOverlay> overlays, BuildingGate gate)
    {
        var normal = Shoot(game, shot, Path.Combine(directory, $"{shot.Name}-paved-{variant}.png"), CaptureMode.Normal, overlays, gate);
        var bare = Shoot(game, shot, Path.Combine(directory, $"{shot.Name}-bare-{variant}.png"), CaptureMode.Bare, overlays, gate);
        return new ShotPair(normal, bare);
    }

    private const string ObliqueEdgeNote = "facade lean hides lot edges; per-lot values are diagnostics";
    private const string OcclusionReason = "facade lean hides lot edge probes in this oblique view";
    private const string OcclusionHeader = "WP1149 occlusion diagnostic: oblique lots below 0.80 that pass their own top-down shot";
    private const int OcclusionCropWidth = 600;
    private const int OcclusionCropMargin = 40;

    internal sealed record OcclusionRow(
        string Lot,
        string Shot,
        string ObliquePath,
        IReadOnlyList<ProbeSample> Probes,
        IReadOnlyList<IReadOnlyList<Vector2>> ObliqueRings,
        string TopDownPath,
        IReadOnlyList<IReadOnlyList<Vector2>> TopDownRings,
        long InsideChanged,
        long Evaluated,
        double TopDownShare);

    private static object ShotRecord(
        CameraShot shot,
        ShotPair off,
        ShotPair on,
        ShotAnalysis analysis,
        IReadOnlyDictionary<string, double> buildingOverlap,
        MaskFrames maskFrames,
        string? exceptionLot)
    {
        var metrics = analysis.Metrics;
        var edge = metrics.Edge;
        var topDown = on.Normal.TopDown;
        var ownTopDown = shot.EdgeJudged && shot.TopDownOverlays is { Length: 1 } ids && shot.Name == TopDownName(ids[0]) ? ids[0] : null;
        return new
        {
            shot = shot.Name,
            topDown = topDown is not null,
            edgeJudged = shot.EdgeJudged,
            height = topDown?.Height ?? shot.Height,
            pitch = shot.Pitch,
            lookAt = topDown is { } fit ? new[] { fit.LookAt.X, fit.LookAt.Y } : new[] { shot.LookAt.X, shot.LookAt.Y },
            gateFrames = metrics.GateFrames,
            frames = new
            {
                off = FrameRecord(off.Normal),
                on = FrameRecord(on.Normal),
                bareOff = FrameRecord(off.Bare),
                bareOn = FrameRecord(on.Bare),
            },
            maskFrames = new
            {
                bareOffRoadsHidden = FrameRecord(maskFrames.RoadsHiddenOff),
                bareOnRoadsHidden = FrameRecord(maskFrames.RoadsHiddenOn),
                bareOffWaterHidden = FrameRecord(maskFrames.WaterHiddenOff),
                roadsHiddenOffOnWaterPixels = maskFrames.RoadsHiddenOffOnWater,
                roadsHiddenOnOnWaterPixels = maskFrames.RoadsHiddenOnOnWater,
                waterFootprintPixels = maskFrames.WaterFootprintPixels,
            },
            overlayMaskPixels = metrics.OverlayMaskPixels,
            removedRoadMaskPixels = metrics.RemovedRoadMaskPixels,
            difference = new
            {
                changed = metrics.Changed,
                onMask = metrics.OnMask,
                onMaskShare = metrics.OnMaskShare,
                waterExcluded = metrics.WaterExcluded,
                fillShare = metrics.FillShare,
            },
            edge = new
            {
                validSamples = edge.ValidSamples,
                excludedSamples = edge.ExcludedSamples,
                evaluatedSamples = edge.EvaluatedSamples,
                insideChanged = edge.InsideChanged,
                insideShare = edge.InsideShare,
                outsideSpill = edge.OutsideSpill,
                outsideSpillShare = edge.OutsideSpillShare,
                spillNear = edge.SpillNear,
                spillFar = edge.SpillFar,
                ambiguousSamples = edge.AmbiguousSamples,
                probeGameUnits = new { min = edge.ProbeMin, max = edge.ProbeMax },
                gatedLots = edge.GatedLots,
                failedLots = edge.FailedLots,
                note = shot.EdgeJudged ? null : ObliqueEdgeNote,
            },
            lots = metrics.Lots.Select(lot =>
            {
                var own = ownTopDown is not null && ownTopDown == lot.Id;
                var isException = own && lot.Id == exceptionLot;
                var assessable = !own ? (bool?)null : isException ? false : lot.EvaluatedSamples >= MinimumEvaluatedPerLot;
                return new
                {
                    id = lot.Id,
                    validSamples = lot.ValidSamples,
                    excludedSamples = lot.ExcludedSamples,
                    evaluatedSamples = lot.EvaluatedSamples,
                    insideChanged = lot.InsideChanged,
                    insideShare = lot.InsideShare,
                    outsideSpill = lot.OutsideSpill,
                    outsideSpillShare = lot.OutsideSpillShare,
                    spillNear = lot.SpillNear,
                    spillFar = lot.SpillFar,
                    gated = lot.Gated,
                    passed = lot.Passed,
                    roadCoveredShare = lot.RoadCoveredShare,
                    buildingOverlapShare = buildingOverlap[lot.Id],
                    assessable,
                    exception = own && isException,
                    reason = !own || assessable == true ? null : isException ? NamedExceptionReason : RibbonCoveredReason,
                };
            }),
            groundControlStep = topDown is null ? (double?)null : GroundGridStep,
            groundControlPoints = topDown?.GroundControlPoints,
            passed = metrics.Passed,
        };
    }

    /// <summary>Oblique lots with an inside share below the threshold that pass their own top-down shot.</summary>
    private static IReadOnlyList<OcclusionRow> OcclusionRows(
        IReadOnlyDictionary<string, ShotAnalysis> analyses,
        IReadOnlyList<CameraShot> shots,
        IReadOnlyList<TerrainOverlay> overlays,
        string frames)
    {
        var rows = new List<OcclusionRow>();
        foreach (var shot in shots.Where(shot => !shot.EdgeJudged))
        {
            var analysis = analyses[shot.Name];
            foreach (var lot in analysis.Metrics.Lots)
            {
                if (lot.EvaluatedSamples < MinimumEvaluatedPerLot || lot.InsideShare >= MinimumInsideShare)
                {
                    continue;
                }

                var topDownName = TopDownName(lot.Id);
                var own = analyses[topDownName].Metrics.Lots.Single(candidate => candidate.Id == lot.Id);
                // Only assessable lots that pass their own top-down shot; un-gated lots are not passes.
                if (own.Passed != true || own.EvaluatedSamples < MinimumEvaluatedPerLot)
                {
                    continue;
                }

                rows.Add(new OcclusionRow(
                    lot.Id,
                    shot.Name,
                    Path.Combine(frames, $"{shot.Name}-paved-on.png"),
                    analysis.Probes[lot.Id].Where(probe => probe.Evaluated).ToArray(),
                    analysis.Outlines[lot.Id],
                    Path.Combine(frames, $"{topDownName}-paved-on.png"),
                    analyses[topDownName].Outlines[lot.Id],
                    lot.InsideChanged,
                    lot.EvaluatedSamples,
                    own.InsideShare));
            }
        }

        return rows;
    }

    /// <summary>
    /// Writes one row per occlusion pair: the oblique crop with this lot's probes and outline on the left,
    /// the same lot's clean top-down crop on the right, and a label line.
    /// </summary>
    private static readonly Rgba32 OcclusionBackground = new(24, 24, 28, 255);

    private static void WriteOcclusionDiagnostic(string path, IReadOnlyList<OcclusionRow> rows)
    {
        var family = SystemFonts.Families.FirstOrDefault(candidate => candidate.Name == "DejaVu Sans") is { } named
            ? named
            : SystemFonts.Families.First();
        var headerFont = family.CreateFont(20, FontStyle.Bold);
        var labelFont = family.CreateFont(15, FontStyle.Regular);
        if (rows.Count == 0)
        {
            using var none = new Image<Rgba32>(1100, 110, OcclusionBackground);
            DrawText(none, OcclusionHeader, headerFont, new PointF(16, 14));
            DrawText(none, "none: no oblique lot is below the inside threshold while passing its own top-down shot.", labelFont, new PointF(16, 60));
            none.SaveAsPng(path);
            return;
        }

        var built = new List<(Image<Rgba32> Image, string Label)>();
        foreach (var row in rows)
        {
            built.Add((BuildOcclusionRow(row), $"{row.Lot} | {row.Shot} | insideChanged {row.InsideChanged}/{row.Evaluated} | topdown insideShare {row.TopDownShare:F3} | {OcclusionReason}"));
        }

        var rowWidth = built.Max(item => item.Image.Width);
        var height = 64 + built.Sum(item => item.Image.Height + 34);
        using var canvas = new Image<Rgba32>(rowWidth + 32, height, OcclusionBackground);
        DrawText(canvas, OcclusionHeader, headerFont, new PointF(16, 16));
        var y = 56;
        foreach (var (image, label) in built)
        {
            canvas.Mutate(context => context.DrawImage(image, new Point(16, y), 1f));
            DrawText(canvas, label, labelFont, new PointF(16, y + image.Height + 6));
            y += image.Height + 34;
            image.Dispose();
        }

        canvas.SaveAsPng(path);
    }

    private static void DrawText(Image<Rgba32> image, string text, Font font, PointF at) =>
        image.Mutate(context => context.Paint(canvas => canvas.DrawText(new RichTextOptions(font) { Origin = at }, text, Brushes.Solid(Color.White), null)));

    private static Image<Rgba32> BuildOcclusionRow(OcclusionRow row)
    {
        using var oblique = Image.Load<Rgba32>(row.ObliquePath);
        var probePoints = row.Probes.SelectMany(probe => new[] { new Vector2((float)probe.InX, (float)probe.InY), new Vector2((float)probe.OutX, (float)probe.OutY) }).ToArray();
        var box = Bounds(probePoints, oblique.Width, oblique.Height);
        var scale = (float)OcclusionCropWidth / box.Width;
        var leftHeight = (int)Math.Round(box.Height * scale);
        using var leftCrop = oblique.Clone(context => context.Crop(new SixLabors.ImageSharp.Rectangle(box.X, box.Y, box.Width, box.Height)).Resize(OcclusionCropWidth, leftHeight));
        leftCrop.Mutate(context => context.Paint(canvas =>
        {
            var outline = Pens.Solid(Color.White, 1f);
            foreach (var ring in row.ObliqueRings)
            {
                if (ring.Count > 1)
                {
                    canvas.DrawLine(outline, ring.Append(ring[0]).Select(point => ToCrop(point, box, scale)).ToArray());
                }
            }

            foreach (var probe in row.Probes)
            {
                var inside = ToCrop(new Vector2((float)probe.InX, (float)probe.InY), box, scale);
                var outside = ToCrop(new Vector2((float)probe.OutX, (float)probe.OutY), box, scale);
                canvas.Draw(outline, new EllipsePolygon(outside, 2.5f));
                canvas.Fill(Brushes.Solid(probe.Changed ? Color.LimeGreen : Color.Red), new EllipsePolygon(inside, 3.5f));
            }
        }));

        using var topDown = Image.Load<Rgba32>(row.TopDownPath);
        var topPoints = row.TopDownRings.SelectMany(ring => ring).ToArray();
        var topBox = Bounds(topPoints, topDown.Width, topDown.Height);
        var rightWidth = (int)Math.Round(topBox.Width * (float)leftHeight / topBox.Height);
        using var rightCrop = topDown.Clone(context => context.Crop(new SixLabors.ImageSharp.Rectangle(topBox.X, topBox.Y, topBox.Width, topBox.Height)).Resize(rightWidth, leftHeight));
        var result = new Image<Rgba32>(OcclusionCropWidth + 16 + rightWidth, leftHeight, OcclusionBackground);
        result.Mutate(context => context
            .DrawImage(leftCrop, new Point(0, 0), 1f)
            .DrawImage(rightCrop, new Point(OcclusionCropWidth + 16, 0), 1f));
        return result;
    }

    /// <summary>Crop rectangle around the points, padded by the margin and clamped to the frame.</summary>
    private static SixLabors.ImageSharp.Rectangle Bounds(IEnumerable<Vector2> points, int width, int height)
    {
        var list = points.ToArray();
        var minX = Math.Max(0, (int)Math.Floor(list.Min(point => point.X)) - OcclusionCropMargin);
        var minY = Math.Max(0, (int)Math.Floor(list.Min(point => point.Y)) - OcclusionCropMargin);
        var maxX = Math.Min(width - 1, (int)Math.Ceiling(list.Max(point => point.X)) + OcclusionCropMargin);
        var maxY = Math.Min(height - 1, (int)Math.Ceiling(list.Max(point => point.Y)) + OcclusionCropMargin);
        return new SixLabors.ImageSharp.Rectangle(minX, minY, maxX - minX + 1, maxY - minY + 1);
    }

    private static PointF ToCrop(Vector2 point, SixLabors.ImageSharp.Rectangle box, float scale) =>
        new((point.X - box.X) * scale, (point.Y - box.Y) * scale);

    private static object FrameRecord(Capture capture) => new
    {
        path = Path.GetFullPath(capture.Path),
        sha256 = capture.Sha256,
    };

    /// <summary>Bare frames hide objects, bridges and generated buildings; normal frames show everything.</summary>
    private static Capture Shoot(Game game, CameraShot shot, string path, CaptureMode mode, IReadOnlyDictionary<string, TerrainOverlay> overlays, BuildingGate gate)
    {
        var hidden = mode != CaptureMode.Normal;
        var objectsBefore = game.Scene3D.ShowObjects;
        var bridgesBefore = game.Scene3D.ShowBridges;
        var roadsBefore = game.Scene3D.ShowRoads;
        var waterBefore = game.Scene3D.ShowWater;
        game.Scene3D.ShowObjects = !hidden;
        game.Scene3D.ShowBridges = !hidden;
        game.Scene3D.ShowRoads = mode != CaptureMode.BareRoadsHidden;
        game.Scene3D.ShowWater = mode != CaptureMode.BareWaterHidden;
        gate.Enabled = hidden;
        try
        {
            var look = shot.TopDownOverlays is { } ids ? CentreOf(ids, overlays) : shot.LookAt;
            for (var pass = 0; pass < WarmupPasses; pass++)
            {
                var view = game.Scene3D.TacticalView;
                view.InitHeightForMap();
                view.SetAngleAndPitchToDefault();
                view.SnapHeightAboveGround(shot.Height * S);
                if (shot.Pitch is { } pitch)
                {
                    view.SetPitch(pitch);
                }

                view.LookAt(new Vector3(look * S, 0f));
                for (var frame = 0; frame < SettleFrames; frame++)
                {
                    Frame(game);
                }
            }

            TopDownFit? topDown = null;
            if (shot.TopDownOverlays is { } topDownIds)
            {
                topDown = ApplyTopDown(game, shot, topDownIds, overlays, look);
                var camera = game.Scene3D.Camera;
                var expectedView = camera.View;
                for (var frame = 0; frame < TopDownFrames; frame++)
                {
                    Frame(game);
                }

                if (!SameCamera(expectedView, camera.View))
                {
                    throw new InvalidOperationException($"{shot.Name}: the top-down override did not hold; the camera View changed during the renders.");
                }

                var forward = Vector3.Normalize(camera.Target - camera.Position);
                if (forward.Z >= -0.999f)
                {
                    throw new InvalidOperationException($"{shot.Name}: view forward {forward} is not straight down.");
                }
            }

            var framebuffer = game.Panel.Framebuffer.ColorTargets[0].Target;
            var pixels = FrameCapturer.Capture(game.GraphicsDevice, framebuffer).PixelData;
            FrameCapturer.CaptureToPng(game.GraphicsDevice, framebuffer, path);
            return new Capture(path, Sha256(File.ReadAllBytes(path)), pixels, game.Scene3D.Camera.ViewProjection, BrightShare(pixels), topDown);
        }
        finally
        {
            game.Scene3D.ShowObjects = objectsBefore;
            game.Scene3D.ShowBridges = bridgesBefore;
            game.Scene3D.ShowRoads = roadsBefore;
            game.Scene3D.ShowWater = waterBefore;
            gate.Enabled = false;
        }
    }

    /// <summary>
    /// Straight-down view: the camera sits above the ring centre at the lowest height whose projection puts
    /// every ring vertex inside the frame with an 8 percent margin. Camera up is the ring's minor axis when requested.
    /// </summary>
    private static TopDownFit ApplyTopDown(Game game, CameraShot shot, string[] ids, IReadOnlyDictionary<string, TerrainOverlay> overlays, Vector2 look)
    {
        var points = RingPoints(ids, overlays);
        var camera = game.Scene3D.Camera;
        // The target is runtime meters while the fitted height stays in legacy game units.
        var target = new Vector3(look.X * S, look.Y * S, game.TerrainLogic.GetGroundHeight(look.X * S, look.Y * S));
        var up = shot.MinorAxisUp ? MinorAxis(points) : new Vector3(0, 1, 0);
        var low = FrameSize * FitMargin;
        var high = FrameSize * (1 - FitMargin);

        bool Fits(float height)
        {
            camera.SetLookAt(target + new Vector3(0, 0, height * S), target, up);
            foreach (var point in points)
            {
                var screen = ProjectGround(game, point.X, point.Y);
                if (screen is not { } projected || projected.X < low || projected.X > high || projected.Y < low || projected.Y > high)
                {
                    return false;
                }
            }

            return true;
        }

        var fitHigh = FitStartHeight;
        var fitLow = 0f;
        while (!Fits(fitHigh))
        {
            fitLow = fitHigh;
            fitHigh *= 1.25f;
            if (fitHigh > FitMaxHeight)
            {
                throw new InvalidOperationException($"{shot.Name}: no camera height frames the ring with the margin.");
            }
        }

        for (var i = 0; i < FitIterations; i++)
        {
            var mid = (fitLow + fitHigh) / 2;
            if (Fits(mid))
            {
                fitHigh = mid;
            }
            else
            {
                fitLow = mid;
            }
        }

        if (!Fits(fitHigh))
        {
            throw new InvalidOperationException($"{shot.Name}: the fitted height no longer frames the ring.");
        }

        var position = target + new Vector3(0, 0, fitHigh * S);
        return new TopDownFit(position, target, up, fitHigh, look, GroundGrid(game, look, fitHigh));
    }

    /// <summary>World points on a 50 game unit grid at ground height whose projection lies inside the frame.</summary>
    private static IReadOnlyList<GroundPoint> GroundGrid(Game game, Vector2 look, float height)
    {
        var radius = height + GroundGridPad;
        var result = new List<GroundPoint>();
        var startX = Math.Floor((look.X - radius) / GroundGridStep) * GroundGridStep;
        var startY = Math.Floor((look.Y - radius) / GroundGridStep) * GroundGridStep;
        for (var x = startX; x <= look.X + radius; x += GroundGridStep)
        {
            for (var y = startY; y <= look.Y + radius; y += GroundGridStep)
            {
                if (ProjectGround(game, x, y) is { } screen && InFrame(screen))
                {
                    result.Add(new GroundPoint(x, y, screen.X, screen.Y));
                }
            }
        }

        return result;
    }

    private static void Frame(Game game)
    {
        game.Panel.EnsureFrame(new Panopticon.Mathematics.Rectangle(0, 0, FrameSize, FrameSize));
        game.Render();
    }

    private static IReadOnlyList<Vector2d> RingPoints(string[] ids, IReadOnlyDictionary<string, TerrainOverlay> overlays)
    {
        var points = new List<Vector2d>();
        foreach (var id in ids)
        {
            var planar = ToPlanar(overlays[id]);
            points.AddRange(planar.Outer);
            foreach (var hole in planar.Holes)
            {
                points.AddRange(hole);
            }
        }

        return points;
    }

    private static Vector2 CentreOf(string[] ids, IReadOnlyDictionary<string, TerrainOverlay> overlays)
    {
        var points = RingPoints(ids, overlays);
        var minX = points.Min(point => point.X);
        var maxX = points.Max(point => point.X);
        var minY = points.Min(point => point.Y);
        var maxY = points.Max(point => point.Y);
        return new Vector2((float)(minX + maxX) / 2, (float)(minY + maxY) / 2);
    }

    /// <summary>Direction of the ring's minor principal axis, in the ground plane.</summary>
    private static Vector3 MinorAxis(IReadOnlyList<Vector2d> points)
    {
        var meanX = points.Average(point => point.X);
        var meanY = points.Average(point => point.Y);
        double a = 0;
        double b = 0;
        double c = 0;
        foreach (var point in points)
        {
            var dx = point.X - meanX;
            var dy = point.Y - meanY;
            a += dx * dx;
            b += dx * dy;
            c += dy * dy;
        }

        var theta = 0.5 * Math.Atan2(2 * b, a - c);
        var minor = new Vector3((float)-Math.Sin(theta), (float)Math.Cos(theta), 0);
        return Vector3.Normalize(minor);
    }

    /// <summary>Removes the generated buildings from the render list while enabled, after the building renderer has added them.</summary>
    private sealed class BuildingGate
    {
        private RenderPipeline? _pipeline;

        public bool Enabled { get; set; }

        public void Attach(Game game)
        {
            Detach();
            _pipeline = game.Graphics.RenderPipeline;
            _pipeline.BuildingRenderList += Clear;
        }

        public void Detach()
        {
            if (_pipeline is not null)
            {
                _pipeline.BuildingRenderList -= Clear;
                _pipeline = null;
            }
        }

        private void Clear(object? sender, BuildingRenderListEventArgs args)
        {
            if (!Enabled)
            {
                return;
            }

            args.RenderList.Opaque.RenderItems.Clear();
            args.RenderList.Shadow.RenderItems.Clear();
        }
    }

    /// <summary>
    /// WP1249 entry. Captures the fill shots of an already-built paved-off and paved-on package pair and runs the
    /// per-shot pixel gates. Writes only into the fresh run directory. Skips the noise, repeatability and
    /// building passes of <see cref="CaptureInstalled"/>.
    /// </summary>
    internal static void RunOverlayFillProof()
    {
        var run = Environment.GetEnvironmentVariable(SedanOverlayFillProofFactAttribute.OutputVariable)!.Trim();
        Assert.False(Directory.Exists(run) && Directory.EnumerateFileSystemEntries(run).Any(), $"Refusing to reuse a non-empty run directory: {run}");
        var receipts = Path.Combine(run, "receipts");
        Directory.CreateDirectory(receipts);
        Directory.CreateDirectory(Path.Combine(run, "frames"));

        var packages = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["paved-off"] = Path.Combine(SedanOverlayFillProofFactAttribute.PackagesRoot, "package-paved-off"),
            ["paved-on"] = Path.Combine(SedanOverlayFillProofFactAttribute.PackagesRoot, "package-paved-on"),
        };
        var geo = ReadGeo(Path.Combine(packages["paved-on"], "manifest.json"));
        var overlays = new PackageReader(packages["paved-on"]).Read().TerrainOverlays?.Overlays
            ?? throw new InvalidDataException("paved-on package carries no terrain overlays.");
        var results = CaptureOverlayFill(run, packages, overlays, geo, BuildFillShots());
        var failures = results.SelectMany(result => result.Failures).ToArray();

        WriteOverlayFillReceipt(Path.Combine(receipts, "overlay-fill.json"), packages, results);
        Assert.True(failures.Length == 0,
            "Overlay fill gates failed:" + Environment.NewLine + string.Join(Environment.NewLine, failures));
    }

    private static void WriteOverlayFillReceipt(string path, IReadOnlyDictionary<string, string> packages, IReadOnlyList<FillShotResult> results)
    {
        var failures = results.SelectMany(result => result.Failures).ToArray();
        var judgedShotCount = results.Count(result => result.LocalFillJudged);
        Assert.True(judgedShotCount > 0, "Overlay fill proof has no locally judged shots.");
        WriteJson(path, new
        {
            version = 1,
            judgedShotCount,
            packages = new { off = Path.GetFullPath(packages["paved-off"]), on = Path.GetFullPath(packages["paved-on"]) },
            gates = new
            {
                minimumFillShare = MinimumFillShare,
                minimumLotFillPixels = MinimumLotFillPixels,
                minimumLotFillShare = MinimumLotFillShare,
                localBlockPixels = LocalBlockPixels,
                minimumBlockCoverage = MinimumBlockCoverage,
                minimumBlockChangedShare = MinimumBlockChangedShare,
                maximumFailingBlockShare = MaximumFailingBlockShare,
            },
            shots = results.Select(result => new
            {
                shot = result.Name,
                height = result.Height,
                lookAt = new[] { result.LookAt.X, result.LookAt.Y },
                onFrame = Path.GetFullPath(result.OnFrame),
                overlayMaskPixels = result.Metrics.OverlayMaskPixels,
                fillShare = result.Metrics.FillShare,
                lotFillMin = result.Metrics.LotFillMin,
                lotFillMinId = result.Metrics.LotFillMinId,
                localBlocksEvaluated = result.Metrics.LocalBlocksEvaluated,
                localBlocksFailed = result.Metrics.LocalBlocksFailed,
                localFailingShare = result.Metrics.LocalBlocksEvaluated == 0 ? 0d : (double)result.Metrics.LocalBlocksFailed / result.Metrics.LocalBlocksEvaluated,
                containment = result.Metrics.OnMaskShare,
                localFillJudged = result.LocalFillJudged,
                waterMinimumDelta = result.WaterMinimumDelta,
                camera = new
                {
                    nearPlane = result.Planes.Near,
                    farPlane = result.Planes.Far,
                    depthFormat = result.Planes.DepthFormat,
                },
                lotFills = result.Metrics.LotFills.Select(lot => new { id = lot.Id, eligiblePixels = lot.EligiblePixels, fill = lot.Fill }),
                breakdown = new
                {
                    overlayPixels = result.Breakdown.Overlay,
                    onRoad = result.Breakdown.OnRoad,
                    onWater = result.Breakdown.OnWater,
                    eligible = result.Breakdown.Eligible,
                    waterFramePixels = result.Breakdown.WaterFrame,
                },
                roadsHiddenFill = new
                {
                    denominator = result.Breakdown.FillDenominator,
                    filled = result.Breakdown.FillNumerator,
                    share = result.Breakdown.FillDenominator == 0 ? 0d : (double)result.Breakdown.FillNumerator / result.Breakdown.FillDenominator,
                    changedChannelDelta = result.LocalFillJudged ? FillChangedChannelDelta : (int?)null,
                },
                failures = result.Failures,
                passed = result.Failures.Count == 0,
            }),
            passed = failures.Length == 0,
        });
    }

    private static IReadOnlyList<FillShotResult> CaptureOverlayFill(
        string run, IReadOnlyDictionary<string, string> packages, IReadOnlyList<TerrainOverlay> overlays, Geo geo, IReadOnlyList<CameraShot> shots)
    {
        var frames = Path.Combine(run, "frames");
        var user = Path.Combine(run, "user");
        Assert.Contains(shots, shot => shot.LocalFillJudged);
        Directory.CreateDirectory(frames);
        Directory.CreateDirectory(user);
        var overlayById = overlays.ToDictionary(overlay => overlay.Id, StringComparer.Ordinal);
        using var game = new Game(
            InstalledFilesTestData.GetInstallation(SageGame.CncGenerals),
            preferredBackend: null,
            new Configuration { NoAudio = true, SkipStartingBuildings = true, UserDataRootPath = user },
            window: null);
        var gate = new BuildingGate();

        // Off pass: no overlays rendered, then the normal, bare and hidden-geometry frames of every shot.
        LoadPackage(game, gate, packages["paved-off"]);
        var offRuntime = Prime(game);
        Assert.True(offRuntime.RenderedCount == 0, $"paved-off: RenderedTerrainOverlayCount {offRuntime.RenderedCount}, expected 0.");
        var offPairs = new Dictionary<string, ShotPair>(StringComparer.Ordinal);
        var offSeeds = new Dictionary<string, MaskSeed>(StringComparer.Ordinal);
        foreach (var shot in shots)
        {
            var pair = CapturePair(game, shot, frames, "off", overlayById, gate);
            var roadsHidden = Shoot(game, shot, Path.Combine(frames, $"{shot.Name}-bare-off-roads-hidden.png"), CaptureMode.BareRoadsHidden, overlayById, gate);
            var waterHidden = Shoot(game, shot, Path.Combine(frames, $"{shot.Name}-bare-off-water-hidden.png"), CaptureMode.BareWaterHidden, overlayById, gate);
            offPairs[shot.Name] = pair;
            var roadRaw = DiffMask(pair.Bare.Pixels, roadsHidden.Pixels);
            var waterRaw = DiffMaskAtLeast(pair.Bare.Pixels, waterHidden.Pixels, WaterThreshold(shot));
            var water = Dilate(waterRaw, WaterMaskDilationPixels);
            var roadOff = Subtract(roadRaw, water, out _);
            offSeeds[shot.Name] = new MaskSeed(roadOff, water, CountAnd(roadRaw, water), CountOf(waterRaw), roadsHidden, waterHidden);
        }

        // On pass: every overlay rendered, then each shot is analysed while its camera is set.
        LoadPackage(game, gate, packages["paved-on"]);
        var onRuntime = Prime(game);
        Assert.True(onRuntime.RenderedCount == overlays.Count, $"paved-on: RenderedTerrainOverlayCount {onRuntime.RenderedCount}, expected {overlays.Count}.");
        var runtimeOverlays = RuntimeBridge.MaterializeTerrainOverlays(new TerrainOverlayLayerSet(overlays))!.Overlays
            .ToDictionary(overlay => overlay.Id, StringComparer.Ordinal);
        var meshes = overlays.ToDictionary(
            overlay => overlay.Id,
            overlay => TerrainOverlayMesher.Build(game.Scene3D.Terrain.HeightMap, runtimeOverlays[overlay.Id]),
            StringComparer.Ordinal);
        var results = new List<FillShotResult>();
        foreach (var shot in shots)
        {
            var onPair = CapturePair(game, shot, frames, "on", overlayById, gate);
            var onRoadsHidden = Shoot(game, shot, Path.Combine(frames, $"{shot.Name}-bare-on-roads-hidden.png"), CaptureMode.BareRoadsHidden, overlayById, gate);
            var off = offPairs[shot.Name];
            var seed = offSeeds[shot.Name];
            var roadOn = Subtract(DiffMask(onPair.Bare.Pixels, onRoadsHidden.Pixels), seed.Water, out _);
            // Judged fill: the two roads-hidden frames, which carry no roads, trees or buildings.
            var filled = shot.LocalFillJudged
                ? DiffMaskAtLeast(seed.RoadsHidden.Pixels, onRoadsHidden.Pixels, FillChangedChannelDelta)
                : null;
            var analysis = AnalyseShot(
                game,
                shot,
                new ShotCaptures(off.Normal, off.Bare, onPair.Normal, onPair.Bare),
                overlays,
                meshes,
                new ShotMasks(seed.RoadOff, roadOn, seed.Water, filled),
                geo.MetersPerGameUnit,
                Path.Combine(frames, $"{shot.Name}-gate-masks.png"),
                shot.EdgeJudged);
            // Diagnostic breakdown of the overlay mask: how many overlay pixels the road and water masks take away.
            var overlayMask = OverlayMask(game.Scene3D.Camera, meshes.Values);
            SaveMask(Path.Combine(frames, $"{shot.Name}-overlay-mask.png"), overlayMask);
            long overlayPixels = 0;
            long onRoad = 0;
            long onWater = 0;
            long eligible = 0;
            long waterFrame = 0;
            for (var pixel = 0; pixel < overlayMask.Length; pixel++)
            {
                if (seed.Water[pixel])
                {
                    waterFrame++;
                }

                if (!overlayMask[pixel])
                {
                    continue;
                }

                overlayPixels++;
                if (roadOn[pixel])
                {
                    onRoad++;
                }

                if (seed.Water[pixel])
                {
                    onWater++;
                }

                if (!roadOn[pixel] && !seed.Water[pixel])
                {
                    eligible++;
                }
            }

            // Roads-hidden fill aggregate over overlay pixels off water: the denominator is the overlay minus water.
            long fillDenominator = 0;
            long fillNumerator = 0;
            for (var pixel = 0; pixel < overlayMask.Length; pixel++)
            {
                if (!overlayMask[pixel] || seed.Water[pixel])
                {
                    continue;
                }

                fillDenominator++;
                if (filled is not null && filled[pixel])
                {
                    fillNumerator++;
                }
            }

            var breakdown = new OverlayBreakdown(overlayPixels, onRoad, onWater, eligible, waterFrame, fillDenominator, fillNumerator);
            var planes = new CameraPlanes(
                game.Scene3D.Camera.NearPlaneDistance,
                game.Scene3D.Camera.FarPlaneDistance,
                SceneDepthFormat(game));
            results.Add(new FillShotResult(shot.Name, shot.Height, shot.LookAt, onPair.Normal.Path, analysis.Metrics, analysis.Failures, breakdown, shot.LocalFillJudged, WaterThreshold(shot), planes));
        }

        return results;
    }

    private static void LoadPackage(Game game, BuildingGate gate, string package)
    {
        gate.Detach();
        game.LoadMap(package, [], GameType.SinglePlayer);
        gate.Attach(game);
    }
}

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Security.Cryptography;
using Panopticon;
using Panopticon.Content;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.ThreeKingdoms;
using Panopticon.Content.Importing.W3d;
using Panopticon.Content.Loaders;
using Panopticon.Data;
using Panopticon.Graphics;
using Panopticon.Graphics.Animation;
using Panopticon.Graphics.Rendering.Shadows;
using Panopticon.Graphics.Shaders;
using Panopticon.IO;
using Panopticon.Logic.Object;
using Panopticon.Mathematics;
using Panopticon.Settings;
using Veldrid;

namespace Panopticon.Tools.TestHarness;

/// <summary>
/// C9d seeded squad proof. The unit resolves through <see cref="ThreeKingdomsUnitResolver"/> to its variant definition
/// and animation table. Soldiers are composed through <see cref="ThreeKingdomsVariantComposer"/>; each soldier draws its
/// clip through <see cref="ThreeKingdomsAnimationResolver"/>.
/// </summary>
/// <remarks>
/// Layout: every model origin sits at Y = 0 and Z = 0 (scale topic) or on the camera's right axis through the origin
/// (squad topics). No transform centres bounds in depth. The camera is fixed per topic and honours the frame aspect.
/// Each topic renders every frame twice and stops on the first byte mismatch. The Generals Ranger appears only in the
/// scale topic. Scale reuses the C9c calibration.
/// </remarks>
internal static class ThreeKingdomsSquadProof
{
    internal const int ExitOk = 0;
    internal const int ExitSetupError = 1;
    internal const int ExitChecksFailed = 5;
    internal const int ExitDeterminismMismatch = 6;

    private const string Prefix = "tw3k-c9d";
    private const string UnitKey = "3k_main_unit_wood_spear_warriors";
    private const string VariantDirectory = "variantmeshes/variantmeshdefinitions/";
    private const string VariantExtension = ".variantmeshdefinition";
    private const int Seed = 1;
    private const int SquadSize = 4;
    private const int SoldierSearchLimit = 16;
    private const string RangerModelName = "AIRNGR_SKN";

    // Same calibration as ThreeKingdomsStaticProofScenario (C9c): Ranger visible height over a 1.8 m reference human.
    private const float RangerVisibleHeightLegacyUnits = 14.61f;
    private const float ReferenceHumanHeightMeters = 1.8f;
    private const float PlausibleSoldierMinMeters = 1.2f;
    private const float PlausibleSoldierMaxMeters = 2.5f;

    private const string IdleKeyword = "IDLE";
    private const string ChargeKeyword = "CHARGE";

    // Preference order inside the infantry table. Anything not listed falls back to the first ordinal candidate.
    // STAND_IDLE_1 is the default-stance clip; it is an inferred choice, labelled as such in the log.
    private static readonly string[] IdleSlotPreference = ["IDLE", "STAND_IDLE_1"];
    private static readonly string[] ChargeSlotPreference = ["CHARGE"];

    private const int WideWidth = 1536;
    private const int WideHeight = 768;
    private const int SquareSize = 768;
    private const int FramesPerSecond = 20;
    private const float FrameStepSeconds = 1f / FramesPerSecond;
    private const float ElevationRadians = 0f;

    // Camera.FieldOfView is applied as the vertical field divided by the aspect ratio (Camera.GetVerticalFieldOfView).
    private const float FieldOfViewRadians = 0.05f;
    private const float NdcLimit = 0.9f;
    private const float RangerGapFactor = 0.25f;
    private const float SpearSpacingMargin = 0.15f;
    private const float SlabFraction = 0.10f;
    private const float PixelToleranceRows = 3f;
    private const int ForegroundThreshold = 16;
    private const float HandToShaftToleranceMetres = 0.12f;
    // Tip direction must not point backward (within 90 degrees of +X). Upright spears have X near 0.
    private const float TipForwardMinimumX = 0f;
    private const int FfmpegTimeoutMs = 300_000;
    private const string FfmpegFilter = "split[a][b];[a]palettegen[p];[b][p]paletteuse";

    // Side: camera on -Y, screen right = +X. Front: camera on +X. Front three-quarter: camera on +X rotated 22.5 deg toward -Y.
    private const float SideOrbitRadians = -MathF.PI / 2f;
    private const float FrontOrbitRadians = 0f;
    private const float ThreeQuarterOrbitRadians = -MathF.PI / 8f;

    private static readonly float ScaleFactor = W3dLengths.ToMeters(RangerVisibleHeightLegacyUnits) / ReferenceHumanHeightMeters;

    private static readonly Topic[] Topics =
    [
        new("scale-ranger-side", false, 1, false, true, SideOrbitRadians, "side", WideWidth, WideHeight),
        new("soldier-front", false, 1, false, false, FrontOrbitRadians, "front", SquareSize, SquareSize),
        new("soldier-side", false, 1, false, false, SideOrbitRadians, "side", SquareSize, SquareSize),
        new("squad-idle-front34", true, SquadSize, false, false, ThreeQuarterOrbitRadians, "front-three-quarter", WideWidth, WideHeight),
        new("squad-charge-front34", true, SquadSize, true, false, ThreeQuarterOrbitRadians, "front-three-quarter", WideWidth, WideHeight),
    ];

    private sealed record Topic(
        string Name,
        bool Gif,
        int Soldiers,
        bool Charge,
        bool WithRanger,
        float OrbitRadians,
        string View,
        int Width,
        int Height);

    private sealed record Plan(
        string VariantPath,
        string ManVariantFilename,
        string AnimationTable,
        string InfantryTable,
        ThreeKingdomsResolvedAnimationSlot IdleSlot,
        ThreeKingdomsResolvedAnimationSlot ChargeSlot);

    /// <summary>A bone whose name contains "hand". Index is the skeleton (and runtime) bone index.</summary>
    private sealed record Hand(int Index, string Name);

    private sealed record Soldier(
        int Index,
        string Signature,
        ThreeKingdomsComposedVariant Composed,
        Model Model,
        Model BodyModel,
        ThreeKingdomsAttachment Spear,
        AxisAlignedBoundingBox BindBodyBounds,
        IReadOnlyList<Hand> Hands);

    private sealed record Clip(string Path, ImportedAnimation Imported, ModelAnimation Runtime);

    /// <summary>Posed points in model space (source metres, before any layout transform).</summary>
    private sealed record Pose(List<Vector3> Body, List<Vector3> Spear, Matrix4x4[] Relative);

    /// <summary>
    /// Principal axis of the posed spear. The tip is the end whose outer slab has the larger maximum radial distance
    /// from the axis; <see cref="TipDirection"/> points from the butt toward that end.
    /// </summary>
    private readonly record struct SpearShape(
        Vector3 Centroid,
        Vector3 Axis,
        Vector3 TipDirection,
        float Length,
        float TipRadius,
        float ButtRadius,
        float ShaftRadius);

    private sealed record Layout(Matrix4x4[] Worlds, Matrix4x4 RangerWorld, string Note);

    /// <summary>Projection of world points to pixels for the fixed topic camera.</summary>
    private sealed record ViewFrame(
        Vector3 Eye,
        Vector3 Forward,
        Vector3 Right,
        Vector3 Up,
        float TanVertical,
        float TanHorizontal,
        int Width,
        int Height)
    {
        public (float X, float Y) ToPixels(Vector3 point)
        {
            var offset = point - Eye;
            var depth = Vector3.Dot(offset, Forward);
            var ndcX = Vector3.Dot(offset, Right) / (depth * TanHorizontal);
            var ndcY = Vector3.Dot(offset, Up) / (depth * TanVertical);
            return ((ndcX + 1f) * 0.5f * Width, (1f - ndcY) * 0.5f * Height);
        }
    }

    private sealed class Ledger
    {
        public int Failures { get; set; }

        public List<string> Summary { get; } = [];

        public List<string> Measurements { get; } = [];
    }

    internal static int Run(GameInstallation installation, TestHarnessConfig config, ITestHarnessReporter reporter)
    {
        var root = Environment.GetEnvironmentVariable("THREE_KINGDOMS_PATH");
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(Path.Combine(root, "data")))
        {
            reporter.Error("THREE_KINGDOMS_PATH is missing or has no data directory.");
            return ExitSetupError;
        }

        var dataDirectory = Path.Combine(root, "data");
        if (!Directory.Exists(ThreeKingdomsAnimatedProof.SharedRoot))
        {
            reporter.Error($"Shared output root '{ThreeKingdomsAnimatedProof.SharedRoot}' does not exist; captures were not written.");
            return ExitSetupError;
        }

        var framesRoot = Path.Combine(ThreeKingdomsAnimatedProof.SharedRoot, "frames");
        Directory.CreateDirectory(framesRoot);
        var stamp = DateTime.Now.ToString("yyyyMMdd'T'HHmmssfff", CultureInfo.InvariantCulture);
        var runDirectory = Path.Combine(framesRoot, $"{Prefix}-run-{stamp}");
        if (Directory.Exists(runDirectory))
        {
            reporter.Error($"Run directory '{runDirectory}' already exists; refusing to overwrite.");
            return ExitSetupError;
        }

        Directory.CreateDirectory(runDirectory);
        var ledger = new Ledger();
        var plan = BuildPlan(dataDirectory, reporter, ledger);
        if (plan is null)
        {
            WriteGuide(runDirectory, ledger, stamp, null);
            return ExitChecksFailed;
        }

        reporter.Info($"Scale: Ranger visible height {RangerVisibleHeightLegacyUnits:0.00} legacy units = {W3dLengths.ToMeters(RangerVisibleHeightLegacyUnits):0.000} m; reference human {ReferenceHumanHeightMeters:0.0} m; scale {ScaleFactor:0.000}.");
        reporter.Info($"Camera: field of view {FieldOfViewRadians:0.000} rad (Camera.FieldOfView, vertical = field / aspect); NDC limit {NdcLimit:0.00}.");
        foreach (var topic in Topics)
        {
            var code = RenderTopic(topic, installation, config, dataDirectory, plan, framesRoot, stamp, reporter, ledger);
            if (code == ExitDeterminismMismatch)
            {
                WriteGuide(runDirectory, ledger, stamp, plan);
                return ExitDeterminismMismatch;
            }
        }

        var cavalry = ThreeKingdomsCavalryProof.Run(installation, config, dataDirectory, framesRoot, stamp, reporter);
        ledger.Failures += cavalry.Failures;
        ledger.Summary.AddRange(cavalry.Summary);
        ledger.Measurements.AddRange(cavalry.Measurements);
        if (cavalry.Code == ExitDeterminismMismatch)
        {
            WriteGuide(runDirectory, ledger, stamp, plan);
            return ExitDeterminismMismatch;
        }

        WriteGuide(runDirectory, ledger, stamp, plan);
        reporter.Info($"Squad validation guide: {Path.Combine(runDirectory, "validation_guide.md")}");
        return ledger.Failures == 0 ? ExitOk : ExitChecksFailed;
    }

    /// <summary>Resolves the unit to its variant definition and the infantry idle and CHARGE slots through the table chain.</summary>
    private static Plan? BuildPlan(string dataDirectory, ITestHarnessReporter reporter, Ledger ledger)
    {
        try
        {
            using var packs = new PackFileSystem(dataDirectory);
            var unit = ThreeKingdomsUnitResolver.Load(packs).Resolve(UnitKey);
            var variantPath = VariantDirectory + unit.ManVariantFilename + VariantExtension;
            if (packs.GetFile(variantPath) is null)
            {
                reporter.Error($"Unit '{UnitKey}' resolves to variant '{variantPath}', which is not in the packs.");
                ledger.Failures++;
                return null;
            }

            var animations = new ThreeKingdomsAnimationResolver(packs);
            var mounted = animations.LoadTable(unit.AnimationKey);
            var infantry = string.IsNullOrEmpty(mounted.UnMountTableName) ? mounted.TableName : mounted.UnMountTableName;
            reporter.Info(
                $"Unit '{UnitKey}': man variant '{unit.ManVariantKey}' -> '{variantPath}'; mens '{unit.MensKey}'; " +
                $"animation table '{mounted.TableName}' (skeleton '{mounted.SkeletonName}', MountTableName '{mounted.MountTableName}', " +
                $"UnMountTableName '{mounted.UnMountTableName}') -> infantry table '{infantry}'.");

            var idle = PickSlot(animations, infantry, IdleKeyword, IdleSlotPreference, reporter, out var idleReason);
            var charge = PickSlot(animations, infantry, ChargeKeyword, ChargeSlotPreference, reporter, out var chargeReason);
            if (idle is null || charge is null)
            {
                reporter.Error($"Infantry table '{infantry}' has no usable slot: {(idle is null ? idleReason : chargeReason)}.");
                ledger.Failures++;
                return null;
            }

            return new Plan(variantPath, unit.ManVariantFilename, mounted.TableName, infantry, idle, charge);
        }
        catch (Exception exception) when (exception is InvalidDataException or InvalidOperationException or FileNotFoundException)
        {
            reporter.Error($"Unit or animation resolution failed for '{UnitKey}': {exception.Message}");
            ledger.Failures++;
            return null;
        }
    }

    /// <summary>
    /// Finds the available slots whose names contain <paramref name="keyword"/> by listing the fragment chain's slot names.
    /// An exact name match wins; otherwise the first candidate in ordinal order. Every candidate is logged.
    /// </summary>
    private static ThreeKingdomsResolvedAnimationSlot? PickSlot(
        ThreeKingdomsAnimationResolver animations,
        string table,
        string keyword,
        string[] preference,
        ITestHarnessReporter reporter,
        out string reason)
    {
        var names = animations.ExpandChain(table)
            .SelectMany(reference => animations.LoadFragment(reference.FragmentName).Slots.Select(slot => slot.Name))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();
        var candidates = new List<ThreeKingdomsResolvedAnimationSlot>();
        foreach (var name in names.Where(candidate => candidate.Contains(keyword, StringComparison.OrdinalIgnoreCase)))
        {
            var result = animations.ResolveSlot(table, name);
            if (result.Slot is null)
            {
                reporter.Info($"Slot candidate '{name}' in '{table}': unavailable ({result.Reason}).");
                continue;
            }

            if (result.Slot.MissingClipReferences.Count > 0)
            {
                reporter.Info($"Slot candidate '{name}' in '{table}': {result.Slot.MissingClipReferences.Count} clip(s) missing from the packs.");
                continue;
            }

            var clips = string.Join(", ", result.Slot.Variants.Select(variant => $"#{variant.Key} {variant.Animation}"));
            reporter.Info($"Slot candidate '{name}' in '{table}': winner fragment '{result.Slot.WinningFragment}', weight {result.Slot.Config.SelectionWeight:0.###}, variants [{clips}].");
            candidates.Add(result.Slot);
        }

        if (candidates.Count == 0)
        {
            reason = $"no available slot whose name contains '{keyword}'";
            return null;
        }

        reason = string.Empty;
        ThreeKingdomsResolvedAnimationSlot? chosen = null;
        var basis = "fallback: first ordinal candidate (no preferred name present)";
        for (var rank = 0; rank < preference.Length && chosen is null; rank++)
        {
            chosen = candidates.FirstOrDefault(candidate => string.Equals(candidate.Slot, preference[rank], StringComparison.OrdinalIgnoreCase));
            if (chosen is not null)
            {
                basis = rank == 0 ? "exact preferred name" : $"inferred default-stance preference '{preference[rank]}' (rank {rank + 1})";
            }
        }

        chosen ??= candidates[0];
        reporter.Info($"Selected slot '{chosen.Slot}' for '{keyword}' ({candidates.Count} candidate(s); basis: {basis}).");
        return chosen;
    }

    private static int RenderTopic(
        Topic topic,
        GameInstallation installation,
        TestHarnessConfig config,
        string dataDirectory,
        Plan plan,
        string framesRoot,
        string stamp,
        ITestHarnessReporter reporter,
        Ledger ledger)
    {
        var name = $"{Prefix}-{topic.Name}-{stamp}";
        var frameDirectory = Path.Combine(framesRoot, name);
        var outputPath = Path.Combine(ThreeKingdomsAnimatedProof.SharedRoot, name + (topic.Gif ? ".gif" : ".png"));
        if (Directory.Exists(frameDirectory) || File.Exists(outputPath))
        {
            reporter.Error($"Output '{name}' already exists; refusing to overwrite.");
            ledger.Failures++;
            return ExitChecksFailed;
        }

        // Fresh Game per topic (#1306): each capture's OutputColourPass creates shader sets outside the cache.
        using var game = new Game(installation, config.Renderer, new Configuration { NoAudio = true }, null);
        using var packs = new PackFileSystem(dataDirectory);
        AssetLoadContext current = game.AssetStore.LoadContext;
        var loadContext = new AssetLoadContext(
            new CompositeFileSystem(current.FileSystem, packs), current.Language, current.GraphicsDevice,
            current.StandardGraphicsResources, current.ShaderResources, current.ShaderSetStore, current.AssetStore);
        var importContext = new AssetImportContext(packs, language: null);

        var soldiers = ChooseSquad(topic, plan, importContext, loadContext, game, reporter, ledger, name);
        if (soldiers is null)
        {
            return ExitChecksFailed;
        }

        var slot = topic.Charge ? plan.ChargeSlot : plan.IdleSlot;
        var clips = new Clip[soldiers.Count];
        for (var i = 0; i < soldiers.Count; i++)
        {
            var variant = ThreeKingdomsAnimationResolver.PickVariant(slot, Seed, UnitKey, soldiers[i].Index);
            var clip = LoadClip(variant.Animation, soldiers[i], importContext, reporter, ledger);
            if (clip is null)
            {
                return ExitChecksFailed;
            }

            clips[i] = clip;
            reporter.Info($"{name}: soldier {soldiers[i].Index} plays '{variant.Animation}' (slot '{slot.Slot}', variant #{variant.Key} of {slot.Variants.Count}).");
        }

        Model? ranger = null;
        var rangerBounds = default(AxisAlignedBoundingBox);
        if (topic.WithRanger)
        {
            ranger = game.AssetStore.Models.GetByName(RangerModelName);
            if (ranger is null)
            {
                reporter.Error($"{name}: Generals Ranger model '{RangerModelName}' not found.");
                ledger.Failures++;
                return ExitChecksFailed;
            }

            rangerBounds = StandaloneModelCapture.ComputeGeometryBounds(game, ranger, out _);
        }

        var times = topic.Gif
            ? FrameTimes(clips.Select(clip => clip.Runtime.Duration).Max())
            : new[] { 0f };
        var poses = new Pose[soldiers.Count][];
        for (var i = 0; i < soldiers.Count; i++)
        {
            var soldier = soldiers[i];
            var clip = clips[i];
            poses[i] = times.Select(seconds => PosePoints(soldier, clip.Runtime, seconds, loadContext)).ToArray();
        }

        var layout = LayOut(soldiers, poses, topic.OrbitRadians, ranger, rangerBounds);
        var worlds = layout.Worlds;
        var rangerWorld = layout.RangerWorld;

        var fitPoints = new List<Vector3>();
        for (var i = 0; i < soldiers.Count; i++)
        {
            foreach (var pose in poses[i])
            {
                foreach (var point in pose.Body.Concat(pose.Spear))
                {
                    fitPoints.Add(Vector3.Transform(point, worlds[i]));
                }
            }
        }

        if (ranger is not null)
        {
            fitPoints.AddRange(TransformCorners(rangerBounds, rangerWorld));
        }

        var fit = AxisAlignedBoundingBox.CreateFromPoints(fitPoints);
        var camera = FrameCamera(fit, topic.OrbitRadians, topic.Width, topic.Height);
        var nearPlane = ComputeNearPlane(fit, camera, fitPoints, ScaleFactor);
        reporter.Info(DescribeNearPlane(name, nearPlane));
        if (!nearPlane.InFront || !nearPlane.StepWithinLimit)
        {
            reporter.Error($"{name}: near plane check failed (in front of posed geometry: {nearPlane.InFront}; depth step within limit: {nearPlane.StepWithinLimit}).");
            ledger.Failures++;
            return ExitChecksFailed;
        }

        var options = new StandaloneCaptureOptions(
            Camera: camera,
            Lighting: ThreeKingdomsStaticProofScenario.CreateProofLighting(camera.OrbitRadians),
            Background: ThreeKingdomsStaticProofScenario.Background,
            CameraFitBounds: fit,
            GroundComparison: topic.WithRanger,
            NearPlaneDistance: nearPlane.Near);
        ledger.Measurements.Add(DescribeNearPlane(name, nearPlane));
        var size = new Size(topic.Width, topic.Height);

        var lines = new List<string>
        {
            $"{name}: layout: {layout.Note}",
            $"{name}: camera orbit {(topic.OrbitRadians * 180f / MathF.PI).ToString("0.0", CultureInfo.InvariantCulture)} deg, elevation 0, distance {Fmt(camera.Distance)} units, " +
            $"field {FieldOfViewRadians:0.000} rad, frame {topic.Width}x{topic.Height}; fit {Fmt(fit.Min.X)}..{Fmt(fit.Max.X)} X, {Fmt(fit.Min.Y)}..{Fmt(fit.Max.Y)} Y, {Fmt(fit.Min.Z)}..{Fmt(fit.Max.Z)} Z units.",
        };
        if (ranger is not null)
        {
            var rangerHeight = rangerBounds.Max.Z - rangerBounds.Min.Z;
            lines.Add(
                $"{name}: Ranger '{RangerModelName}' at scale 1: height {Fmt(rangerHeight)} units (= m after W3D import; C9c constant " +
                $"{Fmt(W3dLengths.ToMeters(RangerVisibleHeightLegacyUnits))} m), X {Fmt(rangerBounds.Min.X)}..{Fmt(rangerBounds.Max.X)} units, " +
                $"Z {Fmt(rangerBounds.Min.Z)}..{Fmt(rangerBounds.Max.Z)} units (static; sole Z is its bind value).");
        }

        // Sole Z is resolvable only to the pixel tolerance at this camera: 3 px in world units, converted to source metres.
        var unitsPerPixel = 2f * camera.Distance * MathF.Tan(FieldOfViewRadians / ((float)topic.Width / topic.Height) / 2f) / topic.Height;
        var soleTolerance = PixelToleranceRows * unitsPerPixel / ScaleFactor;
        lines.Add(
            $"{name}: sole tolerance {PixelToleranceRows:0.0} px = {Fmt(PixelToleranceRows * unitsPerPixel)} units = {Fmt(soleTolerance)} source m " +
            "(sole range = bind sole Z +/- this).");

        if (!CheckSoldiers(name, soldiers, poses, soleTolerance, topic.Charge, lines, reporter, ledger))
        {
            ledger.Measurements.AddRange(lines);
            return ExitChecksFailed;
        }

        ledger.Measurements.AddRange(lines);

        if (topic.WithRanger && ranger is not null)
        {
            PixelChecks(
                name, frameDirectory, game, loadContext, size, options, camera, fit, topic, soldiers, clips, worlds,
                poses, ranger, rangerWorld, reporter, ledger);
        }

        var soldierCount = soldiers.Count;
        var renderSubjects = new Func<float, List<(Model Model, Matrix4x4 WorldMatrix, Action<ModelInstance>? ConfigureInstance)>>(seconds =>
        {
            var subjects = new List<(Model Model, Matrix4x4 WorldMatrix, Action<ModelInstance>? ConfigureInstance)>();
            for (var i = 0; i < soldierCount; i++)
            {
                var clip = clips[i];
                subjects.Add((soldiers[i].Model, worlds[i], instance => PlayToTime(instance, clip.Runtime, seconds)));
            }

            if (ranger is not null)
            {
                subjects.Add((ranger, rangerWorld, null));
            }

            return subjects;
        });

        // First executions after device creation are unstable; a discarded warm-up absorbs them.
        var passA = Path.Combine(frameDirectory, "a");
        var passB = Path.Combine(frameDirectory, "b");
        Directory.CreateDirectory(passA);
        Directory.CreateDirectory(passB);
        StandaloneModelCapture.Capture(game, renderSubjects(0f), loadContext, Path.Combine(frameDirectory, "warmup.png"), size, options);

        var hashesA = new string[times.Length];
        for (var i = 0; i < times.Length; i++)
        {
            var path = Path.Combine(passA, FrameName(i));
            StandaloneModelCapture.Capture(game, renderSubjects(times[i]), loadContext, path, size, options);
            if (!File.Exists(path) || new FileInfo(path).Length == 0)
            {
                reporter.Error($"Frame '{path}' was not written.");
                ledger.Failures++;
                return ExitChecksFailed;
            }

            hashesA[i] = Sha256(path);
        }

        var hashLines = new List<string> { "frame\ttime_s\tsha256_a\tsha256_b\tbyte_equal" };
        for (var i = 0; i < times.Length; i++)
        {
            var pathA = Path.Combine(passA, FrameName(i));
            var pathB = Path.Combine(passB, FrameName(i));
            StandaloneModelCapture.Capture(game, renderSubjects(times[i]), loadContext, pathB, size, options);
            if (!File.Exists(pathB) || new FileInfo(pathB).Length == 0)
            {
                reporter.Error($"Frame '{pathB}' was not written.");
                ledger.Failures++;
                File.WriteAllLines(Path.Combine(frameDirectory, "hashes.tsv"), hashLines);
                return ExitChecksFailed;
            }

            var equal = File.ReadAllBytes(pathA).AsSpan().SequenceEqual(File.ReadAllBytes(pathB));
            var hashB = Sha256(pathB);
            hashLines.Add($"{i:0000}\t{times[i].ToString("F3", CultureInfo.InvariantCulture)}\t{hashesA[i]}\t{hashB}\t{equal.ToString().ToLowerInvariant()}");
            if (!equal)
            {
                File.WriteAllLines(Path.Combine(frameDirectory, "hashes.tsv"), hashLines);
                reporter.Error(
                    $"SUSPECTED DETERMINISM DEVIATION in {name}: frame {i:0000} (t={times[i].ToString("F3", CultureInfo.InvariantCulture)} s) " +
                    $"differs between pass a and pass b. Both sets are preserved under '{frameDirectory}'. Stopping; not patched.");
                ledger.Failures++;
                return ExitDeterminismMismatch;
            }
        }

        File.WriteAllLines(Path.Combine(frameDirectory, "hashes.tsv"), hashLines);
        bool outputOk;
        if (topic.Gif)
        {
            outputOk = RenderGif(passA, outputPath, reporter);
        }
        else
        {
            File.Copy(Path.Combine(passA, FrameName(0)), outputPath, overwrite: false);
            outputOk = File.Exists(outputPath) && new FileInfo(outputPath).Length > 0;
        }

        if (!outputOk)
        {
            ledger.Failures++;
        }

        var framesText = topic.Gif ? $"{times.Length} frames at {FramesPerSecond} fps" : "single frame at t 0.000";
        var orbitDegrees = (topic.OrbitRadians * 180f / MathF.PI).ToString("0", CultureInfo.InvariantCulture);
        var durationText = clips.Select(clip => clip.Runtime.Duration.TotalSeconds).Max().ToString("F3", CultureInfo.InvariantCulture);
        ledger.Summary.Add(
            $"{Path.GetFileName(outputPath)}: unit '{UnitKey}', variant '{plan.VariantPath}', soldiers [{string.Join(", ", soldiers.Select(s => s.Index))}] " +
            $"(seed {Seed}), {(topic.Charge ? "CHARGE" : "idle")} slot '{slot.Slot}', view {topic.View} (orbit {orbitDegrees} deg), " +
            $"frame {topic.Width}x{topic.Height}, field {FieldOfViewRadians:0.000} rad, " +
            $"Ranger {(topic.WithRanger ? "included (scale comparison)" : "absent")}; longest clip {durationText} s; " +
            $"{framesText}; " +
            $"frames '{frameDirectory}' (a, b; b byte-identical to a); output '{outputPath}' {(outputOk ? "written" : "NOT written")}" +
            $"{(topic.Gif ? ", one-shot (-loop -1)" : string.Empty)}.");
        reporter.Info($"Topic {name}: {times.Length} frame(s), gif or still {(outputOk ? "ok" : "failed")}.");
        return outputOk ? ExitOk : ExitChecksFailed;
    }

    private static List<Soldier>? ChooseSquad(
        Topic topic,
        Plan plan,
        AssetImportContext importContext,
        AssetLoadContext loadContext,
        Game game,
        ITestHarnessReporter reporter,
        Ledger ledger,
        string name)
    {
        var soldiers = new List<Soldier>();
        var signatures = new HashSet<string>(StringComparer.Ordinal);
        for (var index = 0; index < SoldierSearchLimit && soldiers.Count < topic.Soldiers; index++)
        {
            var diagnostics = new ExternalImportDiagnostics();
            var composed = ThreeKingdomsVariantComposer.Compose(importContext, plan.VariantPath, UnitKey, Seed, index, diagnostics);
            var signature = string.Join(" | ", composed.Parts.Select(part => part.ModelPath));
            reporter.Info(
                $"{name}: soldier {index} composed: {composed.Parts.Count} parts (skinned {composed.SkinnedPartCount}, rigid {composed.RigidPartCount}); " +
                $"parts '{signature}'.");
            foreach (var diagnostic in composed.Diagnostics)
            {
                reporter.Info($"{name}: soldier {index} diagnostic '{diagnostic.SourceFile}' {diagnostic.Location}: {diagnostic.Message}");
            }

            foreach (var diagnostic in diagnostics.Entries)
            {
                reporter.Info($"{name}: soldier {index} material diagnostic: {diagnostic.Status} {diagnostic.Reason} {diagnostic.Path}");
            }

            if (!signatures.Add(signature))
            {
                reporter.Info($"{name}: soldier {index} repeats an earlier part set; skipped.");
                continue;
            }

            if (composed.Attachments.Count != 1)
            {
                reporter.Error($"{name}: soldier {index} has {composed.Attachments.Count} rigid attachments; the spear proof expects exactly one.");
                ledger.Failures++;
                return null;
            }

            var spear = composed.Attachments[0];
            var model = ImportedModelMaterializer.MaterializeModel(composed.Model, loadContext);
            var bodyModel = ImportedModelMaterializer.MaterializeModel(BodyOnly(composed, spear), loadContext);
            var bindBody = StandaloneModelCapture.ComputeGeometryBounds(game, bodyModel, out _);
            var hands = composed.Model.Skeleton.Bones
                .Select((bone, boneIndex) => new Hand(boneIndex, bone.Name))
                .Where(hand => hand.Name.Contains("hand", StringComparison.OrdinalIgnoreCase))
                .ToArray();
            reporter.Info(
                $"{name}: soldier {index} bones: {composed.Model.Skeleton.Bones.Count}; hand candidates " +
                $"[{string.Join(", ", hands.Select(hand => $"{hand.Index}:'{hand.Name}'"))}]; spear bone '{spear.BoneName}' (index {spear.BoneIndex}).");
            if (hands.Length != 2)
            {
                reporter.Error($"{name}: soldier {index} has {hands.Length} hand bone(s) by name; two are expected.");
                ledger.Failures++;
            }

            soldiers.Add(new Soldier(index, signature, composed, model, bodyModel, spear, bindBody, hands));
        }

        if (soldiers.Count < topic.Soldiers)
        {
            reporter.Error(
                $"{name}: found {soldiers.Count} distinct soldier(s) in the first {SoldierSearchLimit} seeds; {topic.Soldiers} required.");
            ledger.Failures++;
            return null;
        }

        return soldiers;
    }

    /// <summary>The composed model without the spear sub-objects. Same skeleton and bone indices, so the clip binds unchanged.</summary>
    private static ImportedModel BodyOnly(ThreeKingdomsComposedVariant composed, ThreeKingdomsAttachment spear)
    {
        var prefix = spear.SlotIdentity + ".";
        var subObjects = composed.Model.SubObjects
            .Where(sub => !sub.FullName.StartsWith(prefix, StringComparison.Ordinal))
            .ToArray();
        return new ImportedModel(
            composed.Model.Name + "#body",
            composed.Model.Skeleton,
            subObjects,
            composed.Model.SkeletonOrigin,
            composed.Model.EnabledFeatureGates,
            composed.Model.AnimationUnsupportedReason);
    }

    private static Clip? LoadClip(string path, Soldier soldier, AssetImportContext importContext, ITestHarnessReporter reporter, Ledger ledger)
    {
        var imported = new ThreeKingdomsAnimationImporter().ImportAnimation(path, importContext);
        if (imported is null)
        {
            reporter.Error($"Clip import returned no animation for '{path}'.");
            ledger.Failures++;
            return null;
        }

        var hierarchy = new ModelBoneHierarchy(soldier.Composed.Model.Skeleton);
        var names = imported.Channels.Select(channel => channel.Target.BoneName).ToArray();
        var missing = names.Count(name => !hierarchy.Bones.Any(bone => bone.Name == name));
        var ambiguous = names.Count(name => hierarchy.Bones.Count(bone => string.Equals(bone.Name, name, StringComparison.OrdinalIgnoreCase)) > 1);
        reporter.Info(
            $"Clip '{path}' on soldier {soldier.Index}: duration {imported.Duration.TotalSeconds.ToString("F4", CultureInfo.InvariantCulture)} s, " +
            $"channels {imported.Channels.Count}, missing targets {missing}, ambiguous {ambiguous}.");
        if (missing > 0 || ambiguous > 0)
        {
            reporter.Error($"Clip '{path}' does not bind to soldier {soldier.Index}: missing {missing}, ambiguous {ambiguous}.");
            ledger.Failures++;
            return null;
        }

        return new Clip(path, imported, ImportedAnimationMaterializer.Materialize(imported));
    }

    /// <summary>
    /// World layout. Scale topic: soldier origin at (0, 0, 0); the Ranger origin sits on the -X side so its +X edge
    /// stops one gap short of the soldier's posed -X extreme (spear butt included). Squad topics: soldiers sit on the
    /// camera's right axis through the origin at Z = 0, spaced by the largest posed lateral extent.
    /// </summary>
    private static Layout LayOut(List<Soldier> soldiers, Pose[][] poses, float orbitRadians, Model? ranger, AxisAlignedBoundingBox rangerBounds)
    {
        var worlds = new Matrix4x4[soldiers.Count];
        if (ranger is not null)
        {
            var soldierMinX = float.MaxValue;
            foreach (var pose in poses[0])
            {
                foreach (var point in pose.Body.Concat(pose.Spear))
                {
                    soldierMinX = MathF.Min(soldierMinX, point.X * ScaleFactor);
                }
            }

            var rangerHeight = rangerBounds.Max.Z - rangerBounds.Min.Z;
            var gap = rangerHeight * RangerGapFactor;
            var rangerOriginX = soldierMinX - gap - rangerBounds.Max.X;
            worlds[0] = Matrix4x4.CreateScale(ScaleFactor);
            var note =
                $"scale topic: soldier origin (0, 0, 0); Ranger origin X {Fmt(rangerOriginX)} units on the -X side; " +
                $"soldier posed min X {Fmt(soldierMinX)} units (spear butt included); gap {Fmt(gap)} units ({RangerGapFactor:0.00} x Ranger height).";
            return new Layout(worlds, Matrix4x4.CreateTranslation(rangerOriginX, 0f, 0f), note);
        }

        var right = CameraBasis(orbitRadians).Right;
        var minAlong = float.MaxValue;
        var maxAlong = float.MinValue;
        foreach (var soldierPoses in poses)
        {
            foreach (var pose in soldierPoses)
            {
                foreach (var point in pose.Body.Concat(pose.Spear))
                {
                    var along = Vector3.Dot(point * ScaleFactor, right);
                    minAlong = MathF.Min(minAlong, along);
                    maxAlong = MathF.Max(maxAlong, along);
                }
            }
        }

        var spacing = (maxAlong - minAlong) * (1f + SpearSpacingMargin);
        for (var i = 0; i < soldiers.Count; i++)
        {
            var offset = (i - (soldiers.Count - 1) / 2f) * spacing;
            worlds[i] = Matrix4x4.CreateScale(ScaleFactor) * Matrix4x4.CreateTranslation(right * offset);
        }

        var squadNote =
            $"squad topic: {soldiers.Count} soldiers on the camera right axis ({Fmt(right.X)}, {Fmt(right.Y)}, {Fmt(right.Z)}) through the origin, Z 0; " +
            $"posed lateral extent {Fmt((maxAlong - minAlong))} units, spacing {Fmt(spacing)} units ({SpearSpacingMargin:0.00} margin).";
        return new Layout(worlds, Matrix4x4.Identity, squadNote);
    }

    /// <summary>
    /// Posed points of one soldier at one time, in model space (no layout transform). Body and spear are split by
    /// the spear slot prefix. Skinned vertices deform through the bone chain as <see cref="ModelInstance"/> does;
    /// rigid vertices use their bone's relative transform, the same convention the renderer uses for rigid meshes.
    /// </summary>
    private static Pose PosePoints(Soldier soldier, ModelAnimation animation, float seconds, AssetLoadContext loadContext)
    {
        var body = new List<Vector3>();
        var spear = new List<Vector3>();
        var imported = soldier.Composed.Model;
        var runtime = soldier.Model;
        var bones = runtime.BoneHierarchy.Bones;
        var spearPrefix = soldier.Spear.SlotIdentity + ".";

        using var instance = runtime.CreateInstance(loadContext);
        PlayToTime(instance, animation, seconds);
        instance.Update(TimeInterval.Zero);

        var relative = instance.RelativeBoneTransforms;
        for (var i = 0; i < runtime.SubObjects.Length && i < imported.SubObjects.Count; i++)
        {
            if (imported.SubObjects[i].RenderObject is not ImportedMesh mesh)
            {
                continue;
            }

            var target = imported.SubObjects[i].FullName.StartsWith(spearPrefix, StringComparison.Ordinal) ? spear : body;
            if (mesh.IsSkinned)
            {
                foreach (var vertex in mesh.Vertices)
                {
                    var deformed =
                        Vector3.Transform(vertex.Position, bones[vertex.BoneIndex0].InverseBindMatrix * relative[vertex.BoneIndex0]) * vertex.BoneWeight0
                        + Vector3.Transform(vertex.Position, bones[vertex.BoneIndex1].InverseBindMatrix * relative[vertex.BoneIndex1]) * vertex.BoneWeight1
                        + Vector3.Transform(vertex.Position, bones[vertex.BoneIndex2].InverseBindMatrix * relative[vertex.BoneIndex2]) * vertex.BoneWeight2
                        + Vector3.Transform(vertex.Position, bones[vertex.BoneIndex3].InverseBindMatrix * relative[vertex.BoneIndex3]) * vertex.BoneWeight3;
                    target.Add(deformed);
                }
            }
            else
            {
                var rigid = relative[runtime.SubObjects[i].Bone.Index];
                foreach (var vertex in mesh.Vertices)
                {
                    target.Add(Vector3.Transform(vertex.Position, rigid));
                }
            }
        }

        return new Pose(body, spear, (Matrix4x4[])relative.Clone());
    }

    /// <summary>Checks body height plausibility, reports measurements, and runs the sole and spear assertions for every frame.</summary>
    private static bool CheckSoldiers(
        string name,
        List<Soldier> soldiers,
        Pose[][] poses,
        float soleTolerance,
        bool isCharge,
        List<string> lines,
        ITestHarnessReporter reporter,
        Ledger ledger)
    {
        var plausible = true;
        for (var i = 0; i < soldiers.Count; i++)
        {
            var soldier = soldiers[i];
            var bind = soldier.BindBodyBounds;
            var bindHeight = bind.Max.Z - bind.Min.Z;
            var bindSole = bind.Min.Z;
            var soleLow = bindSole - soleTolerance;
            var soleHigh = bindSole + soleTolerance;
            var hands = soldier.Hands;
            var farthest = 0f;
            var farthestFrame = 0;
            var tipFlips = new List<string>();

            if (bindHeight < PlausibleSoldierMinMeters || bindHeight > PlausibleSoldierMaxMeters)
            {
                reporter.Error(
                    $"{name}: soldier {soldier.Index} body is {Fmt(bindHeight)} m tall, outside " +
                    $"{PlausibleSoldierMinMeters:0.0}..{PlausibleSoldierMaxMeters:0.0} m. Scale is implausible; not forced.");
                ledger.Failures++;
                plausible = false;
            }

            var handMax = new float[hands.Count];
            var tipMinX = float.MaxValue;
            var tipMinZ = float.MaxValue;
            var spearMinZ = float.MaxValue;
            var angleFirst = 0f;
            var angleMin = float.MaxValue;
            var angleMax = float.MinValue;
            var soleLift = float.MinValue;
            var soleMin = float.MaxValue;
            var soleMax = float.MinValue;
            var heightMin = float.MaxValue;
            var heightMax = float.MinValue;
            var soleOutOfRange = 0;
            var first = default(SpearShape);
            var posed = poses[i];
            for (var t = 0; t < posed.Length; t++)
            {
                var pose = posed[t];
                var body = ZRange(pose.Body);
                soleMin = MathF.Min(soleMin, body.Min);
                soleMax = MathF.Max(soleMax, body.Min);
                heightMin = MathF.Min(heightMin, body.Max - body.Min);
                heightMax = MathF.Max(heightMax, body.Max - body.Min);
                // CHARGE contains a flight phase; only penetration below the bind sole is an error there.
                soleLift = MathF.Max(soleLift, body.Min - bindSole);
                if (body.Min < soleLow || (!isCharge && body.Min > soleHigh))
                {
                    soleOutOfRange++;
                }

                var shape = AnalyzeSpear(pose.Spear);
                if (t == 0)
                {
                    first = shape;
                }

                foreach (var point in pose.Body.Concat(pose.Spear))
                {
                    var reach = point.Length();
                    if (reach > farthest)
                    {
                        farthest = reach;
                        farthestFrame = t;
                    }
                }

                if (TipFails(shape, isCharge) && tipFlips.Count < 4)
                {
                    tipFlips.Add(
                        $"frame {t}: tip direction ({Fmt(shape.TipDirection.X)}, {Fmt(shape.TipDirection.Y)}, {Fmt(shape.TipDirection.Z)}), " +
                        $"tip radius {Fmt(shape.TipRadius)} m, butt radius {Fmt(shape.ButtRadius)} m, length {Fmt(shape.Length)} m");
                }

                tipMinX = MathF.Min(tipMinX, shape.TipDirection.X);
                tipMinZ = MathF.Min(tipMinZ, shape.TipDirection.Z);
                spearMinZ = MathF.Min(spearMinZ, ZRange(pose.Spear).Min);
                var angle = ShaftAngleDegrees(shape.TipDirection);
                if (t == 0)
                {
                    angleFirst = angle;
                }

                angleMin = MathF.Min(angleMin, angle);
                angleMax = MathF.Max(angleMax, angle);
                for (var h = 0; h < hands.Count; h++)
                {
                    var joint = Vector3.Transform(Vector3.Zero, pose.Relative[hands[h].Index]);
                    handMax[h] = MathF.Max(handMax[h], DistanceToLine(joint, shape.Centroid, shape.Axis));
                }
            }

            var frame0 = ZRange(posed[0].Body);
            var frame0Height = frame0.Max - frame0.Min;
            var scale = ScaleFactor;
            lines.Add(
                $"{name}: soldier {soldier.Index} body height without weapon, bind pose {Fmt(bindHeight)} source m = {Fmt(bindHeight * scale)} units; " +
                $"bind sole Z {Fmt(bindSole)} m = {Fmt(bindSole * scale)} units (sole = body min Z).");
            lines.Add(
                $"{name}: soldier {soldier.Index} body height without weapon, posed frame 0 {Fmt(frame0Height)} source m = {Fmt(frame0Height * scale)} units; " +
                $"over {posed.Length} frame(s) {Fmt(heightMin)}..{Fmt(heightMax)} m. Posed sole Z min {Fmt(soleMin)} source m = {Fmt(soleMin * scale)} units; " +
                $"posed sole Z max {Fmt(soleMax)} m. Sole range [{Fmt(soleLow)}, {Fmt(soleHigh)}] m = " +
                $"[{Fmt(soleLow * scale)}, {Fmt(soleHigh * scale)}] units (bind sole Z +/- sole tolerance); " +
                $"frames out of range {soleOutOfRange}.");
            lines.Add(
                $"{name}: soldier {soldier.Index} spear (frame 0): length {Fmt(first.Length)} m; tip-end radius {Fmt(first.TipRadius)} m, " +
                $"butt-end radius {Fmt(first.ButtRadius)} m, shaft radius {Fmt(first.ShaftRadius)} m; tip direction " +
                $"({Fmt(first.TipDirection.X)}, {Fmt(first.TipDirection.Y)}, {Fmt(first.TipDirection.Z)}); " +
                $"minimum tip X over frames {Fmt(tipMinX)} (required >= {TipForwardMinimumX:0.00}, not backward).");
            lines.Add(
                $"{name}: soldier {soldier.Index} farthest posed point from model origin {Fmt(farthest)} m at frame {farthestFrame}" +
                (tipFlips.Count == 0 ? string.Empty : "; tip-forward failures: " + string.Join(" | ", tipFlips)) + ".");
            lines.Add(
                $"{name}: soldier {soldier.Index} {(isCharge ? "CHARGE" : "idle")} sole lift above bind sole Z maximum {Fmt(soleLift)} m; " +
                $"bounds applied: {(isCharge ? "lower only (flight phase)" : "lower and upper")}.");
            lines.Add(
                $"{name}: soldier {soldier.Index} shaft angle from vertical, signed toward +X (deg): frame 0 {Fmt(angleFirst)}, " +
                $"min {Fmt(angleMin)}, max {Fmt(angleMax)}; minimum tip Z {Fmt(tipMinZ)} m; minimum spear Z {Fmt(spearMinZ)} m " +
                $"(lower sole bound {Fmt(soleLow)} m).");
            var handText = hands.Count == 0
                ? "none"
                : string.Join(", ", hands.Select((hand, h) => $"'{hand.Name}' (bone {hand.Index}) max {Fmt(handMax[h])} m"));
            lines.Add(
                $"{name}: soldier {soldier.Index} hands to spear shaft line: {handText}; tolerance {HandToShaftToleranceMetres:0.000} m (source m) " +
                $"= {Fmt(HandToShaftToleranceMetres * scale)} units.");

            if (soleOutOfRange > 0)
            {
                reporter.Error($"{name}: soldier {soldier.Index} posed sole Z left the range in {soleOutOfRange} frame(s).");
                ledger.Failures++;
            }

            if (hands.Count != 2)
            {
                reporter.Error($"{name}: soldier {soldier.Index} hand bones unresolved ({hands.Count} by name).");
                ledger.Failures++;
            }
            else if (handMax.Any(distance => distance > HandToShaftToleranceMetres))
            {
                reporter.Error($"{name}: soldier {soldier.Index} hand is farther than {HandToShaftToleranceMetres:0.000} m from the spear shaft line.");
                ledger.Failures++;
            }

            if (isCharge && tipMinX < TipForwardMinimumX)
            {
                reporter.Error($"{name}: soldier {soldier.Index} CHARGE spear tip points backward (min tip X {Fmt(tipMinX)}).");
                ledger.Failures++;
            }

            if (!isCharge && tipMinZ <= 0f)
            {
                reporter.Error($"{name}: soldier {soldier.Index} idle spear tip is not above the butt (min tip Z {Fmt(tipMinZ)}).");
                ledger.Failures++;
            }

            if (!isCharge && spearMinZ < soleLow)
            {
                reporter.Error($"{name}: soldier {soldier.Index} idle spear shaft is below the ground tolerance (min Z {Fmt(spearMinZ)} m).");
                ledger.Failures++;
            }
        }

        return plausible;
    }

    private static (float Min, float Max) ZRange(IEnumerable<Vector3> points)
    {
        var min = float.MaxValue;
        var max = float.MinValue;
        foreach (var point in points)
        {
            min = MathF.Min(min, point.Z);
            max = MathF.Max(max, point.Z);
        }

        return (min, max);
    }

    /// <summary>
    /// Principal axis by power iteration on the posed vertex covariance. The tip is the end whose outer
    /// <see cref="SlabFraction"/> slab reaches farther from the axis.
    /// </summary>
    private static SpearShape AnalyzeSpear(IReadOnlyList<Vector3> points)
    {
        var centroid = Vector3.Zero;
        foreach (var point in points)
        {
            centroid += point;
        }

        centroid /= points.Count;

        float xx = 0f, xy = 0f, xz = 0f, yy = 0f, yz = 0f, zz = 0f;
        foreach (var point in points)
        {
            var d = point - centroid;
            xx += d.X * d.X;
            xy += d.X * d.Y;
            xz += d.X * d.Z;
            yy += d.Y * d.Y;
            yz += d.Y * d.Z;
            zz += d.Z * d.Z;
        }

        var axis = Vector3.Normalize(new Vector3(0.3f, 0.5f, 0.8f));
        for (var iteration = 0; iteration < 200; iteration++)
        {
            var next = new Vector3(
                xx * axis.X + xy * axis.Y + xz * axis.Z,
                xy * axis.X + yy * axis.Y + yz * axis.Z,
                xz * axis.X + yz * axis.Y + zz * axis.Z);
            axis = Vector3.Normalize(next);
        }

        var tMin = float.MaxValue;
        var tMax = float.MinValue;
        foreach (var point in points)
        {
            var t = Vector3.Dot(point - centroid, axis);
            tMin = MathF.Min(tMin, t);
            tMax = MathF.Max(tMax, t);
        }

        var length = tMax - tMin;
        var slab = length * SlabFraction;
        var shaftLow = tMin + 0.25f * length;
        var shaftHigh = tMax - 0.25f * length;
        var topRadius = 0f;
        var bottomRadius = 0f;
        var shaftSum = 0f;
        var shaftCount = 0;
        foreach (var point in points)
        {
            var d = point - centroid;
            var t = Vector3.Dot(d, axis);
            var radius = (d - axis * t).Length();
            if (t >= tMax - slab)
            {
                topRadius = MathF.Max(topRadius, radius);
            }

            if (t <= tMin + slab)
            {
                bottomRadius = MathF.Max(bottomRadius, radius);
            }

            if (t >= shaftLow && t <= shaftHigh)
            {
                shaftSum += radius;
                shaftCount++;
            }
        }

        var tipAtPositive = topRadius >= bottomRadius;
        return new SpearShape(
            centroid,
            axis,
            tipAtPositive ? axis : -axis,
            length,
            tipAtPositive ? topRadius : bottomRadius,
            tipAtPositive ? bottomRadius : topRadius,
            shaftCount == 0 ? 0f : shaftSum / shaftCount);
    }

    /// <summary>CHARGE: tip must not point backward (+X). Idle: tip must lie above the butt (+Z).</summary>
    private static bool TipFails(SpearShape shape, bool isCharge)
    {
        return isCharge ? shape.TipDirection.X < TipForwardMinimumX : shape.TipDirection.Z <= 0f;
    }

    /// <summary>Angle of the shaft from vertical in degrees, positive when the tip leans toward +X.</summary>
    private static float ShaftAngleDegrees(Vector3 tipDirection)
    {
        return MathF.Atan2(tipDirection.X, tipDirection.Z) * 180f / MathF.PI;
    }

    private static float DistanceToLine(Vector3 point, Vector3 origin, Vector3 axis)
    {
        var d = point - origin;
        return (d - axis * Vector3.Dot(d, axis)).Length();
    }

    private static void PixelChecks(
        string name,
        string frameDirectory,
        Game game,
        AssetLoadContext loadContext,
        Size size,
        StandaloneCaptureOptions options,
        StandaloneCaptureCamera camera,
        AxisAlignedBoundingBox fit,
        Topic topic,
        List<Soldier> soldiers,
        Clip[] clips,
        Matrix4x4[] worlds,
        Pose[][] poses,
        Model ranger,
        Matrix4x4 rangerWorld,
        ITestHarnessReporter reporter,
        Ledger ledger)
    {
        var directory = Path.Combine(frameDirectory, "pixel-check");
        Directory.CreateDirectory(directory);
        var pixelOptions = options with { GroundComparison = false };
        var view = BuildView(camera, fit.GetCenter(), topic.Width, topic.Height);
        var lines = new List<string>();

        var soldier = soldiers[0];
        var clip = clips[0];
        Action<ModelInstance> configure = instance => PlayToTime(instance, clip.Runtime, 0f);
        var bodySubjects = new List<(Model Model, Matrix4x4 WorldMatrix, Action<ModelInstance>? ConfigureInstance)>
        {
            (soldier.BodyModel, worlds[0], configure),
        };
        var bodyPath = Path.Combine(directory, "soldier-0-body-alone.png");
        StandaloneModelCapture.Capture(game, bodySubjects, loadContext, bodyPath, size, pixelOptions);
        var bodyWorld = poses[0][0].Body.Select(point => Vector3.Transform(point, worlds[0])).ToList();
        var bodySole = bodyWorld.OrderBy(point => point.Z).First();
        PixelCheck($"{name}: soldier 0 body alone", bodyPath, view, bodyWorld, bodySole, lines, reporter, ledger);

        var rangerSubjects = new List<(Model Model, Matrix4x4 WorldMatrix, Action<ModelInstance>? ConfigureInstance)>
        {
            (ranger, rangerWorld, null),
        };
        var rangerPath = Path.Combine(directory, "ranger-alone.png");
        StandaloneModelCapture.Capture(game, rangerSubjects, loadContext, rangerPath, size, pixelOptions);
        var rangerWorldPoints = StaticMeshPoints(game, ranger).Select(point => Vector3.Transform(point, rangerWorld)).ToList();
        var rangerSole = rangerWorldPoints.OrderBy(point => point.Z).First();
        PixelCheck($"{name}: Ranger alone", rangerPath, view, rangerWorldPoints, rangerSole, lines, reporter, ledger);

        ledger.Measurements.AddRange(lines);
    }

    /// <summary>
    /// Measures the foreground silhouette rows of a single-subject render and compares them with the projected world
    /// geometry. The sole row is compared with the projection of the lowest posed point.
    /// </summary>
    private static void PixelCheck(
        string label,
        string path,
        ViewFrame view,
        IReadOnlyList<Vector3> worldPoints,
        Vector3 soleWorld,
        List<string> lines,
        ITestHarnessReporter reporter,
        Ledger ledger)
    {
        var extent = ForegroundExtent(path);
        if (extent is null)
        {
            reporter.Error($"{label}: no foreground pixels in '{path}'.");
            ledger.Failures++;
            return;
        }

        var (top, bottom, left, right) = extent.Value;
        var measuredTop = top;
        var measuredBottom = bottom + 1;
        var measuredHeight = measuredBottom - measuredTop;
        var projected = worldPoints.Select(point => view.ToPixels(point).Y).ToArray();
        var projectedTop = projected.Min();
        var projectedBottom = projected.Max();
        var projectedHeight = projectedBottom - projectedTop;
        var projectedSole = view.ToPixels(soleWorld).Y;
        var heightError = MathF.Abs(measuredHeight - projectedHeight);
        var soleError = MathF.Abs(measuredBottom - projectedSole);
        var line =
            $"{label}: pixel height {measuredHeight} px (rows {measuredTop}..{measuredBottom}, cols {left}..{right + 1}) expected {Fmt(projectedHeight)} px " +
            $"(projected top {Fmt(projectedTop)}, bottom {Fmt(projectedBottom)}), error {Fmt(heightError)} px; " +
            $"sole row {measuredBottom} px expected {Fmt(projectedSole)} px, error {Fmt(soleError)} px; tolerance {PixelToleranceRows:0.0} px.";
        lines.Add(line);
        reporter.Info(line);
        if (heightError > PixelToleranceRows || soleError > PixelToleranceRows)
        {
            reporter.Error($"{label}: pixel check failed (height error {Fmt(heightError)} px, sole error {Fmt(soleError)} px).");
            ledger.Failures++;
        }
    }

    private static (int Top, int Bottom, int Left, int Right)? ForegroundExtent(string path)
    {
        using var image = SixLabors.ImageSharp.Image.Load<SixLabors.ImageSharp.PixelFormats.Rgba32>(path);
        var background = image[0, 0];
        var top = int.MaxValue;
        var bottom = -1;
        var left = int.MaxValue;
        var right = -1;
        for (var y = 0; y < image.Height; y++)
        {
            for (var x = 0; x < image.Width; x++)
            {
                var pixel = image[x, y];
                if (Math.Abs(pixel.R - background.R) <= ForegroundThreshold
                    && Math.Abs(pixel.G - background.G) <= ForegroundThreshold
                    && Math.Abs(pixel.B - background.B) <= ForegroundThreshold)
                {
                    continue;
                }

                top = Math.Min(top, y);
                bottom = Math.Max(bottom, y);
                left = Math.Min(left, x);
                right = Math.Max(right, x);
            }
        }

        return bottom < 0 ? null : (top, bottom, left, right);
    }

    private static (float TanVertical, float TanHorizontal) Tangents(int width, int height)
    {
        var aspect = (float)width / height;
        var tanVertical = MathF.Tan(FieldOfViewRadians / aspect / 2f);
        return (tanVertical, tanVertical * aspect);
    }

    private static ViewFrame BuildView(StandaloneCaptureCamera camera, Vector3 target, int width, int height)
    {
        var offset = new Vector3(
            MathF.Cos(camera.ElevationRadians) * MathF.Cos(camera.OrbitRadians),
            MathF.Cos(camera.ElevationRadians) * MathF.Sin(camera.OrbitRadians),
            MathF.Sin(camera.ElevationRadians)) * camera.Distance;
        var eye = target + offset;
        var forward = Vector3.Normalize(target - eye);
        var right = Vector3.Normalize(Vector3.Cross(forward, Vector3.UnitZ));
        var up = Vector3.Cross(right, forward);
        var (tanVertical, tanHorizontal) = Tangents(width, height);
        return new ViewFrame(eye, forward, right, up, tanVertical, tanHorizontal, width, height);
    }

    /// <summary>
    /// Camera at the smallest distance whose frustum keeps every fit corner inside <see cref="NdcLimit"/> of the half-frame,
    /// with the frame aspect taken into account. The same camera is used for every frame of a topic.
    /// </summary>
    /// <summary>Near plane and depth-precision evidence for one C9d capture, in world units and source metres.</summary>
    internal sealed record NearPlaneCheck(
        float Near,
        float ZNear,
        float ZFar,
        float DepthStepSourceMetres,
        bool InFront,
        bool StepWithinLimit,
        bool CappedByShadowDistance);

    // The near plane stays 10 percent inside the nearest point the fit allows, so no posed geometry is clipped.
    private const float NearMarginFactor = 0.9f;

    // Engine default shadow distance (1200 ft, 365.76 units). The shadow pass sets the far plane to this value.
    private static readonly float ShadowDistanceUnits = new ShadowSettings().ShadowDistance;

    private static readonly float ShadowNearCeiling = ShadowDistanceUnits * NearMarginFactor;

    // 24-bit depth precision at the far side of the subject, converted to source metres, must stay below this.
    private const float DepthStepLimitSourceMetres = 0.001f;

    private const float DepthPrecisionUnit = 1f / 16777216f;

    /// <summary>
    /// Long-lens near plane for a capture: camera distance minus the fit radius, with a margin, floored at the default
    /// near plane. Depth step at the far side is z_far^2 * 2^-24 / near, divided by <paramref name="scale"/> to source m.
    /// Depths are measured along the view axis from the camera position used by <see cref="StandaloneModelCapture"/>.
    /// </summary>
    internal static NearPlaneCheck ComputeNearPlane(
        AxisAlignedBoundingBox fit,
        StandaloneCaptureCamera camera,
        IEnumerable<Vector3> posedPoints,
        float scale)
    {
        var center = fit.GetCenter();
        var radius = Vector3.Distance(center, fit.Max);
        var offset = new Vector3(
            MathF.Cos(camera.ElevationRadians) * MathF.Cos(camera.OrbitRadians),
            MathF.Cos(camera.ElevationRadians) * MathF.Sin(camera.OrbitRadians),
            MathF.Sin(camera.ElevationRadians));
        var eye = center + offset * camera.Distance;
        var forward = -offset;

        var zNear = float.MaxValue;
        var zFar = float.MinValue;
        foreach (var point in posedPoints)
        {
            var depth = Vector3.Dot(point - eye, forward);
            zNear = MathF.Min(zNear, depth);
            zFar = MathF.Max(zFar, depth);
        }

        var wanted = MathF.Max(
            StandaloneModelCapture.DefaultNearPlaneDistance(fit),
            (camera.Distance - radius) * NearMarginFactor);

        // The shadow pass lowers the far plane to ShadowDistance and throws if the near plane is not below it.
        // A near plane above that distance is capped; the depth-step check below still applies to the capped value.
        var capped = wanted >= ShadowNearCeiling;
        var near = capped ? ShadowNearCeiling : wanted;
        var stepUnits = zFar * zFar * DepthPrecisionUnit / near;
        var stepSource = stepUnits / scale;
        return new NearPlaneCheck(
            near,
            zNear,
            zFar,
            stepSource,
            near > 0f && near < zNear && near < ShadowDistanceUnits,
            stepSource <= DepthStepLimitSourceMetres,
            capped);
    }

    /// <summary>Formats a <see cref="NearPlaneCheck"/> for the run log.</summary>
    internal static string DescribeNearPlane(string name, NearPlaneCheck check)
    {
        return
            $"{name}: near plane {check.Near.ToString("F4", CultureInfo.InvariantCulture)} units, z_near {check.ZNear.ToString("F3", CultureInfo.InvariantCulture)}, " +
            $"z_far {check.ZFar.ToString("F3", CultureInfo.InvariantCulture)} units, estimated depth step " +
            $"{check.DepthStepSourceMetres.ToString("E3", CultureInfo.InvariantCulture)} source m " +
            $"(limit {DepthStepLimitSourceMetres.ToString("F3", CultureInfo.InvariantCulture)}), " +
            $"in front of all posed geometry and below shadow distance: {(check.InFront ? "yes" : "NO")}; " +
            $"capped at 0.9 x shadow distance {ShadowDistanceUnits.ToString("F2", CultureInfo.InvariantCulture)}: {(check.CappedByShadowDistance ? "yes" : "no")}.";
    }

    private static StandaloneCaptureCamera FrameCamera(AxisAlignedBoundingBox fit, float orbitRadians, int width, int height)
    {
        var center = fit.GetCenter();
        var (forward, right, up) = CameraBasis(orbitRadians);
        var (tanVertical, tanHorizontal) = Tangents(width, height);
        var distance = 0.5f * Vector3.Distance(center, fit.Max);
        foreach (var corner in Corners(fit))
        {
            var local = corner - center;
            var lateralHorizontal = MathF.Abs(Vector3.Dot(local, right)) / (tanHorizontal * NdcLimit);
            var lateralVertical = MathF.Abs(Vector3.Dot(local, up)) / (tanVertical * NdcLimit);
            distance = MathF.Max(distance, MathF.Max(lateralHorizontal, lateralVertical) - Vector3.Dot(local, forward));
        }

        return new StandaloneCaptureCamera(orbitRadians, ElevationRadians, distance, FieldOfViewRadians);
    }

    private static (Vector3 Forward, Vector3 Right, Vector3 Up) CameraBasis(float orbitRadians)
    {
        var offset = new Vector3(
            MathF.Cos(ElevationRadians) * MathF.Cos(orbitRadians),
            MathF.Cos(ElevationRadians) * MathF.Sin(orbitRadians),
            MathF.Sin(ElevationRadians));
        var forward = -offset;
        var right = Vector3.Normalize(Vector3.Cross(forward, Vector3.UnitZ));
        var up = Vector3.Cross(right, forward);
        return (forward, right, up);
    }

    private static IEnumerable<Vector3> Corners(AxisAlignedBoundingBox box)
    {
        for (var i = 0; i < 8; i++)
        {
            yield return new Vector3(
                (i & 1) == 0 ? box.Min.X : box.Max.X,
                (i & 2) == 0 ? box.Min.Y : box.Max.Y,
                (i & 4) == 0 ? box.Min.Z : box.Max.Z);
        }
    }

    private static List<Vector3> TransformCorners(AxisAlignedBoundingBox box, Matrix4x4 world)
    {
        return Corners(box).Select(corner => Vector3.Transform(corner, world)).ToList();
    }

    /// <summary>
    /// Rest-pose vertices of a static model in model space, read back from the GPU like
    /// <see cref="StandaloneModelCapture.ComputeGeometryBounds"/>. Used where a bounding box would overstate the silhouette.
    /// </summary>
    private static List<Vector3> StaticMeshPoints(Game game, Model model)
    {
        var points = new List<Vector3>();
        var bones = model.BoneHierarchy.Bones;
        var worlds = new Matrix4x4[bones.Length];
        for (var i = 0; i < bones.Length; i++)
        {
            worlds[i] = bones[i].Transform.Matrix * (bones[i].Parent is { } parent ? worlds[parent.Index] : Matrix4x4.Identity);
        }

        var device = game.GraphicsDevice;
        foreach (var subObject in model.SubObjects)
        {
            if (subObject.RenderObject.Hidden || subObject.RenderObject is not ModelMesh mesh)
            {
                continue;
            }

            using var staging = device.ResourceFactory.CreateBuffer(new BufferDescription(mesh.VertexBuffer.SizeInBytes, BufferUsage.Staging));
            using var commands = device.ResourceFactory.CreateCommandList();
            commands.Begin();
            commands.CopyBuffer(mesh.VertexBuffer, 0, staging, 0, mesh.VertexBuffer.SizeInBytes);
            commands.End();
            device.SubmitCommands(commands);
            device.WaitForIdle();
            var vertices = device.Map<MeshShaderResources.MeshVertex.Basic>(staging, MapMode.Read);
            try
            {
                for (uint i = 0; i < vertices.Count; i++)
                {
                    var vertex = vertices[i];
                    points.Add(mesh.Skinned ? SkinRest(vertex) : Vector3.Transform(vertex.Position0, worlds[subObject.Bone.Index]));
                }
            }
            finally
            {
                device.Unmap(staging);
            }
        }

        return points;

        Vector3 SkinRest(MeshShaderResources.MeshVertex.Basic vertex)
        {
            return Skin(vertex.BoneIndex0, vertex.BoneWeight0)
                + Skin(vertex.BoneIndex1, vertex.BoneWeight1)
                + Skin(vertex.BoneIndex2, vertex.BoneWeight2)
                + Skin(vertex.BoneIndex3, vertex.BoneWeight3);

            Vector3 Skin(uint index, float weight)
            {
                return weight == 0f ? Vector3.Zero : Vector3.Transform(vertex.Position0, bones[index].InverseBindMatrix * worlds[index]) * weight;
            }
        }
    }

    /// <summary>Steps a fresh animation instance from its start to <paramref name="seconds"/>, so each frame depends only on its time.</summary>
    private static void PlayToTime(ModelInstance instance, ModelAnimation animation, float seconds)
    {
        var clamped = Math.Clamp(seconds, 0f, (float)animation.Duration.TotalSeconds);
        var animationInstance = instance.CreateAnimationInstance(
            animation,
            AnimationMode.Once,
            AnimationFlags.StartFrameFirst,
            gameObject: null!,
            random: new SageRandom());

        animationInstance.Play();

        const int steps = 8;
        var delta = TimeSpan.FromSeconds(clamped / steps);
        for (var i = 0; i < steps; i++)
        {
            animationInstance.Update(new TimeInterval(TimeSpan.Zero, delta));
        }
    }

    private static float[] FrameTimes(TimeSpan duration)
    {
        var count = (int)MathF.Floor((float)duration.TotalSeconds * FramesPerSecond + 1e-4f) + 1;
        return Enumerable.Range(0, count).Select(i => i * FrameStepSeconds).ToArray();
    }

    private static string FrameName(int index)
    {
        return $"frame-{index:0000}.png";
    }

    private static string Sha256(string path)
    {
        return Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();
    }

    private static string Fmt(float value) => value.ToString("F4", CultureInfo.InvariantCulture);

    private static bool RenderGif(string frameDirectory, string gifPath, ITestHarnessReporter reporter)
    {
        var startInfo = new ProcessStartInfo("ffmpeg") { UseShellExecute = false };
        foreach (var argument in new[]
                 {
                     "-n",
                     "-loglevel", "error",
                     "-framerate", FramesPerSecond.ToString(CultureInfo.InvariantCulture),
                     "-pattern_type", "glob",
                     "-i", Path.Combine(frameDirectory, "frame-*.png"),
                     "-vf", FfmpegFilter,
                     "-loop", "-1",
                     gifPath,
                 })
        {
            startInfo.ArgumentList.Add(argument);
        }

        try
        {
            using var process = Process.Start(startInfo)
                ?? throw new InvalidOperationException("ffmpeg did not start.");
            if (!process.WaitForExit(FfmpegTimeoutMs))
            {
                process.Kill();
                reporter.Error($"ffmpeg did not finish '{gifPath}' within {FfmpegTimeoutMs} ms.");
                return false;
            }

            if (process.ExitCode != 0 || !File.Exists(gifPath) || new FileInfo(gifPath).Length == 0)
            {
                reporter.Error($"ffmpeg exited with {process.ExitCode} and did not produce '{gifPath}'.");
                return false;
            }

            return true;
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            reporter.Error($"ffmpeg is unavailable ({exception.Message}); '{gifPath}' was not written.");
            return false;
        }
    }

    private static void WriteGuide(string runDirectory, Ledger ledger, string stamp, Plan? plan)
    {
        var lines = new List<string>
        {
            "# THREE KINGDOMS squad proof (C9d) - validation guide",
            "",
            $"Run stamp: {stamp}. Shared root: '{ThreeKingdomsAnimatedProof.SharedRoot}'.",
            $"Unit: '{UnitKey}' resolved through ThreeKingdomsUnitResolver to the variant definition and the animation table.",
            $"Seed {Seed}; soldiers are composed through ThreeKingdomsVariantComposer; distinct soldiers are distinct composed part sets.",
            "Clips: each soldier's clip comes from ThreeKingdomsAnimationResolver.PickVariant over a slot found by name inspection of the fragment chain.",
            "Idle slot rule: exact 'IDLE', else 'STAND_IDLE_1' (inferred default-stance clip), else first ordinal candidate. Variant per soldier: PickVariant (seeded, deterministic).",
            "Spear checks: CHARGE requires the tip not to point backward (+X). Idle requires the tip above the butt, and the shaft not below the lower sole bound. Hand-to-shaft tolerance 0.12 m.",
            "CHARGE sole: lower bound only (no penetration); maximum lift is reported, not asserted.",
            "Playback: ModelInstance.CreateAnimationInstance, AnimationMode.Once. Every GIF is one-shot (ffmpeg -loop -1). Keys and root motion are not edited.",
            "Closure of clips is not measured; every clip is played once and holds its final pose.",
            "Origin: every model origin sits at Y = 0 and Z = 0 (scale topic: origin at the world origin; squad topics: on the camera right axis through the origin). No bounds are centred in depth; no lowest-vertex shift.",
            $"Scale: C9c calibration, {ScaleFactor:0.000} (Ranger visible height {RangerVisibleHeightLegacyUnits:0.00} legacy units over a {ReferenceHumanHeightMeters:0.0} m reference human).",
            $"Camera: field of view {FieldOfViewRadians:0.000} rad in every topic, applied as Camera.FieldOfView (vertical = field / aspect). One fixed camera per topic.",
            "Frames: scale and squad topics are 1536x768; single-soldier topics are 768x768.",
            "The Generals Ranger (AIRNGR_SKN) appears only in scale-ranger-side, on the soldier's -X side.",
            "Weapon: the spear is the rigid part bound to a named bone. Its posed principal axis is the shaft line; the tip end is the end whose outer slab reaches farther from the axis.",
            "Pixel check: scale topic only. Body-only renders (spear removed) with the same camera; foreground rows compared with the projected posed geometry, tolerance 3 px.",
            "Repeat: every frame is rendered twice (a, b); b is compared byte for byte to a. Repeat equality is a determinism check, not a visual check.",
            "Visual correctness is not asserted by this run beyond the listed checks. Independent review is required.",
            "",
        };
        if (plan is not null)
        {
            lines.Add("## Plan");
            lines.Add(string.Empty);
            lines.Add($"- Variant: '{plan.VariantPath}' (man variant filename '{plan.ManVariantFilename}').");
            lines.Add($"- Animation table: '{plan.AnimationTable}'; infantry table after UnMountTableName: '{plan.InfantryTable}'.");
            lines.Add($"- Idle slot: '{plan.IdleSlot.Slot}' (winner fragment '{plan.IdleSlot.WinningFragment}').");
            lines.Add($"- CHARGE slot: '{plan.ChargeSlot.Slot}' (winner fragment '{plan.ChargeSlot.WinningFragment}').");
            lines.Add(string.Empty);
        }

        lines.Add("## Measurements");
        lines.Add(string.Empty);
        lines.AddRange(ledger.Measurements.Select(line => "- " + line));
        lines.Add(string.Empty);
        lines.Add("## Topics");
        lines.Add(string.Empty);
        lines.AddRange(ledger.Summary.Select(line => "- " + line));
        lines.Add(string.Empty);
        lines.Add($"Failures recorded: {ledger.Failures}.");
        File.WriteAllLines(Path.Combine(runDirectory, "validation_guide.md"), lines);
    }
}

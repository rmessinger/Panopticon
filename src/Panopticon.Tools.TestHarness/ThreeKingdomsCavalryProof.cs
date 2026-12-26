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
using Panopticon.IO;
using Panopticon.Logic.Object;
using Panopticon.Mathematics;
using Panopticon.Settings;
using Veldrid;

namespace Panopticon.Tools.TestHarness;

/// <summary>
/// C9d cavalry charge proof: one lancer rider and one horse, composed from their variant definitions, placed at a
/// shared origin, and played on one clock. Called from <see cref="ThreeKingdomsSquadProof"/> after the squad topics.
/// </summary>
/// <remarks>
/// Unit choice (stated rule, verified by the installed test <c>ThreeKingdomsCavalryAlignmentInstalledTests</c>): unit_variants
/// rows whose name starts with <c>3k_main_</c>, contains <c>lancer</c>, has no faction, has a non-null mount_variant, and
/// whose mens animation is <c>cavalry_2h250</c>, with no standard_bearer, captain, officer or veteran suffix. Exactly one
/// unit passes. The clips are chosen through the slot resolver and the mount table named by the animation table.
/// </remarks>
internal static class ThreeKingdomsCavalryProof
{
    internal const int ExitOk = 0;
    internal const int ExitChecksFailed = 5;
    internal const int ExitDeterminismMismatch = 6;

    internal const string UnitKey = "3k_main_unit_fire_mounted_lancer_militia";

    private const string Prefix = "tw3k-c9d";
    private const string VariantDirectory = "variantmeshes/variantmeshdefinitions/";
    private const string VariantExtension = ".variantmeshdefinition";
    private const int Seed = 1;
    private const int VariantIndex = 0;
    private const string RiderSlot = "RIDER_CHARGE";
    private const string HorseSlot = "CHARGE";
    private const string RiderPelvisBone = "root";
    private const string HorseSpineBone = "spine_0";

    // Same scale as the squad proof (C9c calibration).
    private const float RangerVisibleHeightLegacyUnits = 14.61f;
    private const float ReferenceHumanHeightMeters = 1.8f;

    // Long lens: vertical-equivalent field of 0.05 rad, as in the squad proof.
    private const float FieldOfViewRadians = 0.05f;
    private const float ElevationRadians = 0f;
    private const float NdcLimit = 0.9f;
    private const int CaptureHeight = 768;
    private const float MinAspect = 0.6f;
    private const float MaxAspect = 2.2f;
    private const int FramesPerSecond = 20;
    private const float FrameStepSeconds = 1f / FramesPerSecond;

    // Regression guard fitted to measured data, not evidence of correct seating. Seating is judged visually.
    // Envelope of rider root minus horse spine_0 (source m) from the earlier independent alignment measurement
    // (X 0.301..0.320, Y -0.056..0.014, Z 0.227..0.363), each axis widened by EnvelopeMarginMetres.
    private const float EnvelopeMarginMetres = 0.02f;
    private static readonly (float Min, float Max)[] PelvisEnvelope =
    [
        (0.301f - EnvelopeMarginMetres, 0.320f + EnvelopeMarginMetres),
        (-0.056f - EnvelopeMarginMetres, 0.014f + EnvelopeMarginMetres),
        (0.227f - EnvelopeMarginMetres, 0.363f + EnvelopeMarginMetres),
    ];

    // Regression guard: end-to-start drift of the rider-minus-horse offset, and end-to-end difference between
    // the rider root displacement and the horse root displacement, both in source metres.
    private const float PelvisDriftBoundMetres = 0.001f;
    private const float RootDisplacementBoundMetres = 0.001f;
    // Root displacement uses the skeleton's parentless bone (first bone with no parent, as in
    // ThreeKingdomsCavalryAlignmentInstalledTests.RootIndex), not the pelvis-level "root" bone, which bobs.
    private const string ParentlessKey = "#parentless";

    private const int FfmpegTimeoutMs = 300_000;
    private const string FfmpegFilter = "split[a][b];[a]palettegen[p];[b][p]paletteuse";

    private const float SideOrbitRadians = -MathF.PI / 2f;
    private const float FrontOrbitRadians = 0f;

    private static readonly float ScaleFactor = W3dLengths.ToMeters(RangerVisibleHeightLegacyUnits) / ReferenceHumanHeightMeters;

    // Between the side and rear views (-135 degrees), used for the seat stills.
    private const float RearThreeQuarterOrbitRadians = -3f * MathF.PI / 4f;

    private static readonly Topic[] Topics =
    [
        new("cavalry-charge-side", true, SideOrbitRadians, "side", false),
        new("cavalry-charge-front", true, FrontOrbitRadians, "front", false),
        new("cavalry-still-side", false, SideOrbitRadians, "side", true),
        new("cavalry-seat-rear34-frame02", false, RearThreeQuarterOrbitRadians, "rear34", false, 2),
        new("cavalry-seat-rear34-frame10", false, RearThreeQuarterOrbitRadians, "rear34", false, 10),
    ];

    /// <summary>A render pass. <paramref name="StillFrame"/> selects one frame index for a still; null with a still uses mid-clip.</summary>
    private sealed record Topic(string Name, bool Gif, float OrbitRadians, string View, bool StillAtMidClip, int? StillFrame = null);

    internal sealed record CavalryResult(int Code, int Failures, List<string> Summary, List<string> Measurements);

    private sealed record Clip(ImportedAnimation Imported, ModelAnimation Runtime, string Path);

    private sealed record Subject(
        string Label,
        ThreeKingdomsComposedVariant Composed,
        Model Model,
        Clip Clip,
        List<string> Diagnostics);

    internal static CavalryResult Run(
        GameInstallation installation,
        TestHarnessConfig config,
        string dataDirectory,
        string framesRoot,
        string stamp,
        ITestHarnessReporter reporter)
    {
        var failures = 0;
        var summary = new List<string>();
        var measurements = new List<string>();

        using var packs = new PackFileSystem(dataDirectory);
        ThreeKingdomsResolvedUnit unit;
        string riderPath;
        string horsePath;
        ThreeKingdomsResolvedAnimationSlot riderSlot;
        ThreeKingdomsResolvedAnimationSlot horseSlot;
        string mountTable;
        try
        {
            unit = ThreeKingdomsUnitResolver.Load(packs).Resolve(UnitKey);
            if (string.IsNullOrEmpty(unit.MountVariantFilename))
            {
                reporter.Error($"Cavalry unit '{UnitKey}' has no mount variant.");
                return new CavalryResult(ExitChecksFailed, 1, summary, measurements);
            }

            riderPath = VariantDirectory + unit.ManVariantFilename.Replace('\\', '/') + VariantExtension;
            horsePath = VariantDirectory + unit.MountVariantFilename.Replace('\\', '/') + VariantExtension;
            var animations = new ThreeKingdomsAnimationResolver(packs);
            var mounted = animations.LoadTable(unit.AnimationKey);
            mountTable = mounted.MountTableName;
            if (string.IsNullOrEmpty(mountTable))
            {
                reporter.Error($"Animation table '{mounted.TableName}' names no MountTableName.");
                return new CavalryResult(ExitChecksFailed, 1, summary, measurements);
            }

            var rider = animations.ResolveSlot(mounted.TableName, RiderSlot);
            var horse = animations.ResolveSlot(mountTable, HorseSlot);
            if (!rider.IsResolved || !horse.IsResolved)
            {
                reporter.Error($"Cavalry slot unresolved: rider '{rider.Reason}', horse '{horse.Reason}'.");
                return new CavalryResult(ExitChecksFailed, 1, summary, measurements);
            }

            riderSlot = rider.Slot!;
            horseSlot = horse.Slot!;
        }
        catch (Exception exception) when (exception is InvalidDataException or InvalidOperationException or FileNotFoundException)
        {
            reporter.Error($"Cavalry resolution failed for '{UnitKey}': {exception.Message}");
            return new CavalryResult(ExitChecksFailed, 1, summary, measurements);
        }

        if (packs.GetFile(riderPath) is null || packs.GetFile(horsePath) is null)
        {
            reporter.Error($"Cavalry variant missing from the packs: rider '{riderPath}', horse '{horsePath}'.");
            return new CavalryResult(ExitChecksFailed, 1, summary, measurements);
        }

        var riderVariant = ThreeKingdomsAnimationResolver.PickVariant(riderSlot, Seed, UnitKey, VariantIndex);
        var horseVariant = ThreeKingdomsAnimationResolver.PickVariant(horseSlot, Seed, UnitKey, VariantIndex);
        var header =
            $"Cavalry unit '{UnitKey}': man variant '{unit.ManVariantKey}' -> '{riderPath}'; mount variant '{unit.MountVariantKey}' " +
            $"-> '{horsePath}'; animation table '{unit.AnimationKey}'; mount table '{mountTable}'; rider slot '{riderSlot.Slot}' " +
            $"clip '{riderVariant.Animation}'; horse slot '{horseSlot.Slot}' clip '{horseVariant.Animation}'.";
        reporter.Info(header);
        measurements.Add(header);

        foreach (var topic in Topics)
        {
            var code = RenderTopic(topic, installation, config, packs, dataDirectory, riderPath, horsePath, riderVariant.Animation,
                horseVariant.Animation, framesRoot, stamp, reporter, summary, measurements, ref failures);
            if (code == ExitDeterminismMismatch)
            {
                return new CavalryResult(ExitDeterminismMismatch, failures, summary, measurements);
            }
        }

        return new CavalryResult(failures == 0 ? ExitOk : ExitChecksFailed, failures, summary, measurements);
    }

    private static int RenderTopic(
        Topic topic,
        GameInstallation installation,
        TestHarnessConfig config,
        PackFileSystem packs,
        string dataDirectory,
        string riderPath,
        string horsePath,
        string riderClipPath,
        string horseClipPath,
        string framesRoot,
        string stamp,
        ITestHarnessReporter reporter,
        List<string> summary,
        List<string> measurements,
        ref int failures)
    {
        var name = $"{Prefix}-{topic.Name}-{stamp}";
        var frameDirectory = Path.Combine(framesRoot, name);
        var outputPath = Path.Combine(ThreeKingdomsAnimatedProof.SharedRoot, name + (topic.Gif ? ".gif" : ".png"));
        if (Directory.Exists(frameDirectory) || File.Exists(outputPath))
        {
            reporter.Error($"Output '{name}' already exists; refusing to overwrite.");
            failures++;
            return ExitChecksFailed;
        }

        // Fresh Game per topic (#1306).
        using var game = new Game(installation, config.Renderer, new Configuration { NoAudio = true }, null);
        AssetLoadContext current = game.AssetStore.LoadContext;
        var loadContext = new AssetLoadContext(
            new CompositeFileSystem(current.FileSystem, packs), current.Language, current.GraphicsDevice,
            current.StandardGraphicsResources, current.ShaderResources, current.ShaderSetStore, current.AssetStore);
        var importContext = new AssetImportContext(packs, language: null);

        Subject rider;
        Subject horse;
        try
        {
            rider = ComposeSubject("rider", riderPath, riderClipPath, importContext, loadContext, reporter);
            horse = ComposeSubject("horse", horsePath, horseClipPath, importContext, loadContext, reporter);
        }
        catch (Exception exception) when (exception is InvalidDataException or NotSupportedException or InvalidOperationException or FileNotFoundException)
        {
            reporter.Error($"{name}: composition or clip binding failed: {exception.Message}");
            failures++;
            return ExitChecksFailed;
        }

        var durationRider = rider.Clip.Runtime.Duration;
        var durationHorse = horse.Clip.Runtime.Duration;
        var clockLine =
            $"{name}: clock: rider {durationRider.TotalSeconds.ToString("F4", CultureInfo.InvariantCulture)} s " +
            $"(frames {rider.Clip.Imported.Channels.Count} channels), horse {durationHorse.TotalSeconds.ToString("F4", CultureInfo.InvariantCulture)} s; " +
            "each instance stepped by its own Update deltas and checked per frame, AnimationMode.Once, keys and root motion unedited.";
        reporter.Info(clockLine);
        measurements.Add(clockLine);
        if (durationRider != durationHorse)
        {
            reporter.Error($"{name}: rider and horse clip durations differ; shared clock impossible.");
            failures++;
            return ExitChecksFailed;
        }

        var times = FrameTimes(durationRider);
        var scale = Matrix4x4.CreateScale(ScaleFactor);

        // Shared origin: both model origins at world (0, 0, 0). Relative bone transforms are model space, scaled by ScaleFactor.
        var pelvisOffsets = new Vector3[times.Length];
        var fitPoints = new List<Vector3>();
        var riderRootFirst = Vector3.Zero;
        var horseRootFirst = Vector3.Zero;
        var riderRootLast = Vector3.Zero;
        var horseRootLast = Vector3.Zero;
        for (var t = 0; t < times.Length; t++)
        {
            var riderPose = PoseAt(rider, times[t], loadContext);
            var horsePose = PoseAt(horse, times[t], loadContext);
            if (t == 0)
            {
                riderRootFirst = riderPose.Bones[ParentlessKey];
                horseRootFirst = horsePose.Bones[ParentlessKey];
            }

            riderRootLast = riderPose.Bones[ParentlessKey];
            horseRootLast = horsePose.Bones[ParentlessKey];
            pelvisOffsets[t] = riderPose.Bones[RiderPelvisBone] - horsePose.Bones[HorseSpineBone];
            foreach (var point in riderPose.Points.Concat(horsePose.Points))
            {
                fitPoints.Add(Vector3.Transform(point, scale));
            }
        }

        PelvisReport(
            name,
            pelvisOffsets,
            (riderRootLast - riderRootFirst) - (horseRootLast - horseRootFirst),
            $"rider '{ParentlessBoneName(rider.Model)}', horse '{ParentlessBoneName(horse.Model)}'",
            measurements,
            reporter,
            ref failures);

        var fit = AxisAlignedBoundingBox.CreateFromPoints(fitPoints);
        var (_, right, up) = CameraBasis(topic.OrbitRadians);
        var rightExtent = Extent(fitPoints, right);
        var upExtent = Extent(fitPoints, up);
        var aspect = Math.Clamp(rightExtent / MathF.Max(upExtent, 1e-3f), MinAspect, MaxAspect);
        var width = (int)MathF.Round(CaptureHeight * aspect / 2f) * 2;
        var size = new Size(width, CaptureHeight);
        var camera = FrameCamera(fit, topic.OrbitRadians, width, CaptureHeight);
        var nearPlane = ThreeKingdomsSquadProof.ComputeNearPlane(fit, camera, fitPoints, ScaleFactor);
        var nearLine = ThreeKingdomsSquadProof.DescribeNearPlane(name, nearPlane);
        reporter.Info(nearLine);
        measurements.Add(nearLine);
        if (!nearPlane.InFront || !nearPlane.StepWithinLimit)
        {
            reporter.Error($"{name}: near plane check failed (in front of posed geometry: {nearPlane.InFront}; depth step within limit: {nearPlane.StepWithinLimit}).");
            failures++;
            return ExitChecksFailed;
        }

        var options = new StandaloneCaptureOptions(
            Camera: camera,
            Lighting: ThreeKingdomsStaticProofScenario.CreateProofLighting(camera.OrbitRadians),
            Background: ThreeKingdomsStaticProofScenario.Background,
            CameraFitBounds: fit,
            NearPlaneDistance: nearPlane.Near);
        var frameLine =
            $"{name}: view {topic.View} (orbit {(topic.OrbitRadians * 180f / MathF.PI).ToString("0", CultureInfo.InvariantCulture)} deg), " +
            $"frame {width}x{CaptureHeight} (aspect {aspect.ToString("F3", CultureInfo.InvariantCulture)} from subject extents " +
            $"{rightExtent.ToString("F3", CultureInfo.InvariantCulture)} x {upExtent.ToString("F3", CultureInfo.InvariantCulture)} units), " +
            $"field {FieldOfViewRadians:0.000} rad, distance {camera.Distance.ToString("F3", CultureInfo.InvariantCulture)} units.";
        reporter.Info(frameLine);
        measurements.Add(frameLine);

        var renderTimes = topic.StillFrame is { } stillFrame
            ? new[] { times[stillFrame] }
            : topic.StillAtMidClip ? new[] { times[times.Length / 2] } : times;

        // Each instance records the total time it was stepped by, into its own slot.
        var stepped = new TimeSpan?[2];
        List<(Model Model, Matrix4x4 WorldMatrix, Action<ModelInstance>? ConfigureInstance)> Subjects(float seconds)
        {
            return
            [
                (rider.Model, scale, instance => stepped[0] = PlayToTime(instance, rider.Clip.Runtime, seconds)),
                (horse.Model, scale, instance => stepped[1] = PlayToTime(instance, horse.Clip.Runtime, seconds)),
            ];
        }

        var passA = Path.Combine(frameDirectory, "a");
        var passB = Path.Combine(frameDirectory, "b");
        Directory.CreateDirectory(passA);
        Directory.CreateDirectory(passB);
        Array.Clear(stepped);
        StandaloneModelCapture.Capture(game, Subjects(0f), loadContext, Path.Combine(frameDirectory, "warmup.png"), size, options);

        var hashesA = new string[renderTimes.Length];
        for (var i = 0; i < renderTimes.Length; i++)
        {
            var path = Path.Combine(passA, FrameName(i));
            Array.Clear(stepped);
            StandaloneModelCapture.Capture(game, Subjects(renderTimes[i]), loadContext, path, size, options);
            if (!ClockAgrees(name, stepped, renderTimes[i], durationRider, $"pass a frame {i:0000}", reporter))
            {
                failures++;
                return ExitChecksFailed;
            }

            if (!File.Exists(path) || new FileInfo(path).Length == 0)
            {
                reporter.Error($"Frame '{path}' was not written.");
                failures++;
                return ExitChecksFailed;
            }

            hashesA[i] = Sha256(path);
        }

        var hashLines = new List<string> { "frame\ttime_s\tsha256_a\tsha256_b\tbyte_equal" };
        for (var i = 0; i < renderTimes.Length; i++)
        {
            var pathA = Path.Combine(passA, FrameName(i));
            var pathB = Path.Combine(passB, FrameName(i));
            Array.Clear(stepped);
            StandaloneModelCapture.Capture(game, Subjects(renderTimes[i]), loadContext, pathB, size, options);
            if (!ClockAgrees(name, stepped, renderTimes[i], durationRider, $"pass b frame {i:0000}", reporter))
            {
                failures++;
                File.WriteAllLines(Path.Combine(frameDirectory, "hashes.tsv"), hashLines);
                return ExitChecksFailed;
            }

            if (!File.Exists(pathB) || new FileInfo(pathB).Length == 0)
            {
                reporter.Error($"Frame '{pathB}' was not written.");
                failures++;
                File.WriteAllLines(Path.Combine(frameDirectory, "hashes.tsv"), hashLines);
                return ExitChecksFailed;
            }

            var equal = File.ReadAllBytes(pathA).AsSpan().SequenceEqual(File.ReadAllBytes(pathB));
            hashLines.Add($"{i:0000}\t{renderTimes[i].ToString("F3", CultureInfo.InvariantCulture)}\t{hashesA[i]}\t{Sha256(pathB)}\t{equal.ToString().ToLowerInvariant()}");
            if (!equal)
            {
                File.WriteAllLines(Path.Combine(frameDirectory, "hashes.tsv"), hashLines);
                reporter.Error($"SUSPECTED DETERMINISM DEVIATION in {name}: frame {i:0000} differs between pass a and pass b. Preserved under '{frameDirectory}'. Stopping.");
                failures++;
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
            failures++;
        }

        var riderDiagnostics = string.Join(" | ", rider.Diagnostics.DefaultIfEmpty("none"));
        var horseDiagnostics = string.Join(" | ", horse.Diagnostics.DefaultIfEmpty("none"));
        var cadence = topic.Gif
            ? $"{renderTimes.Length} frames at {FramesPerSecond} fps, one-shot (-loop -1)"
            : $"single still at {renderTimes[0].ToString("F3", CultureInfo.InvariantCulture)} s";
        summary.Add(
            $"{Path.GetFileName(outputPath)}: unit '{UnitKey}', rider '{riderPath}', horse '{horsePath}', seed {Seed}, " +
            $"clip rider '{riderClipPath}' horse '{horseClipPath}', view {topic.View}, frame {width}x{CaptureHeight}, " +
            $"{cadence}; " +
            $"frames '{frameDirectory}' (a, b; b byte-identical to a); output '{outputPath}' {(outputOk ? "written" : "NOT written")}. " +
            $"Rider diagnostics: {riderDiagnostics}. Horse diagnostics: {horseDiagnostics}.");
        reporter.Info($"Topic {name}: {renderTimes.Length} frame(s), output {(outputOk ? "ok" : "failed")}.");
        return outputOk ? ExitOk : ExitChecksFailed;
    }

    private static Subject ComposeSubject(
        string label,
        string variantPath,
        string clipPath,
        AssetImportContext importContext,
        AssetLoadContext loadContext,
        ITestHarnessReporter reporter)
    {
        var diagnostics = new ExternalImportDiagnostics();
        var composed = ThreeKingdomsVariantComposer.Compose(importContext, variantPath, UnitKey, Seed, VariantIndex, diagnostics);
        var model = ImportedModelMaterializer.MaterializeModel(composed.Model, loadContext);
        var imported = new ThreeKingdomsAnimationImporter().ImportAnimation(clipPath, importContext)
            ?? throw new InvalidDataException($"Clip import returned no animation for '{clipPath}'.");
        var runtime = ImportedAnimationMaterializer.Materialize(imported);

        var names = imported.Channels.Select(channel => channel.Target.BoneName).ToArray();
        var bones = model.BoneHierarchy.Bones;
        var missing = names.Count(name => !bones.Any(bone => bone.Name == name));
        var ambiguous = names.Count(name => bones.Count(bone => string.Equals(bone.Name, name, StringComparison.OrdinalIgnoreCase)) > 1);
        if (missing > 0 || ambiguous > 0)
        {
            throw new InvalidDataException($"{label} clip '{clipPath}' does not bind: missing {missing}, ambiguous {ambiguous}.");
        }

        var subObjects = composed.Model.SubObjects.Select(sub => sub.FullName).ToArray();
        var hairCount = subObjects.Count(name => name.Contains("hair", StringComparison.OrdinalIgnoreCase));
        reporter.Info(
            $"{label}: composed {composed.Parts.Count} parts (skinned {composed.SkinnedPartCount}, rigid {composed.RigidPartCount}), " +
            $"{subObjects.Length} sub-objects, {hairCount} hair sub-object(s); clip '{clipPath}' duration " +
            $"{imported.Duration.TotalSeconds.ToString("F4", CultureInfo.InvariantCulture)} s, channels {imported.Channels.Count}.");

        var diagnosticLines = diagnostics.Entries
            .Select(entry => $"{entry.Status} {entry.Reason} {entry.Path}")
            .Concat(composed.Diagnostics.Select(diagnostic => $"{diagnostic.SourceFile} {diagnostic.Location}: {diagnostic.Message}"))
            .ToList();
        return new Subject(label, composed, model, new Clip(imported, runtime, clipPath), diagnosticLines);
    }

    private sealed record SubjectPose(Dictionary<string, Vector3> Bones, List<Vector3> Points);

    /// <summary>Bone translations (model space, unscaled) and deformed mesh points at one time, using the same skin path as the squad proof.</summary>
    private static SubjectPose PoseAt(Subject subject, float seconds, AssetLoadContext loadContext)
    {
        var points = new List<Vector3>();
        var runtime = subject.Model;
        var imported = subject.Composed.Model;
        var bones = runtime.BoneHierarchy.Bones;

        using var instance = runtime.CreateInstance(loadContext);
        PlayToTime(instance, subject.Clip.Runtime, seconds);
        instance.Update(TimeInterval.Zero);

        var relative = instance.RelativeBoneTransforms;
        for (var i = 0; i < runtime.SubObjects.Length && i < imported.SubObjects.Count; i++)
        {
            if (imported.SubObjects[i].RenderObject is not ImportedMesh mesh)
            {
                continue;
            }

            if (mesh.IsSkinned)
            {
                foreach (var vertex in mesh.Vertices)
                {
                    points.Add(
                        Vector3.Transform(vertex.Position, bones[vertex.BoneIndex0].InverseBindMatrix * relative[vertex.BoneIndex0]) * vertex.BoneWeight0
                        + Vector3.Transform(vertex.Position, bones[vertex.BoneIndex1].InverseBindMatrix * relative[vertex.BoneIndex1]) * vertex.BoneWeight1
                        + Vector3.Transform(vertex.Position, bones[vertex.BoneIndex2].InverseBindMatrix * relative[vertex.BoneIndex2]) * vertex.BoneWeight2
                        + Vector3.Transform(vertex.Position, bones[vertex.BoneIndex3].InverseBindMatrix * relative[vertex.BoneIndex3]) * vertex.BoneWeight3);
                }
            }
            else
            {
                var rigid = relative[runtime.SubObjects[i].Bone.Index];
                foreach (var vertex in mesh.Vertices)
                {
                    points.Add(Vector3.Transform(vertex.Position, rigid));
                }
            }
        }

        var named = new Dictionary<string, Vector3>(StringComparer.Ordinal);
        foreach (var name in new[] { RiderPelvisBone, HorseSpineBone })
        {
            var matches = bones.Where(bone => bone.Name == name).ToArray();
            if (matches.Length == 1)
            {
                named[name] = Vector3.Transform(Vector3.Zero, relative[matches[0].Index]);
            }
        }

        var parentless = bones.First(bone => bone.Parent is null);
        named[ParentlessKey] = Vector3.Transform(Vector3.Zero, relative[parentless.Index]);

        return new SubjectPose(named, points);
    }

    /// <summary>
    /// Regression guard, not a seating proof: per-axis envelope, end-to-start drift, and the rider-minus-horse root
    /// displacement difference. Min and max are reported with their frame index (frame file index, 0 based).
    /// </summary>
    private static bool PelvisReport(
        string name,
        Vector3[] offsets,
        Vector3 rootDisplacementDifference,
        string rootNames,
        List<string> measurements,
        ITestHarnessReporter reporter,
        ref int failures)
    {
        var first = offsets[0];
        var last = offsets[^1];
        var ok = true;
        var lines = new List<string>();
        for (var axis = 0; axis < 3; axis++)
        {
            var values = offsets.Select(offset => Component(offset, axis)).ToArray();
            var min = values.Min();
            var max = values.Max();
            var minFrame = Array.IndexOf(values, min);
            var maxFrame = Array.IndexOf(values, max);
            var (envelopeMin, envelopeMax) = PelvisEnvelope[axis];
            var inside = min >= envelopeMin && max <= envelopeMax;
            ok &= inside;
            lines.Add(
                $"{"XYZ"[axis]} min {min.ToString("F4", CultureInfo.InvariantCulture)} at frame {minFrame}, " +
                $"max {max.ToString("F4", CultureInfo.InvariantCulture)} at frame {maxFrame}, " +
                $"envelope [{envelopeMin.ToString("F3", CultureInfo.InvariantCulture)}, {envelopeMax.ToString("F3", CultureInfo.InvariantCulture)}] " +
                $"{(inside ? "inside" : "OUTSIDE")}");
        }

        var drift = (last - first).Length();
        var driftOk = drift <= PelvisDriftBoundMetres;
        var rootDifference = rootDisplacementDifference.Length();
        var rootOk = rootDifference <= RootDisplacementBoundMetres;
        ok &= driftOk && rootOk;
        var line =
            $"{name}: regression guard, not seating proof. Rider '{RiderPelvisBone}' minus horse '{HorseSpineBone}' (source m, " +
            $"{offsets.Length} frames): " + string.Join("; ", lines) +
            $"; end-to-start drift norm {drift.ToString("F6", CultureInfo.InvariantCulture)} m " +
            $"(bound {PelvisDriftBoundMetres.ToString("F3", CultureInfo.InvariantCulture)}, {(driftOk ? "within" : "EXCEEDED")}); " +
            $"root endpoint displacement difference (parentless root bones, {rootNames}; first to last frame) " +
            $"{rootDifference.ToString("F6", CultureInfo.InvariantCulture)} m " +
            $"(bound {RootDisplacementBoundMetres.ToString("F3", CultureInfo.InvariantCulture)}, {(rootOk ? "within" : "EXCEEDED")}).";
        measurements.Add(line);
        reporter.Info(line);
        if (!ok)
        {
            reporter.Error($"{name}: regression guard failed (envelope, drift, or root displacement). Not tuned.");
            failures++;
        }

        return ok;
    }

    /// <summary>
    /// Per-instance clock check: both sampled instances must have been stepped by the same total time, equal to the
    /// requested frame time within 1 ms. The instance's own current time is private, so the stepped totals are the
    /// measured quantity.
    /// </summary>
    private static bool ClockAgrees(string name, TimeSpan?[] stepped, float seconds, TimeSpan duration, string label, ITestHarnessReporter reporter)
    {
        var target = TimeSpan.FromSeconds(Math.Clamp(seconds, 0f, (float)duration.TotalSeconds));
        var riderStep = stepped[0];
        var horseStep = stepped[1];
        var ok = riderStep.HasValue
            && horseStep.HasValue
            && riderStep.Value == horseStep.Value
            && (riderStep.Value - target).Duration() <= TimeSpan.FromMilliseconds(1);
        if (!ok)
        {
            reporter.Error(
                $"{name}: {label}: per-instance clock mismatch: rider stepped {riderStep?.ToString() ?? "not invoked"}, " +
                $"horse stepped {horseStep?.ToString() ?? "not invoked"}, target {target}.");
        }

        return ok;
    }

    /// <summary>Name of the first bone with no parent, the same bone <see cref="PoseAt"/> measures for root displacement.</summary>
    private static string ParentlessBoneName(Model model)
    {
        var roots = model.BoneHierarchy.Bones.Where(bone => bone.Parent is null).Select(bone => bone.Name).ToArray();
        if (roots.Length == 0)
        {
            throw new InvalidDataException("Skeleton has no parentless bone for root displacement.");
        }

        return roots[0];
    }

    private static float Component(Vector3 value, int axis)
    {
        return axis switch
        {
            0 => value.X,
            1 => value.Y,
            _ => value.Z,
        };
    }

    private static float Extent(IEnumerable<Vector3> points, Vector3 axis)
    {
        var min = float.MaxValue;
        var max = float.MinValue;
        foreach (var point in points)
        {
            var projection = Vector3.Dot(point, axis);
            min = MathF.Min(min, projection);
            max = MathF.Max(max, projection);
        }

        return max - min;
    }

    private static StandaloneCaptureCamera FrameCamera(AxisAlignedBoundingBox fit, float orbitRadians, int width, int height)
    {
        var center = fit.GetCenter();
        var (forward, right, up) = CameraBasis(orbitRadians);
        var aspect = (float)width / height;
        var tanVertical = MathF.Tan(FieldOfViewRadians / aspect / 2f);
        var tanHorizontal = tanVertical * aspect;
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

    /// <summary>Steps a fresh animation instance from its start to <paramref name="seconds"/>, so each frame depends only on its time.</summary>
    /// <returns>The total time this instance was stepped by, summed from the deltas passed to its own Update calls.</returns>
    private static TimeSpan PlayToTime(ModelInstance instance, ModelAnimation animation, float seconds)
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
        var stepped = TimeSpan.Zero;
        for (var i = 0; i < steps; i++)
        {
            animationInstance.Update(new TimeInterval(TimeSpan.Zero, delta));
            stepped += delta;
        }

        return stepped;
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
}

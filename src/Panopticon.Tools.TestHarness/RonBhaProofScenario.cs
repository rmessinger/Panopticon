using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Security.Cryptography;
using Panopticon.Content;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.Ron;
using Panopticon.Content.Loaders;
using Panopticon.Data;
using Panopticon.Graphics;
using Panopticon.Graphics.Animation;
using Panopticon.IO;
using Panopticon.Logic.Object;
using Panopticon.Mathematics;
using Veldrid;

namespace Panopticon.Tools.TestHarness;

/// <summary>
/// Headless C14c proof: imports real Rise of Nations BHA clips through the C1/C2 animation seam
/// and captures them as individually textured frame sequences and GIFs. The install named by
/// <c>RON_PATH</c> is read-only and mounted through <see cref="DiskFileSystem"/>; the Generals
/// install is the rendering host only. No Generals Ranger is loaded or drawn in any frame.
/// Setting <see cref="NeckVisualEnvironmentVariable"/> appends a diagnostic-only neck-visual
/// capture set (hoplite bind pose versus CHAR_WALK frames 004-007 on two backgrounds, side-by-side
/// pairs, double-sided variant); without it the run's output is unchanged.
/// </summary>
/// <remarks>
/// Per clip: <see cref="RonUnitCatalog.ResolveUnit"/> resolves the UNIT binding, the named
/// <c>CHAR_*</c> slot is read from that binding, <see cref="RonModelImporter.ImportUnit"/> and
/// <see cref="RonAnimationImporter.ImportSlot"/> import the model and clip (the clip is topology-
/// validated against the BH3 before any channel exists), and both are materialized through the
/// shared C1 materializers. Targets are validated against the bound model before any frame is
/// rendered; a missing or mismatched target fails the clip, and zero is reported only after
/// validation. Frames sample fixed times <c>i * duration / N</c> (N fixed by the clip duration at
/// <see cref="FramesPerSecond"/>), share one camera fitted to the union of posed bounds across all
/// frames, and follow discarded warm-up renders. Each clip also re-renders frame 0 once and checks
/// the bytes match. Scale is the importer calibration (0.103404 times XML scale on the root bind);
/// this scenario adds no scaling, no team colour, and no alpha-policy change.
/// </remarks>
public static class RonBhaProofScenario
{
    public const string InstallEnvironmentVariable = "RON_PATH";

    private const string OutputDirectoryName = "ron-bha-proof";
    private const string FramesDirectoryName = "frames";
    private const string WarmUpDirectoryName = "warmup";
    private const string HashesFileName = "hashes.txt";
    private const string GuideFileName = "validation_guide.md";

    private const int CaptureSize = 1024;
    private const int FramesPerSecond = 12;
    private const int MinFrames = 2;
    private const int MaxFrames = 240;
    private const int WarmUpRenders = 2;

    /// <summary>Smallest fraction of a frame that must differ from its corner pixel (the unit is drawn).</summary>
    private const double MinimumCoverageFraction = 0.01;

    private const string FfmpegFilter = "split[a][b];[a]palettegen[p];[b][p]paletteuse";
    private const int FfmpegTimeoutMs = 300_000;

    /// <summary>
    /// Diagnostic-only neck-visual hook (C14c): set to any non-empty value to append bind-pose
    /// versus walk-frame captures and pose-evidence text dumps to a proof run. Unset leaves the
    /// proof output byte-for-byte unchanged.
    /// </summary>
    public const string NeckVisualEnvironmentVariable = "RON_BHA_NECK_VISUAL";

    private const string NeckVisualDirectoryName = "neck-visual";
    private const int NeckVisualCaptureSize = 1024;
    private const int NeckVisualWarmUpRenders = 2;
    private static readonly int[] NeckVisualWalkFrames = [4, 5, 6, 7];

    private static readonly Mathematics.ColorRgbaF NeckVisualBlueBackground = new(0.2f, 0.4f, 0.9f, 1f);
    private static readonly Mathematics.ColorRgbaF NeckVisualWhiteBackground = new(0.95f, 0.95f, 0.95f, 1f);

    /// <summary>
    /// Presentation-only yaw about Z, the same three-quarter angle the BH3 bind-pose proof uses.
    /// It never alters geometry, scale, or texture.
    /// </summary>
    private const float CaptureYawRadians = -MathF.PI / 3f;

    internal const int ExitSetupError = 1;

    internal const int ExitCheckFailed = 5;

    /// <summary>
    /// The three proof clips. <c>CHAR_SLOG</c> is the horse archer walk; <c>CHAR_WALK</c> is its
    /// run and is deliberately not used here.
    /// </summary>
    public static readonly (string UnitKey, string Slot, string FileName, string Check)[] ClipPlan =
    [
        ("HOPLITE-DEFAULT-AGE0", "CHAR_IDLE1", "hoplite-idle",
            "Hoplite idle loop (CHAR_IDLE1, no Ranger): upright textured biped moving through the idle cycle " +
            "with head, neck, arms, and legs visible; no limb stretched, inverted, or detached; hoplite.tga " +
            "mapping stays coherent across frames"),
        ("HOPLITE-DEFAULT-AGE0", "CHAR_WALK", "hoplite-walk",
            "Hoplite walk loop (CHAR_WALK, no Ranger): stride visible in the legs and arms, head and neck " +
            "joints intact, shield and body textures stable across frames, no inverted or stretched limbs"),
        ("HORSEARCHER-DEFAULT-AGE0", "CHAR_SLOG", "horsearcher-walk",
            "Horse archer walk loop (CHAR_SLOG, no Ranger): all four horse legs step in sequence, rider " +
            "torso, head, and bow arm visible, caparison texture stays constant, no detached legs or inverted " +
            "bones"),
    ];

    public static int Run(GameInstallation installation, TestHarnessConfig config, ITestHarnessReporter reporter)
    {
        ArgumentNullException.ThrowIfNull(installation);
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(reporter);

        var ronRoot = Environment.GetEnvironmentVariable(InstallEnvironmentVariable);
        if (string.IsNullOrEmpty(ronRoot))
        {
            reporter.Error($"Missing {InstallEnvironmentVariable} pointing at a Rise of Nations install (source models and animations).");
            return ExitSetupError;
        }

        if (!Directory.Exists(ronRoot))
        {
            reporter.Error($"Rise of Nations install directory '{ronRoot}' does not exist.");
            return ExitSetupError;
        }

        // Unique per run: an existing run directory is refused, never reused or overwritten.
        var prefix = $"ron-c14c-{DateTime.Now:yyyyMMddTHHmmssfff}";
        var runDirectory = Path.Combine("artifacts", "proofs", OutputDirectoryName, prefix);
        if (Directory.Exists(runDirectory) || File.Exists(runDirectory))
        {
            reporter.Error($"Refusing to reuse existing run directory '{runDirectory}'.");
            return ExitSetupError;
        }

        var framesDirectory = Path.Combine(runDirectory, FramesDirectoryName);
        var warmupDirectory = Path.Combine(runDirectory, WarmUpDirectoryName);
        Directory.CreateDirectory(framesDirectory);
        Directory.CreateDirectory(warmupDirectory);
        reporter.Info($"RoN BHA proof run directory: {runDirectory}");

        using var game = new Game(installation, config.Renderer, new Configuration { NoAudio = true }, null);
        using var ronFileSystem = new DiskFileSystem(ronRoot);
        RonUnitCatalog catalog;
        try
        {
            catalog = new RonUnitCatalog(ronFileSystem);
        }
        catch (InvalidDataException exception)
        {
            reporter.Error($"Rise of Nations unit catalog failed to load: {exception.Message}");
            return ExitSetupError;
        }

        var gameLoadContext = game.AssetStore.LoadContext;
        var loadContext = new AssetLoadContext(
            new CompositeFileSystem(gameLoadContext.FileSystem, ronFileSystem),
            gameLoadContext.Language,
            gameLoadContext.GraphicsDevice,
            gameLoadContext.StandardGraphicsResources,
            gameLoadContext.ShaderResources,
            gameLoadContext.ShaderSetStore,
            gameLoadContext.AssetStore);

        var tally = new Tally();
        var passed = new List<ClipReport>();
        foreach (var clip in ClipPlan)
        {
            var report = CaptureClip(game, ronFileSystem, catalog, loadContext, clip, framesDirectory, warmupDirectory, reporter, tally);
            if (report is null)
            {
                tally.FailedClips++;
                continue;
            }

            passed.Add(report);
        }

        var hashLines = new List<string>();
        foreach (var report in passed)
        {
            hashLines.AddRange(report.HashLines);
        }

        // GIFs only for clips that passed validation and frame checks; a failed clip never produces one.
        foreach (var report in passed)
        {
            var gifName = $"{report.FileName}.gif";
            var gifPath = Path.Combine(runDirectory, gifName);
            if (RenderGif(framesDirectory, $"{report.FileName}-*.png", FramesPerSecond, gifPath, reporter))
            {
                hashLines.Add($"{gifName}\t{Sha256Hex(gifPath)}");
            }
            else
            {
                tally.GifFailures++;
            }
        }

        var hashesPath = Path.Combine(runDirectory, HashesFileName);
        File.WriteAllLines(hashesPath, hashLines);
        reporter.Info($"Hashes (relative paths, no run-specific text; diff two runs' files directly): {hashesPath}");

        var guidePath = Path.Combine(runDirectory, GuideFileName);
        WriteValidationGuide(guidePath, passed, tally);
        reporter.Info($"Validation guide: {guidePath}");

        var failed = tally.FailedClips > 0 || tally.GifFailures > 0;
        reporter.Info(
            $"Clips captured: {passed.Count} of {ClipPlan.Length}. " +
            $"Missing animation targets: {MissingTargetsSummary(tally)}. Mismatched bones: {tally.MismatchedBones}. " +
            $"Missing textures: {tally.MissingTextures}. Empty frames: {tally.EmptyFrames}. " +
            $"Static clips: {tally.StaticClips}. Repeat-render mismatches: {tally.DeterminismFailures}. " +
            $"GIF failures: {tally.GifFailures}.");

        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable(NeckVisualEnvironmentVariable)))
        {
            int diagnosticFailures;
            try
            {
                diagnosticFailures = CaptureNeckVisualDiagnostic(game, ronFileSystem, catalog, loadContext, runDirectory, reporter);
            }
            catch (Exception exception)
            {
                reporter.Error($"Neck-visual diagnostic crashed: {exception.GetType().Name}: {exception.Message}");
                diagnosticFailures = 1;
            }

            reporter.Info(
                $"Neck-visual diagnostic ({NeckVisualEnvironmentVariable} set): {diagnosticFailures} failed capture groups; " +
                $"evidence under {Path.Combine(runDirectory, NeckVisualDirectoryName)}.");
        }

        return failed ? ExitCheckFailed : 0;
    }

    /// <summary>Zero only when every clip passed validation; otherwise the count is labelled as unvalidated.</summary>
    private static string MissingTargetsSummary(Tally tally)
    {
        return tally.ValidatedClips == ClipPlan.Length
            ? $"0 (validated on all {ClipPlan.Length} clips)"
            : $"{tally.MissingTargets.ToString(CultureInfo.InvariantCulture)} counted, unvalidated on {ClipPlan.Length - tally.ValidatedClips} of {ClipPlan.Length} clips";
    }

    private static ClipReport? CaptureClip(
        Game game,
        FileSystem ronFileSystem,
        RonUnitCatalog catalog,
        AssetLoadContext loadContext,
        (string UnitKey, string Slot, string FileName, string Check) clip,
        string framesDirectory,
        string warmupDirectory,
        ITestHarnessReporter reporter,
        Tally tally)
    {
        var label = $"{clip.UnitKey}#slot={clip.Slot}";
        var subject = "resolving the unit";
        try
        {
            RonUnitResolveResult resolution;
            try
            {
                resolution = catalog.ResolveUnit(clip.UnitKey);
            }
            catch (InvalidDataException exception)
            {
                reporter.Error($"[{label}] unit is not in the Rise of Nations catalog: {exception.Message}");
                return null;
            }

            foreach (var diagnostic in resolution.Diagnostics.Entries)
            {
                reporter.Info(
                    $"[{label}] resolve {diagnostic.Status} {diagnostic.Reason} {diagnostic.Path}" +
                    (diagnostic.Slot is null ? string.Empty : $" slot {diagnostic.Slot}"));
            }

            var binding = resolution.Binding;
            if (binding is null || binding.ResolvedModelPath is null)
            {
                reporter.Error($"[{label}] unit has no usable model binding (asset_missing or malformed row).");
                return null;
            }

            if (binding.ResolvedTexturePath is null)
            {
                tally.MissingTextures++;
                reporter.Error($"[{label}] texture '{binding.TexturePath}' is unresolved; the proof requires textured frames.");
                return null;
            }

            var slotBinding = binding.Animations.FirstOrDefault(
                animation => string.Equals(animation.Slot, clip.Slot, StringComparison.Ordinal));
            if (slotBinding is null)
            {
                reporter.Error($"[{label}] slot '{clip.Slot}' is not carried by the unit's binding.");
                return null;
            }

            reporter.Info(
                $"[{label}] slot resolved: symbolic '{slotBinding.SymbolicName}' -> clip " +
                $"'{slotBinding.ResolvedClipPath ?? "unresolved"}'.");

            subject = $"importing the model of '{clip.UnitKey}'";
            var modelDiagnostics = new ExternalImportDiagnostics();
            var modelImporter = new RonModelImporter(modelDiagnostics);
            var importedModel = modelImporter.ImportUnit(binding, new AssetImportContext(ronFileSystem, language: null));
            foreach (var diagnostic in modelDiagnostics.Entries)
            {
                reporter.Info($"[{label}] model import {diagnostic.Status} {diagnostic.Reason} {diagnostic.Path}");
            }

            if (importedModel is null)
            {
                reporter.Error($"[{label}] Rise of Nations model import returned null for '{binding.ResolvedModelPath}'.");
                return null;
            }

            if (modelDiagnostics.Entries.Any(entry => entry.Reason == RonModelImporter.TextureMissingReason))
            {
                tally.MissingTextures++;
                reporter.Error($"[{label}] model imported untextured (texture_missing).");
                return null;
            }

            // Individually textured: every mesh of the unit must carry its own bound base colour.
            var meshes = importedModel.SubObjects.Select(subObject => subObject.RenderObject).OfType<ImportedMesh>().ToList();
            var texturedMeshes = meshes.Count(mesh => mesh.Materials.Any(material => material.PbrMetallicRoughness?.BaseColorTexture is not null));
            if (meshes.Count == 0 || texturedMeshes != meshes.Count)
            {
                tally.MissingTextures += meshes.Count == 0 ? 1 : meshes.Count - texturedMeshes;
                reporter.Error($"[{label}] {meshes.Count - texturedMeshes} of {meshes.Count} meshes have no base colour texture.");
                return null;
            }

            subject = $"importing clip '{slotBinding.ResolvedClipPath}'";
            var clipDiagnostics = new ExternalImportDiagnostics();
            var animationImporter = new RonAnimationImporter(clipDiagnostics);
            var importedAnimation = animationImporter.ImportSlot(binding, clip.Slot, new AssetImportContext(ronFileSystem, language: null));
            foreach (var diagnostic in clipDiagnostics.Entries)
            {
                reporter.Info($"[{label}] clip import {diagnostic.Status} {diagnostic.Reason} {diagnostic.Path}");
            }

            if (importedAnimation is null)
            {
                reporter.Error($"[{label}] clip import returned null; the slot was not converted.");
                return null;
            }

            subject = $"materializing '{clip.UnitKey}' and '{clip.Slot}'";
            var animation = ImportedAnimationMaterializer.Materialize(importedAnimation);
            var model = ImportedModelMaterializer.MaterializeModel(importedModel, loadContext);

            subject = $"validating animation targets of '{clip.Slot}'";
            var targets = ValidateTargets(model, animation);
            tally.MismatchedBones += targets.Mismatched;
            if (targets.BindError is not null)
            {
                reporter.Error($"[{label}] Bind failed; missing targets unvalidated: {targets.BindError}");
                return null;
            }

            reporter.Info(
                $"[{label}] targets: {targets.Channels} channels, {targets.Targeted} of {targets.BoneCount} bones targeted, " +
                $"{targets.BoundClips} clips bound.");
            if (targets.Missing > 0 || targets.Mismatched > 0)
            {
                tally.MissingTargets += targets.Missing;
                reporter.Error(
                    $"[{label}] Missing animation targets: {targets.Missing}; mismatched bones: {targets.Mismatched} " +
                    "(clip not captured).");
                return null;
            }

            // Zero is reported only here, after the bind and the bone-coverage checks have both passed.
            tally.ValidatedClips++;
            reporter.Info($"[{label}] Missing animation targets: 0 (validated: {targets.Channels} channels bound, {targets.BoneCount} bones).");

            var duration = (float)animation.Duration.TotalSeconds;
            if (!float.IsFinite(duration) || duration <= 0f)
            {
                reporter.Error($"[{label}] clip duration {duration} is not a positive finite time.");
                return null;
            }

            var frameCount = Math.Clamp((int)Math.Round(duration * FramesPerSecond), MinFrames, MaxFrames);
            var times = new float[frameCount];
            for (var i = 0; i < frameCount; i++)
            {
                times[i] = i * duration / frameCount;
            }

            var world = Matrix4x4.CreateRotationZ(CaptureYawRadians);

            subject = $"framing '{clip.Slot}' over {frameCount} fixed poses";
            AxisAlignedBoundingBox? fit = null;
            foreach (var seconds in times)
            {
                var posed = PosedBounds(model, importedModel, animation, world, seconds, loadContext);
                fit = fit is { } current ? AxisAlignedBoundingBox.CreateMerged(current, posed) : posed;
            }

            if (fit is not { } fitBounds)
            {
                reporter.Error($"[{label}] no posed bounds were produced.");
                return null;
            }

            var options = new StandaloneCaptureOptions(
                Background: new Mathematics.ColorRgbaF(0.2f, 0.4f, 0.9f, 1f),
                CameraFitBounds: fitBounds);

            subject = $"warming up renders of '{clip.FileName}'";
            for (var w = 0; w < WarmUpRenders; w++)
            {
                var warmPath = GuardedCapturePath(warmupDirectory, $"{clip.FileName}-warmup-{w}.png");
                RenderFrame(game, model, animation, world, 0f, loadContext, warmPath, options);
            }

            subject = $"capturing frames of '{clip.FileName}'";
            var hashLines = new List<string>(frameCount);
            var frameHashes = new List<string>(frameCount);
            var frameFiles = new List<string>(frameCount);
            for (var i = 0; i < frameCount; i++)
            {
                var name = $"{clip.FileName}-{i:000}.png";
                var path = Path.Combine(framesDirectory, name);
                RenderFrame(game, model, animation, world, times[i], loadContext, path, options);
                if (!File.Exists(path) || new FileInfo(path).Length == 0)
                {
                    reporter.Error($"[{label}] frame '{path}' was not written.");
                    return null;
                }

                var sha = Sha256Hex(path);
                frameHashes.Add(sha);
                frameFiles.Add(path);
                hashLines.Add($"{FramesDirectoryName}/{name}\t{sha}");
            }

            subject = $"checking coverage and motion of '{clip.FileName}'";
            var minCoverage = double.PositiveInfinity;
            foreach (var path in frameFiles)
            {
                minCoverage = Math.Min(minCoverage, MeasureCoverage(path));
            }

            if (minCoverage < MinimumCoverageFraction)
            {
                tally.EmptyFrames++;
                reporter.Error(
                    $"[{label}] an empty frame: minimum coverage {Pct(minCoverage)} is below {Pct(MinimumCoverageFraction)}.");
                return null;
            }

            var distinct = frameHashes.Distinct(StringComparer.Ordinal).Count();
            if (distinct < 2)
            {
                tally.StaticClips++;
                reporter.Error($"[{label}] all {frameCount} frames are byte-identical; the clip shows no motion.");
                return null;
            }

            // Within-run determinism: re-render frame 0 and require identical bytes. The repeat
            // render is kept in the run-local warm-up directory, never deleted, and excluded from
            // the hashes manifest used for deterministic comparisons.
            subject = $"repeat-rendering frame 0 of '{clip.FileName}'";
            var repeatPath = GuardedCapturePath(warmupDirectory, $"{clip.FileName}-repeat.png");
            RenderFrame(game, model, animation, world, times[0], loadContext, repeatPath, options);
            var repeatSha = Sha256Hex(repeatPath);
            if (!string.Equals(repeatSha, frameHashes[0], StringComparison.Ordinal))
            {
                tally.DeterminismFailures++;
                reporter.Error($"[{label}] repeat render of frame 0 differs from the first render.");
                return null;
            }

            reporter.Info(
                $"[{label}] captured {frameCount} frames at {FramesPerSecond} fps ({duration.ToString("0.####", CultureInfo.InvariantCulture)} s clip), " +
                $"min coverage {Pct(minCoverage)}, {distinct} distinct frames, repeat render identical.");
            return new ClipReport(clip.FileName, clip.Check, frameCount, hashLines);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            reporter.Error($"[{label}] failed while {subject}: {exception.GetType().Name}: {exception.Message}");
            return null;
        }
    }

    /// <summary>
    /// Validates every channel of the clip against the model. Direct-index channels out of range
    /// are omitted by <see cref="ModelAnimation.Bind(Model)"/> with a warning, so the bound clip
    /// count is compared against the channel count; a bone with no channel is a mismatch.
    /// </summary>
    private static TargetValidation ValidateTargets(Model model, ModelAnimation animation)
    {
        var boneCount = model.BoneHierarchy.Bones.Length;
        var targeted = new HashSet<int>();
        var nonDirect = 0;
        foreach (var channel in animation.Channels)
        {
            if (channel.Target.Kind != ModelAnimationTargetKind.DirectIndex)
            {
                nonDirect++;
                continue;
            }

            var index = channel.Target.DirectIndex;
            if (index >= 0 && index < boneCount)
            {
                targeted.Add(index);
            }
        }

        var mismatched = boneCount - targeted.Count;
        try
        {
            var bound = animation.Bind(model);
            var omitted = animation.Channels.Length - bound.Clips.Length;
            return new TargetValidation(
                Channels: animation.Channels.Length,
                BoneCount: boneCount,
                Targeted: targeted.Count,
                BoundClips: bound.Clips.Length,
                Missing: nonDirect + omitted,
                Mismatched: mismatched,
                BindError: null);
        }
        catch (Exception exception) when (exception is InvalidDataException or NotSupportedException or ArgumentException or InvalidOperationException or KeyNotFoundException)
        {
            return new TargetValidation(
                Channels: animation.Channels.Length,
                BoneCount: boneCount,
                Targeted: targeted.Count,
                BoundClips: 0,
                Missing: Math.Max(1, nonDirect),
                Mismatched: mismatched,
                BindError: $"{exception.GetType().Name}: {exception.Message}");
        }
    }

    /// <summary>
    /// Bounding box of the model's posed vertices at one time, in world space. Mirrors the
    /// deformation used by the animated proof stages so the shared camera fits the real pose.
    /// A null animation skips stepping: the bounds are the rest (bind) pose.
    /// </summary>
    private static AxisAlignedBoundingBox PosedBounds(
        Model model,
        ImportedModel imported,
        ModelAnimation? animation,
        Matrix4x4 world,
        float seconds,
        AssetLoadContext loadContext)
    {
        var min = new Vector3(float.MaxValue);
        var max = new Vector3(float.MinValue);
        var bones = model.BoneHierarchy.Bones;

        using var instance = model.CreateInstance(loadContext);
        if (animation is not null)
        {
            PlayToTime(instance, animation, seconds);
        }

        instance.Update(TimeInterval.Zero);

        var relative = instance.RelativeBoneTransforms;
        for (var i = 0; i < model.SubObjects.Length && i < imported.SubObjects.Count; i++)
        {
            if (imported.SubObjects[i].RenderObject is not ImportedMesh mesh)
            {
                continue;
            }

            var boneIndex = model.SubObjects[i].Bone.Index;
            if (mesh.IsSkinned)
            {
                foreach (var vertex in mesh.Vertices)
                {
                    var deformed =
                        Vector3.Transform(vertex.Position, bones[vertex.BoneIndex0].InverseBindMatrix * relative[vertex.BoneIndex0]) * vertex.BoneWeight0
                        + Vector3.Transform(vertex.Position, bones[vertex.BoneIndex1].InverseBindMatrix * relative[vertex.BoneIndex1]) * vertex.BoneWeight1
                        + Vector3.Transform(vertex.Position, bones[vertex.BoneIndex2].InverseBindMatrix * relative[vertex.BoneIndex2]) * vertex.BoneWeight2
                        + Vector3.Transform(vertex.Position, bones[vertex.BoneIndex3].InverseBindMatrix * relative[vertex.BoneIndex3]) * vertex.BoneWeight3;
                    var position = Vector3.Transform(deformed, world);
                    min = Vector3.Min(min, position);
                    max = Vector3.Max(max, position);
                }
            }
            else
            {
                var rigid = relative[boneIndex] * world;
                foreach (var vertex in mesh.Vertices)
                {
                    var position = Vector3.Transform(vertex.Position, rigid);
                    min = Vector3.Min(min, position);
                    max = Vector3.Max(max, position);
                }
            }
        }

        return new AxisAlignedBoundingBox(min, max);
    }

    /// <summary>
    /// Renders one frame at a fixed time. The pose is built from the rest pose by stepping a fresh
    /// animation instance to <paramref name="seconds"/> in equal steps, so each frame depends only on
    /// its time, never on the frames before it.
    /// </summary>
    private static void RenderFrame(
        Game game,
        Model model,
        ModelAnimation animation,
        Matrix4x4 world,
        float seconds,
        AssetLoadContext loadContext,
        string path,
        StandaloneCaptureOptions options)
    {
        var subjects = new List<(Model Model, Matrix4x4 WorldMatrix, Action<ModelInstance>? ConfigureInstance)>
        {
            (model, world, instance => PlayToTime(instance, animation, seconds)),
        };
        StandaloneModelCapture.Capture(game, subjects, loadContext, path, new Size(CaptureSize, CaptureSize), options);
    }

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

    /// <summary>
    /// Fraction of pixels that differ from the frame's corner pixel. The corner is background, so a
    /// frame with no drawn unit measures zero and fails the empty-frame check.
    /// </summary>
    private static double MeasureCoverage(string path)
    {
        using var image = SixLabors.ImageSharp.Image.Load<SixLabors.ImageSharp.PixelFormats.Rgba32>(path);
        var corner = image[0, 0];
        long differing = 0;
        for (var y = 0; y < image.Height; y++)
        {
            for (var x = 0; x < image.Width; x++)
            {
                if (!image[x, y].Equals(corner))
                {
                    differing++;
                }
            }
        }

        return differing / (double)((long)image.Width * image.Height);
    }

    private static string Sha256Hex(string path)
    {
        return Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();
    }

    private static string Pct(double fraction)
    {
        return (fraction * 100.0).ToString("F2", CultureInfo.InvariantCulture) + "%";
    }

    private static bool RenderGif(string framesDirectory, string pattern, int framesPerSecond, string gifPath, ITestHarnessReporter reporter)
    {
        var startInfo = new ProcessStartInfo("ffmpeg") { UseShellExecute = false };
        foreach (var argument in new[]
                 {
                     "-y",
                     "-loglevel", "error",
                     "-framerate", framesPerSecond.ToString(CultureInfo.InvariantCulture),
                     "-pattern_type", "glob",
                     "-i", Path.Combine(framesDirectory, pattern),
                     "-vf", FfmpegFilter,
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

            if (process.ExitCode != 0 || !File.Exists(gifPath))
            {
                reporter.Error($"ffmpeg exited with {process.ExitCode} and did not produce '{gifPath}'.");
                return false;
            }

            reporter.Info($"GIF {gifPath} sha256 {Sha256Hex(gifPath)}");
            return true;
        }
        catch (Win32Exception exception)
        {
            reporter.Error($"ffmpeg is unavailable ({exception.Message}); '{gifPath}' was not written.");
            return false;
        }
    }

    private static void WriteValidationGuide(string guidePath, IReadOnlyList<ClipReport> passed, Tally tally)
    {
        using var writer = new StreamWriter(guidePath);
        writer.WriteLine("# RoN BHA proof (C14c) - validation guide");
        writer.WriteLine();
        writer.WriteLine("Every clip comes from DiskFileSystem(RON_PATH) -> RonUnitCatalog.ResolveUnit (named CHAR_* slot)");
        writer.WriteLine("-> RonModelImporter.ImportUnit and RonAnimationImporter.ImportSlot (topology-validated) ->");
        writer.WriteLine("ImportedModelMaterializer / ImportedAnimationMaterializer -> ModelAnimation.Bind -> StandaloneModelCapture.");
        writer.WriteLine("The Generals install is the rendering host only. No Generals Ranger is loaded or drawn.");
        writer.WriteLine("Scale is the importer calibration (0.103404 x XML scale on the root bind); no per-subject scaling,");
        writer.WriteLine("team colour, or alpha-policy change. The camera is one fit over the union of posed bounds across");
        writer.WriteLine("every frame of the clip, so it is stable across frames; the presentation yaw is -60 degrees about Z.");
        writer.WriteLine("Frames sample fixed times i * duration / N; each frame is rendered from a fresh animation instance.");
        writer.WriteLine("Two discarded warm-up renders precede each clip; frame 0 is rendered again and must match byte-for-byte.");
        writer.WriteLine();
        writer.WriteLine($"Animation targets are validated before any frame is rendered. Missing targets: {MissingTargetsSummary(tally)}; mismatched bones: {tally.MismatchedBones}.");
        writer.WriteLine();
        writer.WriteLine("## Clips");
        writer.WriteLine();
        foreach (var report in passed)
        {
            writer.WriteLine($"- `{report.FileName}`: {report.FrameCount} frames under `{FramesDirectoryName}/{report.FileName}-NNN.png`, plus `{report.FileName}.gif`. {report.Check}");
        }

        writer.WriteLine();
        writer.WriteLine("Automated checks establish target validity, texture binding, non-empty coverage, frame motion, and");
        writer.WriteLine("within-run repeat determinism. They do not establish visual correctness: a person must still review the frames.");
        writer.WriteLine($"Clips that failed any check produce no frames entry above (failed clips: {tally.FailedClips}).");
        writer.WriteLine($"Warm-up and repeat renders are kept under `{WarmUpDirectoryName}/` as run-local evidence and are excluded");
        writer.WriteLine($"from {HashesFileName}.");
    }

    /// <summary>
    /// Diagnostic-only neck-visual captures, appended to a proof run when
    /// <see cref="NeckVisualEnvironmentVariable"/> is set. The hoplite model and its CHAR_WALK
    /// clip are imported fresh and target-validated exactly like the proof clips, then rendered
    /// as: the bind pose (rest pose, no animation instance configured) and walk frames 004-007
    /// (the proof's own sampling formula, so walk-NNN matches a plain run's hoplite-walk-NNN) under
    /// one shared camera fitted to the union of those five posed bounds, on blue and white
    /// backgrounds; the same walk frames again under the proof's all-frames camera (bind only when
    /// its bounds fit inside that fit box, so nothing is cropped); and the bind pose with a cloned
    /// double-sided material (diagnostic only; the shipped import keeps its opaque single-sided
    /// policy). Side-by-side pair images compose the captured pixels without modification,
    /// pose-evidence text dumps record the engine bone transforms and deformed vertex positions at
    /// the exact capture times, and metrics.txt records coverage, enclosed-background pixels,
    /// pixel differences, and SHA-256 per file. No geometry, mask, or alpha-policy change; the
    /// images show pose and sidedness dependence only and never establish source-geometry
    /// causality on their own.
    /// </summary>
    /// <returns>The number of failed capture groups.</returns>
    private static int CaptureNeckVisualDiagnostic(
        Game game,
        FileSystem ronFileSystem,
        RonUnitCatalog catalog,
        AssetLoadContext loadContext,
        string runDirectory,
        ITestHarnessReporter reporter)
    {
        const string unitKey = "HOPLITE-DEFAULT-AGE0";
        const string walkSlot = "CHAR_WALK";
        var label = $"neck-visual {unitKey}";
        var failures = 0;

        var outputDirectory = Path.Combine(runDirectory, NeckVisualDirectoryName);
        var framesDirectory = Path.Combine(outputDirectory, "frames");
        var proofCameraDirectory = Path.Combine(framesDirectory, "proof-camera");
        var pairsDirectory = Path.Combine(outputDirectory, "pairs");
        var poseEvidenceDirectory = Path.Combine(outputDirectory, "pose-evidence");
        var warmupDirectory = Path.Combine(outputDirectory, "warmup");
        Directory.CreateDirectory(framesDirectory);
        Directory.CreateDirectory(proofCameraDirectory);
        Directory.CreateDirectory(pairsDirectory);
        Directory.CreateDirectory(poseEvidenceDirectory);
        Directory.CreateDirectory(warmupDirectory);

        RonUnitResolveResult resolution;
        try
        {
            resolution = catalog.ResolveUnit(unitKey);
        }
        catch (InvalidDataException exception)
        {
            reporter.Error($"[{label}] unit is not in the Rise of Nations catalog: {exception.Message}");
            return 1;
        }

        foreach (var diagnostic in resolution.Diagnostics.Entries)
        {
            reporter.Info(
                $"[{label}] resolve {diagnostic.Status} {diagnostic.Reason} {diagnostic.Path}" +
                (diagnostic.Slot is null ? string.Empty : $" slot {diagnostic.Slot}"));
        }

        var binding = resolution.Binding;
        if (binding is null || binding.ResolvedModelPath is null)
        {
            reporter.Error($"[{label}] no usable model binding (asset_missing or malformed row).");
            return 1;
        }

        var walkBinding = binding.Animations.FirstOrDefault(
            animation => string.Equals(animation.Slot, walkSlot, StringComparison.Ordinal));
        if (walkBinding is null)
        {
            reporter.Error($"[{label}] slot '{walkSlot}' is not carried by the unit's binding.");
            return 1;
        }

        var modelDiagnostics = new ExternalImportDiagnostics();
        var imported = new RonModelImporter(modelDiagnostics).ImportUnit(binding, new AssetImportContext(ronFileSystem, language: null));
        if (imported is null)
        {
            reporter.Error($"[{label}] Rise of Nations model import returned null for '{binding.ResolvedModelPath}'.");
            return 1;
        }

        var meshes = imported.SubObjects.Select(subObject => subObject.RenderObject).OfType<ImportedMesh>().ToList();
        if (meshes.Count == 0 || meshes.Any(mesh => !mesh.Materials.Any(material => material.PbrMetallicRoughness?.BaseColorTexture is not null)))
        {
            reporter.Error($"[{label}] model has meshes without a base colour texture; the diagnostic requires textured frames.");
            return 1;
        }

        var importedAnimation = new RonAnimationImporter(new ExternalImportDiagnostics())
            .ImportSlot(binding, walkSlot, new AssetImportContext(ronFileSystem, language: null));
        if (importedAnimation is null)
        {
            reporter.Error($"[{label}] clip import of '{walkBinding.ResolvedClipPath}' returned null.");
            return 1;
        }

        var model = ImportedModelMaterializer.MaterializeModel(imported, loadContext);
        var animation = ImportedAnimationMaterializer.Materialize(importedAnimation);
        var targets = ValidateTargets(model, animation);
        if (targets.BindError is not null || targets.Missing > 0 || targets.Mismatched > 0)
        {
            reporter.Error(
                $"[{label}] animation validation failed (bind: {targets.BindError ?? "ok"}, missing: {targets.Missing}, " +
                $"mismatched: {targets.Mismatched}); no neck-visual captures.");
            return 1;
        }

        var duration = (float)animation.Duration.TotalSeconds;
        if (!float.IsFinite(duration) || duration <= 0f)
        {
            reporter.Error($"[{label}] clip duration {duration} is not a positive finite time.");
            return 1;
        }

        // The proof's own sampling formula, so walk-NNN here matches hoplite-walk-NNN.png of a
        // plain run pose for pose.
        var frameCount = Math.Clamp((int)Math.Round(duration * FramesPerSecond), MinFrames, MaxFrames);
        if (frameCount <= NeckVisualWalkFrames.Max())
        {
            reporter.Error(
                $"[{label}] clip has {frameCount} frames; requested walk frames " +
                $"{string.Join(", ", NeckVisualWalkFrames)} are out of range.");
            return 1;
        }

        var times = new float[frameCount];
        for (var i = 0; i < frameCount; i++)
        {
            times[i] = i * duration / frameCount;
        }

        var world = Matrix4x4.CreateRotationZ(CaptureYawRadians);
        var bindBounds = PosedBounds(model, imported, null, world, 0f, loadContext);
        var walkBounds = new Dictionary<int, AxisAlignedBoundingBox>();
        foreach (var index in NeckVisualWalkFrames)
        {
            walkBounds[index] = PosedBounds(model, imported, animation, world, times[index], loadContext);
        }

        // Same accumulation order as the proof clip pass (sequential merge over every frame
        // time), so the proof-camera captures reproduce a plain run's framing exactly.
        AxisAlignedBoundingBox? proofFit = null;
        foreach (var seconds in times)
        {
            var posed = PosedBounds(model, imported, animation, world, seconds, loadContext);
            proofFit = proofFit is { } current ? AxisAlignedBoundingBox.CreateMerged(current, posed) : posed;
        }

        if (proofFit is not { } proofFitBounds)
        {
            reporter.Error($"[{label}] no posed bounds were produced.");
            return 1;
        }

        var sharedFit = bindBounds;
        foreach (var index in NeckVisualWalkFrames)
        {
            sharedFit = AxisAlignedBoundingBox.CreateMerged(sharedFit, walkBounds[index]);
        }

        // The bind pose is only captured under the proof's camera when it fits inside that fit
        // box; a partially outside bind pose would be cropped and the capture would mislead.
        const float containmentEpsilon = 0.5f;
        var bindInsideProofCamera = BoundsInside(proofFitBounds, bindBounds, containmentEpsilon);
        reporter.Info(
            $"[{label}] shared-camera fit {DescribeBounds(sharedFit)}; proof all-frames fit {DescribeBounds(proofFitBounds)}; " +
            $"bind bounds {DescribeBounds(bindBounds)}; bind inside proof camera: {bindInsideProofCamera}; " +
            $"walk frames {string.Join(", ", NeckVisualWalkFrames)} of {frameCount} at times " +
            $"{string.Join(", ", NeckVisualWalkFrames.Select(index => FormatFloat(times[index])))} s; " +
            $"yaw {FormatFloat(CaptureYawRadians)} rad, {NeckVisualCaptureSize}x{NeckVisualCaptureSize}, " +
            $"default world lighting, backgrounds blue {DescribeColor(NeckVisualBlueBackground)} / " +
            $"white {DescribeColor(NeckVisualWhiteBackground)}.");

        // Structured text evidence for the source evaluator: engine relative/absolute bone
        // transforms and deformed vertex positions at the exact capture times.
        var poseEvidencePaths = new List<string>();
        try
        {
            var bindEvidencePath = Path.Combine(poseEvidenceDirectory, "hoplite-bind.txt");
            WritePoseEvidence(model, imported, null, world, 0f, loadContext, bindEvidencePath, duration);
            poseEvidencePaths.Add(bindEvidencePath);
            foreach (var index in NeckVisualWalkFrames)
            {
                var walkEvidencePath = Path.Combine(poseEvidenceDirectory, $"hoplite-walk-{index:000}.txt");
                WritePoseEvidence(model, imported, animation, world, times[index], loadContext, walkEvidencePath, duration);
                poseEvidencePaths.Add(walkEvidencePath);
            }

            reporter.Info($"[{label}] pose evidence (engine bone transforms and deformed vertices at capture times): {poseEvidenceDirectory}");
        }
        catch (Exception exception)
        {
            reporter.Error($"[{label}] pose evidence dump failed: {exception.GetType().Name}: {exception.Message}");
            failures++;
        }

        Model? doubleSidedModel = null;
        try
        {
            doubleSidedModel = ImportedModelMaterializer.MaterializeModel(CloneDoubleSided(imported), loadContext);
        }
        catch (Exception exception)
        {
            reporter.Error($"[{label}] double-sided diagnostic materialization failed: {exception.GetType().Name}: {exception.Message}");
            failures++;
        }

        var warmupPaths = new List<string>();
        for (var w = 0; w < NeckVisualWarmUpRenders; w++)
        {
            var warmPath = GuardedCapturePath(warmupDirectory, $"hoplite-warmup-{w}.png");
            RenderNeckVisualFrame(game, model, world, loadContext, warmPath,
                NeckVisualOptions(NeckVisualBlueBackground, sharedFit), null);
            warmupPaths.Add(warmPath);
            if (doubleSidedModel is not null)
            {
                var warmDoubleSidedPath = GuardedCapturePath(warmupDirectory, $"hoplite-warmup-doublesided-{w}.png");
                RenderNeckVisualFrame(game, doubleSidedModel, world, loadContext, warmDoubleSidedPath,
                    NeckVisualOptions(NeckVisualBlueBackground, sharedFit), null);
                warmupPaths.Add(warmDoubleSidedPath);
            }
        }

        var backgrounds = new[] { ("blue", NeckVisualBlueBackground), ("white", NeckVisualWhiteBackground) };
        var captures = new List<(string Name, Model Model, Action<ModelInstance>? Configure, AxisAlignedBoundingBox Fit, Mathematics.ColorRgbaF Background, string SubDirectory)>();
        foreach (var (backgroundLabel, background) in backgrounds)
        {
            captures.Add(($"hoplite-bind-{backgroundLabel}", model, null, sharedFit, background, "frames"));
            foreach (var index in NeckVisualWalkFrames)
            {
                captures.Add((
                    $"hoplite-walk-{index:000}-{backgroundLabel}",
                    model,
                    instance => PlayToTime(instance, animation, times[index]),
                    sharedFit,
                    background,
                    "frames"));
            }
        }

        if (doubleSidedModel is not null)
        {
            foreach (var (backgroundLabel, background) in backgrounds)
            {
                captures.Add(($"hoplite-bind-doublesided-{backgroundLabel}", doubleSidedModel, null, sharedFit, background, "frames"));
                foreach (var index in NeckVisualWalkFrames)
                {
                    captures.Add((
                        $"hoplite-walk-{index:000}-doublesided-{backgroundLabel}",
                        doubleSidedModel,
                        instance => PlayToTime(instance, animation, times[index]),
                        sharedFit,
                        background,
                        "frames"));
                }
            }
        }

        if (bindInsideProofCamera)
        {
            captures.Add(("hoplite-bind-blue", model, null, proofFitBounds, NeckVisualBlueBackground, "frames/proof-camera"));
        }
        else
        {
            reporter.Error(
                $"[{label}] blocker: the bind bounds do not fit the proof camera fit box, so no bind capture is written " +
                "under frames/proof-camera (it would be cropped); use the shared-camera bind captures.");
            failures++;
        }

        foreach (var index in NeckVisualWalkFrames)
        {
            captures.Add((
                $"hoplite-walk-{index:000}-blue",
                model,
                instance => PlayToTime(instance, animation, times[index]),
                proofFitBounds,
                NeckVisualBlueBackground,
                "frames/proof-camera"));
        }

        var writtenPaths = new List<string>();
        foreach (var capture in captures)
        {
            var path = Path.Combine(outputDirectory, capture.SubDirectory, $"{capture.Name}.png");
            try
            {
                RenderNeckVisualFrame(game, capture.Model, world, loadContext, path, NeckVisualOptions(capture.Background, capture.Fit), capture.Configure);
            }
            catch (Exception exception)
            {
                reporter.Error($"[{label}] capture '{path}' failed: {exception.GetType().Name}: {exception.Message}");
                failures++;
                continue;
            }

            if (!File.Exists(path) || new FileInfo(path).Length == 0)
            {
                reporter.Error($"[{label}] capture '{path}' was not written.");
                failures++;
                continue;
            }

            writtenPaths.Add(path);
            reporter.Info($"[{label}] captured {path}");
        }

        // Within-run determinism: the shared-camera bind pose renders again and must match
        // byte-for-byte. The repeat render is kept beside the warm-ups, never deleted.
        var bindBluePath = Path.Combine(framesDirectory, "hoplite-bind-blue.png");
        var repeatPath = string.Empty;
        if (File.Exists(bindBluePath))
        {
            try
            {
                repeatPath = GuardedCapturePath(warmupDirectory, "hoplite-repeat-bind-blue.png");
                RenderNeckVisualFrame(game, model, world, loadContext, repeatPath, NeckVisualOptions(NeckVisualBlueBackground, sharedFit), null);
                if (string.Equals(Sha256Hex(repeatPath), Sha256Hex(bindBluePath), StringComparison.Ordinal))
                {
                    reporter.Info($"[{label}] repeat render of the bind pose matches byte-for-byte: {repeatPath}");
                }
                else
                {
                    reporter.Error($"[{label}] repeat render of the bind pose differs from the first render.");
                    failures++;
                }
            }
            catch (Exception exception)
            {
                reporter.Error($"[{label}] repeat render failed: {exception.GetType().Name}: {exception.Message}");
                failures++;
            }
        }

        var metricLines = new List<string>();
        foreach (var path in writtenPaths)
        {
            var relative = Path.GetRelativePath(outputDirectory, path);
            var (coverage, enclosed) = MeasureFrameMetrics(path);
            metricLines.Add(
                $"{relative}\tcoverage {coverage.ToString("0.00%", CultureInfo.InvariantCulture)}\t" +
                $"enclosed-background {enclosed.ToString(CultureInfo.InvariantCulture)}\tsha256 {Sha256Hex(path)}");
        }

        foreach (var path in poseEvidencePaths)
        {
            metricLines.Add($"{Path.GetRelativePath(outputDirectory, path)}\tsha256 {Sha256Hex(path)}");
        }

        foreach (var path in warmupPaths)
        {
            metricLines.Add($"{Path.GetRelativePath(outputDirectory, path)}\tdiscarded warm-up render\tsha256 {Sha256Hex(path)}");
        }

        if (!string.IsNullOrEmpty(repeatPath))
        {
            metricLines.Add(
                $"{Path.GetRelativePath(outputDirectory, repeatPath)}\trepeat render of frames/hoplite-bind-blue.png\tsha256 {Sha256Hex(repeatPath)}");
        }

        foreach (var (backgroundLabel, _) in backgrounds)
        {
            var bindRelative = $"frames/hoplite-bind-{backgroundLabel}.png";
            var doubleSidedRelative = $"frames/hoplite-bind-doublesided-{backgroundLabel}.png";
            AppendPixelDiffs(metricLines, outputDirectory, bindRelative, doubleSidedRelative, NeckVisualCaptureSize * NeckVisualCaptureSize);
            if (!ComposePair(metricLines, outputDirectory, pairsDirectory, bindRelative, doubleSidedRelative,
                    $"pair-hoplite-bind-single-vs-doublesided-{backgroundLabel}", label, reporter))
            {
                failures++;
            }

            foreach (var index in NeckVisualWalkFrames)
            {
                var walkRelative = $"frames/hoplite-walk-{index:000}-{backgroundLabel}.png";
                AppendPixelDiffs(metricLines, outputDirectory, bindRelative, walkRelative, NeckVisualCaptureSize * NeckVisualCaptureSize);
                if (!ComposePair(metricLines, outputDirectory, pairsDirectory, bindRelative, walkRelative,
                        $"pair-hoplite-bind-vs-walk-{index:000}-{backgroundLabel}", label, reporter))
                {
                    failures++;
                }

                // A double-sided render can only add pixels where background showed through behind a
                // front-facing triangle, so a drop in enclosed-background against the single-sided
                // walk frame is exactly the filled see-through area.
                var walkDoubleSidedRelative = $"frames/hoplite-walk-{index:000}-doublesided-{backgroundLabel}.png";
                AppendPixelDiffs(metricLines, outputDirectory, walkRelative, walkDoubleSidedRelative, NeckVisualCaptureSize * NeckVisualCaptureSize);
                if (!ComposePair(metricLines, outputDirectory, pairsDirectory, walkRelative, walkDoubleSidedRelative,
                        $"pair-hoplite-walk-{index:000}-single-vs-doublesided-{backgroundLabel}", label, reporter))
                {
                    failures++;
                }
            }
        }

        var metricsPath = Path.Combine(outputDirectory, "metrics.txt");
        File.WriteAllLines(metricsPath, metricLines);
        reporter.Info($"[{label}] metrics and hashes: {metricsPath}");

        var guidePath = Path.Combine(outputDirectory, GuideFileName);
        WriteNeckVisualGuide(guidePath, bindInsideProofCamera);
        reporter.Info($"[{label}] validation guide: {guidePath}");
        return failures;
    }

    private static StandaloneCaptureOptions NeckVisualOptions(Mathematics.ColorRgbaF background, AxisAlignedBoundingBox fit)
    {
        return new StandaloneCaptureOptions(Background: background, CameraFitBounds: fit);
    }

    /// <summary>
    /// Path for a warm-up or repeat render inside this run's own freshly created directory. The
    /// directory is created new for every run and never preexisted, so these names cannot collide
    /// with another run's files and nothing is deleted or overwritten; an unexpected existing file
    /// aborts the capture instead. Used by both the regular proof clips and the diagnostic.
    /// </summary>
    private static string GuardedCapturePath(string directory, string fileName)
    {
        var path = Path.Combine(directory, fileName);
        if (File.Exists(path))
        {
            throw new InvalidDataException($"Refusing to overwrite existing capture '{path}'.");
        }

        return path;
    }

    private static void RenderNeckVisualFrame(
        Game game,
        Model model,
        Matrix4x4 world,
        AssetLoadContext loadContext,
        string path,
        StandaloneCaptureOptions options,
        Action<ModelInstance>? configureInstance)
    {
        StandaloneModelCapture.Capture(
            game,
            model,
            loadContext,
            path,
            new Size(NeckVisualCaptureSize, NeckVisualCaptureSize),
            configureInstance,
            world,
            options);
    }

    private static bool BoundsInside(in AxisAlignedBoundingBox outer, in AxisAlignedBoundingBox inner, float epsilon)
    {
        return inner.Min.X >= outer.Min.X - epsilon && inner.Min.Y >= outer.Min.Y - epsilon && inner.Min.Z >= outer.Min.Z - epsilon
            && inner.Max.X <= outer.Max.X + epsilon && inner.Max.Y <= outer.Max.Y + epsilon && inner.Max.Z <= outer.Max.Z + epsilon;
    }

    private static string DescribeBounds(in AxisAlignedBoundingBox bounds)
    {
        return "min(" + FormatFloat(bounds.Min.X) + ", " + FormatFloat(bounds.Min.Y) + ", " + FormatFloat(bounds.Min.Z) + ") " +
            "max(" + FormatFloat(bounds.Max.X) + ", " + FormatFloat(bounds.Max.Y) + ", " + FormatFloat(bounds.Max.Z) + ")";
    }

    private static string DescribeColor(Mathematics.ColorRgbaF color)
    {
        return "rgba(" + FormatFloat(color.R) + ", " + FormatFloat(color.G) + ", " + FormatFloat(color.B) + ", " + FormatFloat(color.A) + ")";
    }

    private static string FormatFloat(float value)
    {
        return value.ToString("R", CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Structured text evidence for one pose at one capture time: the engine instance's relative
    /// and absolute bone transforms, each bone's inverse bind matrix, and every mesh vertex's
    /// deformed position with its bone indices and weights. Deformation mirrors
    /// <see cref="PosedBounds"/> exactly (same instance stepping and weighted skinning order), so
    /// the world-space vertex positions are the values the capture path measures; a source-side
    /// evaluator can diff this file against its own runtime dump. Floats use round-trip ("R")
    /// formatting; no game asset is modified.
    /// </summary>
    private static void WritePoseEvidence(
        Model model,
        ImportedModel imported,
        ModelAnimation? animation,
        Matrix4x4 world,
        float seconds,
        AssetLoadContext loadContext,
        string path,
        float durationSeconds)
    {
        using var instance = model.CreateInstance(loadContext);
        if (animation is not null)
        {
            PlayToTime(instance, animation, seconds);
        }

        instance.Update(TimeInterval.Zero);

        var bones = model.BoneHierarchy.Bones;
        var relative = instance.RelativeBoneTransforms;
        var absolute = instance.AbsoluteBoneTransforms;
        using var writer = new StreamWriter(path);
        writer.WriteLine("# Panopticon C14c neck-visual pose evidence (diagnostic-only output)");
        writer.WriteLine("unit=HOPLITE-DEFAULT-AGE0 slot=" + (animation is null ? "none (bind rest pose)" : "CHAR_WALK"));
        writer.WriteLine("pose=" + (animation is null ? "bind-rest (no animation instance configured)" : "walk played to time"));
        writer.WriteLine("time_seconds=" + (animation is null ? "rest" : FormatFloat(seconds)));
        writer.WriteLine("animation_duration_seconds=" + FormatFloat(durationSeconds));
        writer.WriteLine("frame_time_formula=t_i = i * duration / frame_count; frames 004-007 of the proof's 12-frame sampling (12 fps clamp)");
        writer.WriteLine("scale=importer calibration only (0.103404 x XML scale on the root bind); the scenario adds no scaling; world matrix is a pure rotation, see world_matrix");
        writer.WriteLine("skinning=skinned: weighted sum of Vector3.Transform(position, inverse_bind[bone] * relative[bone]) per bone weight, then world; rigid: Vector3.Transform(position, relative[boneIndex] * world); matches PosedBounds order");
        writer.WriteLine("mesh_filter=none (every imported mesh is dumped; the same rule PosedBounds uses for camera fitting)");
        WriteMatrix4x4(writer, "world_matrix", world);
        writer.WriteLine($"bone_count={bones.Length}");
        for (var i = 0; i < bones.Length; i++)
        {
            writer.WriteLine(
                $"bone[{i}] name={bones[i].Name} parent=" +
                (bones[i].Parent is { } parent ? parent.Index.ToString(CultureInfo.InvariantCulture) : "-"));
            WriteMatrix4x4(writer, $"relative[{i}]", relative[i]);
            WriteMatrix4x4(writer, $"absolute[{i}]", absolute[i]);
            WriteMatrix4x4(writer, $"inverse_bind[{i}]", bones[i].InverseBindMatrix);
        }

        var meshCount = Math.Min(model.SubObjects.Length, imported.SubObjects.Count);
        writer.WriteLine($"mesh_count={meshCount}");
        for (var i = 0; i < model.SubObjects.Length && i < imported.SubObjects.Count; i++)
        {
            if (imported.SubObjects[i].RenderObject is not ImportedMesh mesh)
            {
                writer.WriteLine($"mesh[{i}] subobject={model.SubObjects[i].RenderObject.GetType().Name} not-a-mesh");
                continue;
            }

            writer.WriteLine(
                $"mesh[{i}] subobject={imported.SubObjects[i].FullName} bone_index={model.SubObjects[i].Bone.Index} " +
                $"skinned={mesh.IsSkinned} vertex_count={mesh.Vertices.Count}");
            for (var v = 0; v < mesh.Vertices.Count; v++)
            {
                var vertex = mesh.Vertices[v];
                if (mesh.IsSkinned)
                {
                    var deformed =
                        Vector3.Transform(vertex.Position, bones[vertex.BoneIndex0].InverseBindMatrix * relative[vertex.BoneIndex0]) * vertex.BoneWeight0
                        + Vector3.Transform(vertex.Position, bones[vertex.BoneIndex1].InverseBindMatrix * relative[vertex.BoneIndex1]) * vertex.BoneWeight1
                        + Vector3.Transform(vertex.Position, bones[vertex.BoneIndex2].InverseBindMatrix * relative[vertex.BoneIndex2]) * vertex.BoneWeight2
                        + Vector3.Transform(vertex.Position, bones[vertex.BoneIndex3].InverseBindMatrix * relative[vertex.BoneIndex3]) * vertex.BoneWeight3;
                    var worldSpace = Vector3.Transform(deformed, world);
                    writer.WriteLine(
                        $"vertex[{v}] local={FormatFloat(deformed.X)} {FormatFloat(deformed.Y)} {FormatFloat(deformed.Z)} " +
                        $"world={FormatFloat(worldSpace.X)} {FormatFloat(worldSpace.Y)} {FormatFloat(worldSpace.Z)} " +
                        $"bones={vertex.BoneIndex0}:{FormatFloat(vertex.BoneWeight0)}," +
                        $"{vertex.BoneIndex1}:{FormatFloat(vertex.BoneWeight1)}," +
                        $"{vertex.BoneIndex2}:{FormatFloat(vertex.BoneWeight2)}," +
                        $"{vertex.BoneIndex3}:{FormatFloat(vertex.BoneWeight3)}");
                }
                else
                {
                    var boneIndex = model.SubObjects[i].Bone.Index;
                    var localSpace = Vector3.Transform(vertex.Position, relative[boneIndex]);
                    var worldSpace = Vector3.Transform(vertex.Position, relative[boneIndex] * world);
                    writer.WriteLine(
                        $"vertex[{v}] local={FormatFloat(localSpace.X)} {FormatFloat(localSpace.Y)} {FormatFloat(localSpace.Z)} " +
                        $"world={FormatFloat(worldSpace.X)} {FormatFloat(worldSpace.Y)} {FormatFloat(worldSpace.Z)} " +
                        $"bones={boneIndex}:1");
                }
            }
        }
    }

    private static void WriteMatrix4x4(TextWriter writer, string prefix, in Matrix4x4 matrix)
    {
        writer.WriteLine(
            $"{prefix}.r0={FormatFloat(matrix.M11)} {FormatFloat(matrix.M12)} {FormatFloat(matrix.M13)} {FormatFloat(matrix.M14)}");
        writer.WriteLine(
            $"{prefix}.r1={FormatFloat(matrix.M21)} {FormatFloat(matrix.M22)} {FormatFloat(matrix.M23)} {FormatFloat(matrix.M24)}");
        writer.WriteLine(
            $"{prefix}.r2={FormatFloat(matrix.M31)} {FormatFloat(matrix.M32)} {FormatFloat(matrix.M33)} {FormatFloat(matrix.M34)}");
        writer.WriteLine(
            $"{prefix}.r3={FormatFloat(matrix.M41)} {FormatFloat(matrix.M42)} {FormatFloat(matrix.M43)} {FormatFloat(matrix.M44)}");
    }

    /// <summary>
    /// Diagnostic-only clone: every mesh material rebuilt with DoubleSided = true and nothing else
    /// changed, so a capture difference against the single-sided render isolates backface culling.
    /// The shipped import path and the proof captures never use this.
    /// </summary>
    private static ImportedModel CloneDoubleSided(ImportedModel imported)
    {
        var subObjects = new List<ImportedSubObject>();
        foreach (var subObject in imported.SubObjects)
        {
            if (subObject.RenderObject is ImportedMesh mesh)
            {
                var materials = mesh.Materials.Select(CloneDoubleSidedMaterial).ToList();
                var patchedMesh = new ImportedMesh(
                    mesh.Vertices,
                    mesh.Indices,
                    mesh.BoundingBox,
                    mesh.BoundingSphere,
                    mesh.Hidden,
                    mesh.CameraOriented,
                    mesh.HasHouseColor,
                    mesh.IsSkinned,
                    materials,
                    mesh.MeshParts);
                subObjects.Add(new ImportedSubObject(subObject.FullName, subObject.FullName, subObject.ParentBoneIndex, patchedMesh));
            }
            else
            {
                subObjects.Add(subObject);
            }
        }

        return new ImportedModel(
            imported.Name,
            imported.Skeleton,
            subObjects,
            imported.SkeletonOrigin,
            imported.EnabledFeatureGates);
    }

    private static ImportedMaterial CloneDoubleSidedMaterial(ImportedMaterial material)
    {
        if (material.PbrMetallicRoughness is not { } payload)
        {
            return material;
        }

        var patched = new ImportedPbrMetallicRoughness(
            baseColorFactor: payload.BaseColorFactor,
            baseColorTexture: payload.BaseColorTexture,
            metallicFactor: payload.MetallicFactor,
            roughnessFactor: payload.RoughnessFactor,
            metallicRoughnessTexture: payload.MetallicRoughnessTexture,
            normalTexture: payload.NormalTexture,
            normalScale: payload.NormalScale,
            occlusionTexture: payload.OcclusionTexture,
            occlusionStrength: payload.OcclusionStrength,
            emissiveFactor: payload.EmissiveFactor,
            emissiveTexture: payload.EmissiveTexture,
            alphaMode: payload.AlphaMode,
            alphaCutoff: payload.AlphaCutoff,
            doubleSided: true);
        return ImportedMaterial.CreatePbrMetallicRoughness(patched, material.Properties);
    }

    /// <summary>
    /// Corner-pixel coverage (the same corner rule as <see cref="MeasureCoverage"/>) plus the
    /// count of background pixels lying strictly between the leftmost and rightmost non-background
    /// pixel of their row: see-through interior holes inflate that count, silhouette concavities
    /// do not.
    /// </summary>
    private static (double Coverage, long EnclosedBackground) MeasureFrameMetrics(string path)
    {
        using var image = SixLabors.ImageSharp.Image.Load<SixLabors.ImageSharp.PixelFormats.Rgba32>(path);
        var background = image[0, 0];
        long differing = 0;
        long enclosed = 0;
        for (var y = 0; y < image.Height; y++)
        {
            var first = -1;
            var last = -1;
            for (var x = 0; x < image.Width; x++)
            {
                if (image[x, y].Equals(background))
                {
                    continue;
                }

                differing++;
                if (first < 0)
                {
                    first = x;
                }

                last = x;
            }

            for (var x = first + 1; x < last; x++)
            {
                if (image[x, y].Equals(background))
                {
                    enclosed++;
                }
            }
        }

        return (differing / (double)((long)image.Width * image.Height), enclosed);
    }

    private static void AppendPixelDiffs(List<string> metricLines, string outputDirectory, string leftRelative, string rightRelative, int pixelCount)
    {
        var left = Path.Combine(outputDirectory, leftRelative);
        var right = Path.Combine(outputDirectory, rightRelative);
        if (!File.Exists(left) || !File.Exists(right))
        {
            return;
        }

        try
        {
            var differing = CountPixelDifferences(left, right);
            metricLines.Add(
                $"pixels-differ {leftRelative} vs {rightRelative}: {differing.ToString(CultureInfo.InvariantCulture)} of " +
                $"{pixelCount.ToString(CultureInfo.InvariantCulture)}");
        }
        catch (Exception exception)
        {
            metricLines.Add($"pixels-differ {leftRelative} vs {rightRelative}: failed ({exception.GetType().Name}: {exception.Message})");
        }
    }

    private static long CountPixelDifferences(string leftPath, string rightPath)
    {
        using var left = SixLabors.ImageSharp.Image.Load<SixLabors.ImageSharp.PixelFormats.Rgba32>(leftPath);
        using var right = SixLabors.ImageSharp.Image.Load<SixLabors.ImageSharp.PixelFormats.Rgba32>(rightPath);
        if (left.Width != right.Width || left.Height != right.Height)
        {
            throw new InvalidDataException(
                $"Pixel compare sizes differ: {leftPath} {left.Width}x{left.Height}, {rightPath} {right.Width}x{right.Height}.");
        }

        long differing = 0;
        for (var y = 0; y < left.Height; y++)
        {
            for (var x = 0; x < left.Width; x++)
            {
                if (!left[x, y].Equals(right[x, y]))
                {
                    differing++;
                }
            }
        }

        return differing;
    }

    private static bool ComposePair(
        List<string> metricLines,
        string outputDirectory,
        string pairsDirectory,
        string leftRelative,
        string rightRelative,
        string pairName,
        string label,
        ITestHarnessReporter reporter)
    {
        var left = Path.Combine(outputDirectory, leftRelative);
        var right = Path.Combine(outputDirectory, rightRelative);
        var pairPath = Path.Combine(pairsDirectory, $"{pairName}.png");
        if (!File.Exists(left) || !File.Exists(right))
        {
            reporter.Error($"[{label}] pair '{pairPath}' blocked: a side capture is missing ({leftRelative}, {rightRelative}).");
            return false;
        }

        try
        {
            ComposeSideBySide(left, right, pairPath);
        }
        catch (Exception exception)
        {
            reporter.Error($"[{label}] pair '{pairPath}' failed: {exception.GetType().Name}: {exception.Message}");
            return false;
        }

        metricLines.Add($"pairs/{pairName}.png\tleft {leftRelative}\tright {rightRelative}\tsha256 {Sha256Hex(pairPath)}");
        reporter.Info($"[{label}] composed {pairPath}");
        return true;
    }

    private static void ComposeSideBySide(string leftPath, string rightPath, string outputPath)
    {
        using var left = SixLabors.ImageSharp.Image.Load<SixLabors.ImageSharp.PixelFormats.Rgba32>(leftPath);
        using var right = SixLabors.ImageSharp.Image.Load<SixLabors.ImageSharp.PixelFormats.Rgba32>(rightPath);
        if (left.Height != right.Height)
        {
            throw new InvalidDataException($"Pair heights differ: {leftPath} {left.Height}, {rightPath} {right.Height}.");
        }

        using var pair = new SixLabors.ImageSharp.Image<SixLabors.ImageSharp.PixelFormats.Rgba32>(left.Width + right.Width, left.Height);
        for (var y = 0; y < left.Height; y++)
        {
            for (var x = 0; x < left.Width; x++)
            {
                pair[x, y] = left[x, y];
            }

            for (var x = 0; x < right.Width; x++)
            {
                pair[left.Width + x, y] = right[x, y];
            }
        }

        using var pairOutput = File.Create(outputPath);
        pair.Save(pairOutput, new SixLabors.ImageSharp.Formats.Png.PngEncoder());
    }

    private static void WriteNeckVisualGuide(string guidePath, bool bindInsideProofCamera)
    {
        using var writer = new StreamWriter(guidePath);
        writer.WriteLine("# Neck-visual diagnostic (C14c) - validation guide");
        writer.WriteLine();
        writer.WriteLine("Diagnostic-only capture set, written only when the environment variable " + NeckVisualEnvironmentVariable + " is set to a");
        writer.WriteLine("non-empty value next to the usual RON_PATH and CNC_GENERALS_PATH:");
        writer.WriteLine();
        writer.WriteLine("  RON_BHA_NECK_VISUAL=1 RON_PATH=<RoN install> CNC_GENERALS_PATH=<Generals install> \\");
        writer.WriteLine("    dotnet run --project src/Panopticon.Tools.TestHarness -- --headless --built-in-scenario RonBhaProof");
        writer.WriteLine();
        writer.WriteLine("Without the variable this scenario writes nothing extra; the proof output is unchanged.");
        writer.WriteLine();
        writer.WriteLine("## What is captured");
        writer.WriteLine();
        writer.WriteLine("The hoplite model and its CHAR_WALK clip are imported and target-validated exactly like the proof clips,");
        writer.WriteLine("then rendered from fresh instances:");
        writer.WriteLine("- bind pose: the imported model at rest, no animation instance configured (the same bind pose the");
        writer.WriteLine("  C14b BH3 proof rendered);");
        writer.WriteLine("- walk frames 004-007: the proof's own sampling (frame i at time i * duration / N with the 12 fps");
        writer.WriteLine("  clamp), so walk-00N here matches a plain run's frames/hoplite-walk-00N.png pose for pose;");
        writer.WriteLine("- one shared camera per set: fit = union of the five posed bounds (bind + frames 004-007) under");
        writer.WriteLine("  frames/, and the proof's all-frames fit under frames/proof-camera/ (bind only when its bounds fit");
        writer.WriteLine("  inside that box, else the capture is refused rather than cropped);");
        writer.WriteLine("- blue (0.2, 0.4, 0.9) and white (0.95, 0.95, 0.95) backgrounds: a hole in the mesh shows the clear");
        writer.WriteLine("  colour through on both, so background contrast separates real coverage gaps from dark texels;");
        writer.WriteLine("- a double-sided material variant of the bind pose and walk frames 004-007 (cloned import,");
        writer.WriteLine("  DoubleSided = true, nothing else changed): diagnostic only, the shipped import keeps its opaque");
        writer.WriteLine("  single-sided policy; a double-sided render can only add pixels where background showed through");
        writer.WriteLine("  behind a front-facing triangle, so any enclosed-background drop against the single-sided capture is");
        writer.WriteLine("  exactly the filled see-through area (backface culling), and no drop means the opening has no");
        writer.WriteLine("  back-facing geometry to fill;");
        writer.WriteLine("- pairs/: side-by-side compositions of the captured pixels (bind | walk frame, bind and walk");
        writer.WriteLine("  single-sided | double-sided), no resampling or annotation;");
        writer.WriteLine("- pose-evidence/: one text file per pose with the engine instance's relative and absolute bone");
        writer.WriteLine("  transforms, each bone's inverse bind matrix, and every mesh vertex's deformed local and world");
        writer.WriteLine("  position with bone indices and weights at the exact capture time (round-trip float formatting),");
        writer.WriteLine("  for source-evaluator comparison against a runtime dump.");
        writer.WriteLine();
        writer.WriteLine("## Reading the evidence");
        writer.WriteLine();
        writer.WriteLine("- A neck gap present in the bind pose on both backgrounds is pose-independent: it does not require");
        writer.WriteLine("  animation. Persistence across walk frames 004-007 at the same camera is likewise not animation-caused.");
        writer.WriteLine("- The double-sided variants test backface culling only: a gap they fill is winding/culling; a gap");
        writer.WriteLine("  they do not fill points at coverage or geometry.");
        writer.WriteLine("- metrics.txt records coverage (corner-pixel rule), enclosed-background pixels per row scan (interior");
        writer.WriteLine("  see-through area), pixel differences between bind and each walk frame, and SHA-256 per file.");
        writer.WriteLine("- The images show dependence on pose and sidedness only. They do not prove source-geometry causality;");
        writer.WriteLine("  no geometry, mask, or alpha policy is changed by this diagnostic.");
        writer.WriteLine();
        writer.WriteLine($"Bind captured under the proof camera: {bindInsideProofCamera}.");
        writer.WriteLine();
        writer.WriteLine("## Files");
        writer.WriteLine();
        writer.WriteLine("frames/hoplite-bind-{blue,white}.png, frames/hoplite-walk-{004..007}-{blue,white}.png,");
        writer.WriteLine("frames/hoplite-{bind,walk-004..007}-doublesided-{blue,white}.png,");
        writer.WriteLine("frames/proof-camera/hoplite-{bind,walk-*}-blue.png,");
        writer.WriteLine("pairs/*.png, pose-evidence/hoplite-{bind,walk-004..007}.txt, metrics.txt,");
        writer.WriteLine("warmup/ discarded warm-up and repeat renders kept as evidence (run-local, never deleted).");
    }

    private sealed record TargetValidation(
        int Channels,
        int BoneCount,
        int Targeted,
        int BoundClips,
        int Missing,
        int Mismatched,
        string? BindError);

    private sealed record ClipReport(string FileName, string Check, int FrameCount, List<string> HashLines);

    private sealed class Tally
    {
        public int FailedClips;
        public int ValidatedClips;
        public int MissingTargets;
        public int MismatchedBones;
        public int MissingTextures;
        public int EmptyFrames;
        public int StaticClips;
        public int DeterminismFailures;
        public int GifFailures;
    }
}

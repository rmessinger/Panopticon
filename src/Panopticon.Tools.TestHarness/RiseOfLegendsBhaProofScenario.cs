using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Security.Cryptography;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.RiseOfLegends;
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
/// Headless C11c proof (OP #1197): binds installed Rise of Legends idle and walk clips to their
/// LOD-selected models through the production runtime and captures them as individually textured
/// frame sequences and GIFs. Per clip, one <c>RISE_OF_LEGENDS_PATH</c>-loaded catalog
/// (<see cref="RiseOfLegendsUnitCatalog.LoadFromInstall"/>) resolves the UNIT, the binding is
/// LOD-selected, and the same binding drives both the model import
/// (<see cref="RiseOfLegendsModelImporter.ImportUnit"/>) and the stance clip import through
/// <see cref="RiseOfLegendsAnimationImporter.ImportStance"/> with the injected catalog, so the
/// merged WarBuilder file system never has to serve the catalog's text XML. Both imports are
/// materialized through the shared C1 materializers, and playback runs through
/// <see cref="ModelInstance"/> animation instances. The Assassin clips retarget through the
/// candidate-family source; the Jaguar Knight clips are target-exact at LOD 2 and LOD 3.
/// Targets are validated against the bound model before any frame is rendered: missing targets
/// mean a channel that is not a DirectIndex in range or that <see cref="ModelAnimation.Bind"/>
/// dropped; bones without channels are normal for this corpus (the Assassin animates 23 of its
/// 83 bones) and are logged, never failed. Frames sample fixed times <c>i * duration / N</c>
/// (N fixed by the clip duration at <see cref="FramesPerSecond"/>), share one camera fitted to
/// the union of posed bounds across all frames under a fixed three-quarter yaw, and follow
/// discarded warm-up renders. Each clip also re-renders frame 0 once and checks the bytes match.
/// No Generals Ranger is loaded into any animation frame; the Ranger appears only in the two
/// static scale stills, beside the idle frame 0 posed pose at common ground with no per-subject
/// scaling, applied through the capture's instance configure callback. The RoL install is
/// read-only; no game data is written except the rendered captures.
/// </summary>
public static class RiseOfLegendsBhaProofScenario
{
    public const string InstallEnvironmentVariable = "RISE_OF_LEGENDS_PATH";

    private const string OutputDirectoryName = "rol-bha-proof";
    private const string FramesDirectoryName = "frames";
    private const string WarmUpDirectoryName = "warmup";
    private const string HashesFileName = "hashes.txt";
    private const string GuideFileName = "validation_guide.md";

    private const int CaptureSize = 1024;
    private const int FramesPerSecond = 12;
    private const int MinFrames = 2;
    private const int MaxFrames = 240;
    private const int WarmUpRenders = 2;
    private const int ClipSeed = 1;

    /// <summary>Smallest fraction of a frame that must differ from its corner pixel (the unit is drawn).</summary>
    private const double MinimumCoverageFraction = 0.01;

    private const string FfmpegFilter = "split[a][b];[a]palettegen[p];[b][p]paletteuse";
    private const int FfmpegTimeoutMs = 300_000;

    /// <summary>
    /// Presentation-only yaw about Z, the same three-quarter angle the BH3 bind-pose proof uses.
    /// It never alters geometry, scale, or texture.
    /// </summary>
    private const float CaptureYawDegrees = -60f;

    // Scale stills share the BH3 proof's grounded level-row layout: elevation 0, orbit +90
    // degrees, narrow horizontal field, generous fit margin, and the real world-ground line.
    private const int ScaleWidth = 1600;
    private const int ScaleHeight = 800;
    private const float ScaleFieldOfViewRadians = 0.15f;
    private const float ScaleFitMargin = 1.15f;
    private const string RangerModelName = "AIRNGR_SKN";
    private const float ScaleRowYawDegrees = 90f;

    internal const int ExitSetupError = 1;

    internal const int ExitCheckFailed = 5;

    /// <summary>
    /// The six proof clips, seed 1 for every stance draw. The Assassin imports at LOD 0 where its
    /// clips retarget from the candidate-family source; the Jaguar Knight imports at LOD 2 and
    /// LOD 3 where its clips are target-exact (LOD 1 is refused upstream by skin_influence_limit).
    /// </summary>
    public static readonly (string UnitKey, int Lod, string Stance, string FileName, string Check)[] ClipPlan =
    [
        ("ASSASSIN", 0, "Idle", "assassin-idle",
            "Assassin idle loop (seed 1 draws Imp_Musk_idle_1, retargeted onto the 83-bone LOD 0 skeleton): upright " +
            "textured biped holding the idle cycle with head, arms, and legs visible and intact; no limb stretched, " +
            "inverted, or detached; texture mapping stays coherent across frames"),
        ("ASSASSIN", 0, "Walk", "assassin-walk",
            "Assassin walk loop (seed 1 draws Imp_Musk_walk_1, retargeted onto the 83-bone LOD 0 skeleton): stride " +
            "visible in the legs and arms, joints intact, texture stable across frames, no inverted or stretched limbs"),
        ("JAGUARKNIGHT", 2, "Idle", "jaguarknight-lod2-idle",
            "Jaguar Knight idle loop at LOD 2 (seed 1 draws jaguarknight_idle1, target-exact): textured quadruped " +
            "holding the idle cycle with head, limbs, and tail visible and intact; no limb stretched, inverted, or detached"),
        ("JAGUARKNIGHT", 2, "Walk", "jaguarknight-lod2-walk",
            "Jaguar Knight walk loop at LOD 2 (seed 1 draws jaguarknight_walk, target-exact): stepping visible, joints " +
            "intact, texture stable across frames, no detached legs or inverted bones"),
        ("JAGUARKNIGHT", 3, "Idle", "jaguarknight-lod3-idle",
            "Jaguar Knight idle loop at LOD 3 (seed 1 draws jaguarknight_idle1, target-exact): textured quadruped " +
            "holding the idle cycle with head, limbs, and tail visible and intact; no limb stretched, inverted, or detached"),
        ("JAGUARKNIGHT", 3, "Walk", "jaguarknight-lod3-walk",
            "Jaguar Knight walk loop at LOD 3 (seed 1 draws jaguarknight_walk, target-exact): stepping visible, joints " +
            "intact, texture stable across frames, no detached legs or inverted bones"),
    ];

    /// <summary>The two static scale stills: (unit, LOD, idle clip file name, still file name).</summary>
    private static readonly (string UnitKey, int Lod, string IdleFileName, string StillFileName)[] ScaleStillPlan =
    [
        ("ASSASSIN", 0, "assassin-idle", "scale-assassin.png"),
        ("JAGUARKNIGHT", 2, "jaguarknight-lod2-idle", "scale-jaguarknight-lod2.png"),
    ];

    private static readonly Mathematics.ColorRgbaF Background = new(0.2f, 0.4f, 0.9f, 1f);

    public static int Run(GameInstallation installation, TestHarnessConfig config, ITestHarnessReporter reporter)
    {
        ArgumentNullException.ThrowIfNull(installation);
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(reporter);

        var rolRoot = Environment.GetEnvironmentVariable(InstallEnvironmentVariable);
        if (string.IsNullOrEmpty(rolRoot))
        {
            reporter.Error($"Missing {InstallEnvironmentVariable} pointing at a Rise of Legends install (source models and animations).");
            return ExitSetupError;
        }

        if (!Directory.Exists(rolRoot))
        {
            reporter.Error($"Rise of Legends install directory '{rolRoot}' does not exist.");
            return ExitSetupError;
        }

        // Unique per run: an existing run directory is refused, never reused or overwritten.
        var prefix = $"rol-c11c-{DateTime.Now:yyyyMMddTHHmmssfff}";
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
        reporter.Info($"RoL BHA proof run directory: {runDirectory}");

        using var game = new Game(installation, config.Renderer, new Configuration { NoAudio = true }, null);
        using var rolFileSystem = new WarBuilderBigFileSystem(rolRoot);
        RiseOfLegendsUnitCatalog catalog;
        try
        {
            catalog = RiseOfLegendsUnitCatalog.LoadFromInstall(rolRoot);
        }
        catch (InvalidDataException exception)
        {
            reporter.Error($"Rise of Legends unit catalog failed to load: {exception.Message}");
            return ExitSetupError;
        }

        var gameLoadContext = game.AssetStore.LoadContext;
        var loadContext = new AssetLoadContext(
            new CompositeFileSystem(gameLoadContext.FileSystem, rolFileSystem),
            gameLoadContext.Language,
            gameLoadContext.GraphicsDevice,
            gameLoadContext.StandardGraphicsResources,
            gameLoadContext.ShaderResources,
            gameLoadContext.ShaderSetStore,
            gameLoadContext.AssetStore);

        var ranger = game.AssetStore.Models.GetByName(RangerModelName);
        if (ranger is null)
        {
            reporter.Error($"Generals Ranger model '{RangerModelName}' not found in the asset store; the scale stills need it.");
            return ExitSetupError;
        }

        // One materialized model per (unit, LOD) shared by that unit's idle and walk clips.
        var models = new Dictionary<(string UnitKey, int Lod), ClipModel>();
        var tally = new Tally();
        var passed = new List<ClipReport>();
        foreach (var clip in ClipPlan)
        {
            var report = CaptureClip(game, rolFileSystem, catalog, loadContext, clip, models, framesDirectory, warmupDirectory, reporter, tally);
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

        foreach (var (unitKey, lod, idleFileName, stillFileName) in ScaleStillPlan)
        {
            var idle = passed.FirstOrDefault(report => report.FileName == idleFileName);
            if (idle is null)
            {
                tally.ScaleStillFailures++;
                reporter.Error($"Scale still '{stillFileName}' skipped: idle clip '{idleFileName}' did not pass its checks.");
                continue;
            }

            var stillPath = GuardedCapturePath(runDirectory, stillFileName);
            if (CaptureScaleStill(game, ranger, loadContext, reporter, unitKey, lod, idle.ClipModel, idle.Animation, stillPath))
            {
                hashLines.Add($"{stillFileName}\t{Sha256Hex(stillPath)}");
                tally.ScaleStills++;
            }
            else
            {
                tally.ScaleStillFailures++;
            }
        }

        var hashesPath = Path.Combine(runDirectory, HashesFileName);
        File.WriteAllLines(hashesPath, hashLines);
        reporter.Info($"Hashes (relative paths, no run-specific text; diff two runs' files directly): {hashesPath}");

        var guidePath = Path.Combine(runDirectory, GuideFileName);
        WriteValidationGuide(guidePath, passed, tally);
        reporter.Info($"Validation guide: {guidePath}");

        var failed = tally.FailedClips > 0 || tally.GifFailures > 0 || tally.ScaleStillFailures > 0;
        reporter.Info(
            $"Clips captured: {passed.Count} of {ClipPlan.Length}. " +
            $"Missing animation targets: {MissingTargetsSummary(tally)}. Untargeted bones (normal, logged only): {tally.UntargetedBones}. " +
            $"Missing textures: {tally.MissingTextures}. Empty frames: {tally.EmptyFrames}. Static clips: {tally.StaticClips}. " +
            $"Repeat-render mismatches: {tally.DeterminismFailures}. GIF failures: {tally.GifFailures}. " +
            $"Scale stills captured: {tally.ScaleStills} of {ScaleStillPlan.Length} (failures: {tally.ScaleStillFailures}).");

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
        FileSystem rolFileSystem,
        RiseOfLegendsUnitCatalog catalog,
        AssetLoadContext loadContext,
        (string UnitKey, int Lod, string Stance, string FileName, string Check) clip,
        Dictionary<(string UnitKey, int Lod), ClipModel> models,
        string framesDirectory,
        string warmupDirectory,
        ITestHarnessReporter reporter,
        Tally tally)
    {
        var label = $"{clip.UnitKey}#lod={clip.Lod}&stance={clip.Stance}&seed={ClipSeed.ToString(CultureInfo.InvariantCulture)}";
        var subject = "resolving the unit";
        try
        {
            RiseOfLegendsUnitResolveResult resolution;
            try
            {
                resolution = catalog.ResolveUnit(clip.UnitKey);
            }
            catch (InvalidDataException exception)
            {
                reporter.Error($"[{label}] unit is not in the Rise of Legends catalog: {exception.Message}");
                return null;
            }

            foreach (var diagnostic in resolution.Diagnostics.Entries)
            {
                reporter.Info(
                    $"[{label}] resolve {diagnostic.Status} {diagnostic.Reason} {diagnostic.Path}" +
                    (diagnostic.Slot is null ? string.Empty : $" slot {diagnostic.Slot}"));
            }

            var binding = resolution.Binding;
            if (binding is null)
            {
                reporter.Error($"[{label}] unit has no usable model binding (asset_missing or malformed row).");
                return null;
            }

            if (clip.Lod != 0)
            {
                try
                {
                    binding = binding.SelectLod(clip.Lod);
                }
                catch (InvalidDataException exception)
                {
                    reporter.Error($"[{label}] LOD selection failed: {exception.Message}");
                    return null;
                }
            }

            var key = (clip.UnitKey, clip.Lod);
            if (!models.TryGetValue(key, out var clipModel))
            {
                clipModel = ImportClipModel(rolFileSystem, loadContext, binding, label, reporter, tally);
                if (clipModel is null)
                {
                    return null;
                }

                models[key] = clipModel;
            }

            // The selected stance record is logged beside the import so the guide can name the
            // exact clip path and its Exist attachments; selection is deterministic per seed.
            RiseOfLegendsStanceChoice choice;
            try
            {
                choice = RiseOfLegendsStanceSelector.SelectClip(binding, clip.Stance, ClipSeed);
            }
            catch (InvalidOperationException exception)
            {
                reporter.Error($"[{label}] stance selection failed: {exception.Message}");
                return null;
            }

            reporter.Info(
                $"[{label}] selected clip '{choice.AnimationPath}' (weight {choice.Weight.ToString("0.##", CultureInfo.InvariantCulture)}, " +
                $"loops {choice.Loops.ToString(CultureInfo.InvariantCulture)}); Exist attachments: " +
                (choice.Attachments.Count == 0
                    ? "none"
                    : string.Join(
                        "; ",
                        choice.Attachments.Select(attachment =>
                            $"node '{attachment.Node}' ref '{attachment.Ref}' window [{attachment.Start.ToString(CultureInfo.InvariantCulture)}..{attachment.End.ToString(CultureInfo.InvariantCulture)}]")) +
                        " (recorded, not rendered)"));

            var importedAnimation = new RiseOfLegendsAnimationImporter(new ExternalImportDiagnostics(), catalog)
                .ImportStance(binding, clip.Stance, ClipSeed, new AssetImportContext(rolFileSystem, language: null));
            if (importedAnimation is null)
            {
                reporter.Error($"[{label}] stance import returned null; the selected clip was not converted.");
                return null;
            }

            subject = $"materializing '{clip.UnitKey}' and '{clip.Stance}'";
            var animation = ImportedAnimationMaterializer.Materialize(importedAnimation);
            var model = clipModel.Model;

            subject = $"validating animation targets of '{clip.Stance}'";
            var targets = ValidateTargets(model, animation);
            if (targets.BindError is not null)
            {
                reporter.Error($"[{label}] Bind failed; missing targets unvalidated: {targets.BindError}");
                return null;
            }

            reporter.Info(
                $"[{label}] targets: {targets.Channels} channels (all DirectIndex), {targets.Targeted} of {targets.BoneCount} bones targeted, " +
                $"{targets.BoundClips} clips bound, {targets.UntargetedBones} untargeted bones.");
            if (targets.UntargetedBones > 0)
            {
                // Bones without channels are normal for this corpus (the Assassin animates 23 of
                // 83 bones); they are counted for the log only and never fail a clip.
                tally.UntargetedBones += targets.UntargetedBones;
                reporter.Info($"[{label}] {targets.UntargetedBones} bones carry no channel (normal for this corpus; logged only).");
            }

            if (targets.Missing > 0 || targets.BoundClips != targets.Channels)
            {
                tally.MissingTargets += targets.Missing;
                reporter.Error(
                    $"[{label}] Missing animation targets: {targets.Missing} " +
                    $"({targets.BoundClips} of {targets.Channels} channels bound; clip not captured).");
                return null;
            }

            // Zero is reported only here, after the bind and the channel checks have both passed.
            tally.ValidatedClips++;
            reporter.Info(
                $"[{label}] Missing animation targets: 0 (validated: {targets.Channels} channels bound, {targets.BoneCount} bones).");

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

            var world = Yaw(CaptureYawDegrees);

            subject = $"framing '{clip.Stance}' over {frameCount.ToString(CultureInfo.InvariantCulture)} fixed poses";
            var posedBounds = new AxisAlignedBoundingBox[frameCount];
            var posedHeights = new float[frameCount];
            var translations = new Vector3[frameCount][];
            AxisAlignedBoundingBox? fit = null;
            for (var i = 0; i < frameCount; i++)
            {
                var sample = SamplePose(model, clipModel.Imported, animation, world, times[i], loadContext);
                posedBounds[i] = sample.Bounds;
                posedHeights[i] = sample.Bounds.Max.Z - sample.Bounds.Min.Z;
                translations[i] = sample.RelativeTranslations;
                fit = fit is { } current ? AxisAlignedBoundingBox.CreateMerged(current, sample.Bounds) : sample.Bounds;
            }

            if (fit is not { } fitBounds)
            {
                reporter.Error($"[{label}] no posed bounds were produced.");
                return null;
            }

            var minHeightIndex = 0;
            var maxHeightIndex = 0;
            for (var i = 1; i < posedHeights.Length; i++)
            {
                if (posedHeights[i] < posedHeights[minHeightIndex])
                {
                    minHeightIndex = i;
                }

                if (posedHeights[i] > posedHeights[maxHeightIndex])
                {
                    maxHeightIndex = i;
                }
            }

            var bindSample = SamplePose(model, clipModel.Imported, null, world, 0f, loadContext);
            var bindHeight = bindSample.Bounds.Max.Z - bindSample.Bounds.Min.Z;
            reporter.Info(
                $"[{label}] posed bounds height per frame (engine units): min {posedHeights[minHeightIndex].ToString("0.###", CultureInfo.InvariantCulture)} " +
                $"(frame {minHeightIndex:000}), max {posedHeights[maxHeightIndex].ToString("0.###", CultureInfo.InvariantCulture)} " +
                $"(frame {maxHeightIndex:000}); frames: [{string.Join(",", posedHeights.Select(height => height.ToString("0.##", CultureInfo.InvariantCulture)))}]; " +
                $"bind-pose height {bindHeight.ToString("0.###", CultureInfo.InvariantCulture)} (log only, no threshold).");

            var seam = MaxBoneTranslationDelta(translations[frameCount - 1], translations[0]);
            var adjacent = new List<float>(frameCount - 1);
            for (var i = 0; i < frameCount - 1; i++)
            {
                adjacent.Add(MaxBoneTranslationDelta(translations[i], translations[i + 1]));
            }

            adjacent.Sort();
            var typicalAdjacent = adjacent.Count > 0 ? adjacent[adjacent.Count / 2] : 0f;
            var maxAdjacent = adjacent.Count > 0 ? adjacent[^1] : 0f;
            reporter.Info(
                $"[{label}] loop seam: max bone translation delta between frame {frameCount - 1:000} and frame 000 is " +
                $"{seam.ToString("0.####", CultureInfo.InvariantCulture)} vs typical adjacent-frame delta " +
                $"{typicalAdjacent.ToString("0.####", CultureInfo.InvariantCulture)} (max adjacent {maxAdjacent.ToString("0.####", CultureInfo.InvariantCulture)}; " +
                "log only, no threshold).");

            subject = $"measuring loop closure of '{clip.FileName}'";
            var zeroTransforms = SampleBoneTransforms(model, animation, TimeSpan.Zero, loadContext);
            var endTransforms = SampleBoneTransforms(model, animation, animation.Duration, loadContext);
            var lastTickTime = new TimeSpan(animation.Duration.Ticks * (frameCount - 1) / frameCount);
            var lastTransforms = SampleBoneTransforms(model, animation, lastTickTime, loadContext);
            var endTranslations = Array.ConvertAll(endTransforms, transform => transform.Translation);
            var zeroTranslations = Array.ConvertAll(zeroTransforms, transform => transform.Translation);
            var lastTranslations = Array.ConvertAll(lastTransforms, transform => transform.Translation);
            var closure = new LoopClosure(
                EndToStartTranslation: MaxBoneTranslationDelta(endTranslations, zeroTranslations),
                EndToStartRotationDegrees: MaxBoneRotationDeltaDegrees(endTransforms, zeroTransforms),
                LastToEndTranslation: MaxBoneTranslationDelta(lastTranslations, endTranslations),
                LastToEndRotationDegrees: MaxBoneRotationDeltaDegrees(lastTransforms, endTransforms));
            reporter.Info(
                $"[{label}] loop closure: pose at t=duration vs t=0: max bone translation delta " +
                $"{closure.EndToStartTranslation.ToString("0.####", CultureInfo.InvariantCulture)}, max bone rotation delta " +
                $"{closure.EndToStartRotationDegrees.ToString("0.##", CultureInfo.InvariantCulture)} deg; pose at " +
                $"{lastTickTime.TotalSeconds.ToString("0.#######", CultureInfo.InvariantCulture)} s ((n-1)*duration/n, exact ticks) vs t=duration: " +
                $"max bone translation delta {closure.LastToEndTranslation.ToString("0.####", CultureInfo.InvariantCulture)}, " +
                $"max bone rotation delta {closure.LastToEndRotationDegrees.ToString("0.##", CultureInfo.InvariantCulture)} deg " +
                "(log only, no threshold).");

            // The closure poses step the full TimeSpan once, so the final key at duration is
            // evaluated exactly (the engine clamps a step past duration onto duration for a
            // non-looping instance). The frame sampler's 8 increments each truncate to ticks and
            // their sum can fall short of duration; sampling that path at t=duration too and
            // logging the difference verifies how far off it would land.
            var samplerEndTransforms = SampleBoneTransformsByFrameSampler(model, animation, (float)animation.Duration.TotalSeconds, loadContext);
            var finalKeyTranslationDelta = MaxBoneTranslationDelta(
                Array.ConvertAll(samplerEndTransforms, transform => transform.Translation),
                endTranslations);
            var finalKeyRotationDelta = MaxBoneRotationDeltaDegrees(samplerEndTransforms, endTransforms);
            reporter.Info(
                $"[{label}] final-key verification: sampler's 8 truncated increments at t=duration vs the exact full-step pose differ by " +
                $"max bone translation delta {finalKeyTranslationDelta.ToString("0.####", CultureInfo.InvariantCulture)}, " +
                $"max bone rotation delta {finalKeyRotationDelta.ToString("0.####", CultureInfo.InvariantCulture)} deg.");

            var options = new StandaloneCaptureOptions(
                Background: Background,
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
                reporter.Error($"[{label}] all {frameCount.ToString(CultureInfo.InvariantCulture)} frames are byte-identical; the clip shows no motion.");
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
                $"[{label}] captured {frameCount.ToString(CultureInfo.InvariantCulture)} frames at {FramesPerSecond.ToString(CultureInfo.InvariantCulture)} fps " +
                $"({duration.ToString("0.####", CultureInfo.InvariantCulture)} s clip), min coverage {Pct(minCoverage)}, " +
                $"{distinct.ToString(CultureInfo.InvariantCulture)} distinct frames, repeat render identical.");
            return new ClipReport(clip.FileName, clip.Check, frameCount, hashLines, clipModel, animation, closure);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            reporter.Error($"[{label}] failed while {subject}: {exception.GetType().Name}: {exception.Message}");
            return null;
        }
    }

    /// <summary>
    /// Imports and materializes one LOD-selected unit model. The same binding instance drives the
    /// stance import, so clip and model always address the same LOD level.
    /// </summary>
    private static ClipModel? ImportClipModel(
        FileSystem rolFileSystem,
        AssetLoadContext loadContext,
        RiseOfLegendsUnitBinding binding,
        string label,
        ITestHarnessReporter reporter,
        Tally tally)
    {
        var subject = $"importing the model of '{binding.UnitKey}'";
        try
        {
            var modelDiagnostics = new ExternalImportDiagnostics();
            var importedModel = new RiseOfLegendsModelImporter(modelDiagnostics)
                .ImportUnit(binding, new AssetImportContext(rolFileSystem, language: null));
            foreach (var diagnostic in modelDiagnostics.Entries)
            {
                reporter.Info(
                    $"[{label}] model import {diagnostic.Status} {diagnostic.Reason} {diagnostic.Path}" +
                    (diagnostic.Slot is null ? string.Empty : $" slot {diagnostic.Slot}"));
            }

            if (importedModel is null)
            {
                reporter.Error($"[{label}] Rise of Legends model import returned null for '{binding.ModelPath}'.");
                return null;
            }

            var meshes = importedModel.SubObjects.Select(subObject => subObject.RenderObject).OfType<ImportedMesh>().ToList();
            var texturedMeshes = meshes.Count(mesh => mesh.Materials.Any(material => material.PbrMetallicRoughness?.BaseColorTexture is not null));
            if (meshes.Count == 0 || texturedMeshes == 0)
            {
                tally.MissingTextures++;
                reporter.Error($"[{label}] model imported without any base colour texture ({meshes.Count} meshes); the proof requires textured frames.");
                return null;
            }

            reporter.Info(
                $"[{label}] model: {meshes.Count} meshes ({texturedMeshes} textured), {meshes.Sum(mesh => mesh.Vertices.Count)} vertices, " +
                $"{importedModel.Skeleton.Bones.Count} bones, XML scale {binding.Scale.ToString("0.######", CultureInfo.InvariantCulture)} " +
                $"x importer calibration {RiseOfLegendsModelImporter.LegendsToEngineScale.ToString("0.######", CultureInfo.InvariantCulture)} on the root bind.");

            var materialized = ImportedModelMaterializer.MaterializeModel(importedModel, loadContext);
            return new ClipModel(binding, importedModel, materialized);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            reporter.Error($"[{label}] failed while {subject}: {exception.GetType().Name}: {exception.Message}");
            return null;
        }
    }

    /// <summary>
    /// Validates every channel of the clip against the model. A missing target is a channel that
    /// is not a DirectIndex in range for the bound model, or one that
    /// <see cref="ModelAnimation.Bind"/> omits. Bones without channels are expected here and are
    /// reported separately as untargeted, never as missing.
    /// </summary>
    private static TargetValidation ValidateTargets(Model model, ModelAnimation animation)
    {
        var boneCount = model.BoneHierarchy.Bones.Length;
        var targeted = new HashSet<int>();
        var outOfRange = 0;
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
            else
            {
                outOfRange++;
            }
        }

        try
        {
            var bound = animation.Bind(model);
            return new TargetValidation(
                Channels: animation.Channels.Length,
                BoneCount: boneCount,
                Targeted: targeted.Count,
                BoundClips: bound.Clips.Length,
                Missing: nonDirect + outOfRange,
                UntargetedBones: boneCount - targeted.Count,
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
                UntargetedBones: boneCount - targeted.Count,
                BindError: $"{exception.GetType().Name}: {exception.Message}");
        }
    }

    /// <summary>
    /// Bounding box of the model's posed vertices at one time, in world space, plus the pose's
    /// relative bone translations for the loop-seam log. A null animation skips stepping: the
    /// bounds are the rest (bind) pose and the translations the bind pose's.
    /// </summary>
    private static PoseSample SamplePose(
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
        var translations = new Vector3[bones.Length];
        for (var i = 0; i < bones.Length; i++)
        {
            translations[i] = relative[i].Translation;
        }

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

        return new PoseSample(new AxisAlignedBoundingBox(min, max), translations);
    }

    private static float MaxBoneTranslationDelta(Vector3[] left, Vector3[] right)
    {
        var count = Math.Min(left.Length, right.Length);
        var max = 0f;
        for (var i = 0; i < count; i++)
        {
            max = MathF.Max(max, Vector3.Distance(left[i], right[i]));
        }

        return max;
    }

    /// <summary>Shortest rotation angle in degrees per bone, maximum over bones.</summary>
    private static float MaxBoneRotationDeltaDegrees(Matrix4x4[] left, Matrix4x4[] right)
    {
        var count = Math.Min(left.Length, right.Length);
        var max = 0f;
        for (var i = 0; i < count; i++)
        {
            var dot = MathF.Min(MathF.Abs(Quaternion.Dot(RotationOf(left[i]), RotationOf(right[i]))), 1f);
            max = MathF.Max(max, 2f * MathF.Acos(dot) * 180f / MathF.PI);
        }

        return max;
    }

    /// <summary>Rotation quaternion of a TRS matrix: normalized basis rows, guarding degenerate scale.</summary>
    private static Quaternion RotationOf(Matrix4x4 transform)
    {
        var xAxis = new Vector3(transform.M11, transform.M12, transform.M13);
        var yAxis = new Vector3(transform.M21, transform.M22, transform.M23);
        var zAxis = new Vector3(transform.M31, transform.M32, transform.M33);
        xAxis = xAxis.LengthSquared() > 0f ? Vector3.Normalize(xAxis) : Vector3.UnitX;
        yAxis = yAxis.LengthSquared() > 0f ? Vector3.Normalize(yAxis) : Vector3.UnitY;
        zAxis = zAxis.LengthSquared() > 0f ? Vector3.Normalize(zAxis) : Vector3.UnitZ;
        return Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(new Matrix4x4(
            xAxis.X, xAxis.Y, xAxis.Z, 0f,
            yAxis.X, yAxis.Y, yAxis.Z, 0f,
            zAxis.X, zAxis.Y, zAxis.Z, 0f,
            0f, 0f, 0f, 1f)));
    }

    /// <summary>
    /// Relative bone transforms of one pose at an exact TimeSpan. The animation steps once with
    /// the full TimeSpan, so a time at (or past) duration lands exactly on the final key: the
    /// engine clamps a non-looping step onto duration and the final key sits at duration.
    /// </summary>
    private static Matrix4x4[] SampleBoneTransforms(Model model, ModelAnimation? animation, TimeSpan time, AssetLoadContext loadContext)
    {
        using var instance = model.CreateInstance(loadContext);
        if (animation is not null)
        {
            PlayToTimeExact(instance, animation, time);
        }

        instance.Update(TimeInterval.Zero);
        return CopyRelativeTransforms(model, instance);
    }

    /// <summary>The frame sampler's pose: 8 equal increments whose TimeSpan division truncates ticks.</summary>
    private static Matrix4x4[] SampleBoneTransformsByFrameSampler(Model model, ModelAnimation animation, float seconds, AssetLoadContext loadContext)
    {
        using var instance = model.CreateInstance(loadContext);
        PlayToTime(instance, animation, seconds);
        instance.Update(TimeInterval.Zero);
        return CopyRelativeTransforms(model, instance);
    }

    private static Matrix4x4[] CopyRelativeTransforms(Model model, ModelInstance instance)
    {
        var relative = instance.RelativeBoneTransforms;
        var transforms = new Matrix4x4[model.BoneHierarchy.Bones.Length];
        for (var i = 0; i < transforms.Length; i++)
        {
            transforms[i] = relative[i];
        }

        return transforms;
    }

    private static void PlayToTimeExact(ModelInstance instance, ModelAnimation animation, TimeSpan time)
    {
        var clamped = time > animation.Duration ? animation.Duration : time;
        var animationInstance = instance.CreateAnimationInstance(
            animation,
            AnimationMode.Once,
            AnimationFlags.StartFrameFirst,
            gameObject: null!,
            random: new SageRandom());

        animationInstance.Play();
        animationInstance.Update(new TimeInterval(TimeSpan.Zero, clamped));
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
    /// One static scale still: the posed idle frame 0 pose of one unit beside the Generals Ranger
    /// under one shared level camera (elevation 0, orbit +90 degrees, narrow field, perspective),
    /// both grounded at the real world ground Z = 0 at the same camera depth and spaced by
    /// measured on-screen widths. No per-subject scaling anywhere; the posed instance is applied
    /// through the capture's configure callback, the Ranger renders its bind pose.
    /// </summary>
    private static bool CaptureScaleStill(
        Game game,
        Model ranger,
        AssetLoadContext loadContext,
        ITestHarnessReporter reporter,
        string unitKey,
        int lod,
        ClipModel clipModel,
        ModelAnimation idleAnimation,
        string outputPath)
    {
        var label = $"{unitKey} LOD {lod.ToString(CultureInfo.InvariantCulture)} scale still";
        try
        {
            // Model-space posed bounds (identity world): the row grounding and camera fit are
            // computed from the exact pose the configure callback renders, before any yaw.
            var posedBounds = SamplePose(clipModel.Model, clipModel.Imported, idleAnimation, Matrix4x4.Identity, 0f, loadContext).Bounds;
            var rangerBounds = StandaloneModelCapture.ComputeGeometryBounds(game, ranger, out _);
            var yaw = Yaw(ScaleRowYawDegrees);

            // The posed bounds are the pose the callback will actually render, so the camera fit
            // and the grounding follow the animated silhouette, not the rest pose.
            var posedRotated = AxisAlignedBoundingBox.Transform(posedBounds, yaw);
            var rangerRotated = AxisAlignedBoundingBox.Transform(rangerBounds, yaw);
            var gap = MathF.Max(
                0.25f * (posedRotated.Max.Z - posedRotated.Min.Z),
                0.25f * (rangerRotated.Max.Z - rangerRotated.Min.Z));

            // Screen-right is -X for the +Y camera, so the RoL unit sits at the largest X and the
            // row reads left to right: unit, then Ranger.
            var totalExtent = (posedRotated.Max.X - posedRotated.Min.X) + (rangerRotated.Max.X - rangerRotated.Min.X) + gap;
            var cursor = totalExtent;
            var captureSubjects = new List<(Model Model, Matrix4x4 WorldMatrix, Action<ModelInstance>? ConfigureInstance)>();
            AxisAlignedBoundingBox? fit = null;
            var row = new (Model Model, Action<ModelInstance>? Configure, AxisAlignedBoundingBox Bounds, AxisAlignedBoundingBox Rotated)[]
            {
                (clipModel.Model, instance => PlayToTime(instance, idleAnimation, 0f), posedBounds, posedRotated),
                (ranger, null, rangerBounds, rangerRotated),
            };
            foreach (var (model, configure, bounds, rotated) in row)
            {
                var extent = rotated.Max.X - rotated.Min.X;
                var world = yaw * StandaloneModelCapture.GroundTransform(rotated, 1f, cursor - extent / 2f);
                var transformed = AxisAlignedBoundingBox.Transform(bounds, world);
                fit = fit is { } current ? AxisAlignedBoundingBox.CreateMerged(current, transformed) : transformed;
                captureSubjects.Add((model, world, configure));
                cursor -= extent + gap;
            }

            var aspect = ScaleWidth / (float)ScaleHeight;
            var tanHalfFieldOfView = MathF.Tan(ScaleFieldOfViewRadians / 2f);
            var distance = ScaleFitMargin * MathF.Max(
                (fit!.Value.Max.X - fit.Value.Min.X) / 2f / tanHalfFieldOfView,
                (fit.Value.Max.Z - fit.Value.Min.Z) / 2f * aspect / tanHalfFieldOfView);
            var camera = new StandaloneCaptureCamera(MathF.PI / 2f, 0f, distance, ScaleFieldOfViewRadians);
            var posedHeight = posedBounds.Max.Z - posedBounds.Min.Z;
            var rangerHeight = rangerBounds.Max.Z - rangerBounds.Min.Z;
            reporter.Info(
                $"{label}: order {unitKey}, {RangerModelName}, all yaw {ScaleRowYawDegrees:0} degrees (front to the +Y camera), gap {gap:0.0#}, " +
                $"camera elevation 0, orbit +90 degrees, distance {distance:0.###} engine units, horizontal FOV " +
                $"{ScaleFieldOfViewRadians * 180f / MathF.PI:0.#} degrees, viewport {ScaleWidth.ToString(CultureInfo.InvariantCulture)}x{ScaleHeight.ToString(CultureInfo.InvariantCulture)}; " +
                $"posed height {posedHeight:0.###} / Ranger {rangerHeight:0.###} = {posedHeight / rangerHeight:0.###} engine units " +
                "(log only; no per-subject scaling).");

            var options = new StandaloneCaptureOptions(
                Background: Background,
                Camera: camera,
                CameraFitBounds: fit.Value,
                GroundComparison: true);
            var warmPath = GuardedCapturePath(
                Path.Combine(Path.GetDirectoryName(outputPath)!, WarmUpDirectoryName),
                Path.GetFileNameWithoutExtension(outputPath) + "-warmup.png");
            StandaloneModelCapture.Capture(game, captureSubjects, loadContext, warmPath, new Size(ScaleWidth, ScaleHeight), options: options);
            StandaloneModelCapture.Capture(game, captureSubjects, loadContext, outputPath, new Size(ScaleWidth, ScaleHeight), options: options);
            if (!File.Exists(outputPath) || new FileInfo(outputPath).Length == 0)
            {
                reporter.Error($"Scale still '{outputPath}' was not written.");
                return false;
            }

            reporter.Info($"Captured {outputPath}");
            return true;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            reporter.Error($"[{label}] failed: {exception.GetType().Name}: {exception.Message}");
            return false;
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
        if (File.Exists(gifPath))
        {
            reporter.Error($"Refusing to overwrite existing GIF '{gifPath}'.");
            return false;
        }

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
                reporter.Error($"ffmpeg did not finish '{gifPath}' within {FfmpegTimeoutMs.ToString(CultureInfo.InvariantCulture)} ms.");
                return false;
            }

            if (process.ExitCode != 0 || !File.Exists(gifPath))
            {
                reporter.Error($"ffmpeg exited with {process.ExitCode.ToString(CultureInfo.InvariantCulture)} and did not produce '{gifPath}'.");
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

    private static string GuardedCapturePath(string directory, string fileName)
    {
        var path = Path.Combine(directory, fileName);
        if (File.Exists(path))
        {
            throw new InvalidDataException($"Refusing to overwrite existing capture '{path}'.");
        }

        return path;
    }

    private static Matrix4x4 Yaw(float degrees) => Matrix4x4.CreateRotationZ(degrees * MathF.PI / 180f);

    private static void WriteValidationGuide(string guidePath, IReadOnlyList<ClipReport> passed, Tally tally)
    {
        using var writer = new StreamWriter(guidePath);
        writer.WriteLine("# Rise of Legends BHA proof (C11c) - validation guide");
        writer.WriteLine();
        writer.WriteLine("Every clip comes from WarBuilderBigFileSystem(RISE_OF_LEGENDS_PATH) with one injected catalog");
        writer.WriteLine("(RiseOfLegendsUnitCatalog.LoadFromInstall over the text XML copies) -> binding LOD-selected through");
        writer.WriteLine("RiseOfLegendsUnitBinding.SelectLod -> RiseOfLegendsModelImporter.ImportUnit and");
        writer.WriteLine("RiseOfLegendsAnimationImporter.ImportStance (the same LOD-selected binding for both; seed 1 picks each");
        writer.WriteLine("stance's clip) -> ImportedModelMaterializer / ImportedAnimationMaterializer (composite file system) ->");
        writer.WriteLine("ModelAnimation.Bind -> ModelInstance playback -> StandaloneModelCapture.");
        writer.WriteLine("The Generals install is the rendering host only. No Generals Ranger is loaded or drawn in any animation");
        writer.WriteLine("frame; the Ranger appears only in the two scale stills.");
        writer.WriteLine("Scale rules: the importer calibration x the XML scale lives on the root bind; this scenario adds no");
        writer.WriteLine("per-subject scaling, team colour, or alpha-policy change. The animation frames use one fixed camera per");
        writer.WriteLine("clip, fitted to the union of posed bounds across every frame, under a presentation-only yaw of");
        writer.WriteLine("-60 degrees about Z. Frames sample fixed times i * duration / N at 12 fps; each frame is rendered from");
        writer.WriteLine("a fresh animation instance. Two discarded warm-up renders precede each clip; frame 0 is rendered again");
        writer.WriteLine("and must match byte-for-byte.");
        writer.WriteLine();
        writer.WriteLine($"Animation targets are validated before any frame is rendered. Missing targets: {MissingTargetsSummary(tally)}.");
        writer.WriteLine("A missing target is a channel that is not a DirectIndex in range for the bound model or one that");
        writer.WriteLine("ModelAnimation.Bind omitted. Bones without channels are normal for this corpus (the Assassin animates 23");
        writer.WriteLine($"of its 83 bones); {tally.UntargetedBones} untargeted bones were logged across validated clips, never counted as failures.");
        writer.WriteLine();
        writer.WriteLine("Exist attachments on the selected stance choices are recorded in the run log but are NOT rendered: no");
        writer.WriteLine("attachment resource is loaded or drawn in any capture.");
        writer.WriteLine();
        writer.WriteLine("## Clips");
        writer.WriteLine();
        foreach (var report in passed)
        {
            writer.WriteLine(
                $"- `{report.FileName}`: {report.FrameCount} frames under `{FramesDirectoryName}/{report.FileName}-NNN.png`, plus `{report.FileName}.gif`. {report.Check}");
            writer.WriteLine(
                $"  Loop closure (log only, no threshold): pose at t=duration vs t=0 max bone translation delta " +
                $"{report.Closure.EndToStartTranslation.ToString("0.####", CultureInfo.InvariantCulture)}, max bone rotation delta " +
                $"{report.Closure.EndToStartRotationDegrees.ToString("0.##", CultureInfo.InvariantCulture)} deg; pose at t=(n-1)*duration/n vs t=duration " +
                $"max bone translation delta {report.Closure.LastToEndTranslation.ToString("0.####", CultureInfo.InvariantCulture)}, " +
                $"max bone rotation delta {report.Closure.LastToEndRotationDegrees.ToString("0.##", CultureInfo.InvariantCulture)} deg. Closure poses step the " +
                "full TimeSpan once, so the final key at duration is evaluated exactly; a non-zero duration-vs-zero delta is the clip's own " +
                "start-end wrap gap, not a sampling artifact.");
        }

        writer.WriteLine();
        writer.WriteLine("## Scale stills");
        writer.WriteLine();
        writer.WriteLine($"- `scale-assassin.png`: Assassin (LOD 0) at its idle frame 0 posed pose beside the Generals Ranger ({RangerModelName}),");
        writer.WriteLine("  one level camera (elevation 0, orbit +90 degrees, narrow field), common ground, no per-subject scaling; the");
        writer.WriteLine("  posed instance is applied through the capture's configure instance callback.");
        writer.WriteLine($"- `scale-jaguarknight-lod2.png`: Jaguar Knight (LOD 2) at its idle frame 0 posed pose beside the Ranger, laid out the same way.");
        writer.WriteLine();
        writer.WriteLine("Automated checks establish target validity, texture binding, non-empty coverage, frame motion, and");
        writer.WriteLine("within-run repeat determinism. They do not establish visual correctness: a person must still review the frames.");
        writer.WriteLine($"Clips that failed any check produce no frames entry above (failed clips: {tally.FailedClips}).");
        writer.WriteLine($"Warm-up and repeat renders are kept under `{WarmUpDirectoryName}/` as run-local evidence and are excluded");
        writer.WriteLine($"from {HashesFileName}.");
    }

    private sealed record TargetValidation(
        int Channels,
        int BoneCount,
        int Targeted,
        int BoundClips,
        int Missing,
        int UntargetedBones,
        string? BindError);

    private sealed record PoseSample(AxisAlignedBoundingBox Bounds, Vector3[] RelativeTranslations);

    /// <summary>One materialized (unit, LOD) model shared by that unit's idle and walk clips.</summary>
    private sealed record ClipModel(
        RiseOfLegendsUnitBinding Binding,
        ImportedModel Imported,
        Model Model);

    private sealed record ClipReport(
        string FileName,
        string Check,
        int FrameCount,
        List<string> HashLines,
        ClipModel ClipModel,
        ModelAnimation Animation,
        LoopClosure Closure);

    /// <summary>Loop-closure deltas between exact-tick poses: duration vs zero, and the last sampled pose vs duration.</summary>
    private sealed record LoopClosure(
        float EndToStartTranslation,
        float EndToStartRotationDegrees,
        float LastToEndTranslation,
        float LastToEndRotationDegrees);

    private sealed class Tally
    {
        public int FailedClips;
        public int ValidatedClips;
        public int MissingTargets;
        public int UntargetedBones;
        public int MissingTextures;
        public int EmptyFrames;
        public int StaticClips;
        public int DeterminismFailures;
        public int GifFailures;
        public int ScaleStills;
        public int ScaleStillFailures;
    }
}

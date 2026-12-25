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
using Panopticon.Graphics.Cameras;
using Panopticon.Graphics.Rendering;
using Panopticon.Graphics.Shaders;
using Panopticon.Input;
using Panopticon.IO;
using Panopticon.Logic.Object;
using Panopticon.Mathematics;
using Panopticon.Settings;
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
    /// LOD 3 where its clips are target-exact (LOD 1 blends six bones on a render vertex and
    /// imports static only upstream, so no clip can animate it).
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
        using var capturer = new PersistentCapturer(game);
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

        RiseOfLegendsAmmoCatalog ammoCatalog;
        try
        {
            ammoCatalog = RiseOfLegendsAmmoCatalog.LoadFromInstall(rolRoot);
        }
        catch (InvalidDataException exception)
        {
            reporter.Error($"Rise of Legends ammo catalog failed to load: {exception.Message}");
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
            var report = CaptureClip(game, capturer, rolFileSystem, catalog, ammoCatalog, loadContext, clip, models, framesDirectory, warmupDirectory, reporter, tally);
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
            foreach (var (gifName, pattern) in report.Gifs)
            {
                var gifPath = Path.Combine(runDirectory, gifName);
                if (RenderGif(framesDirectory, pattern, FramesPerSecond, gifPath, reporter))
                {
                    hashLines.Add($"{gifName}\t{Sha256Hex(gifPath)}");
                }
                else
                {
                    tally.GifFailures++;
                }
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
            if (CaptureScaleStill(game, capturer, ranger, loadContext, reporter, unitKey, lod, idle.ClipModel, idle.Animation, idle.Attachments, stillPath))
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
            $"Attachments drawn: {tally.AttachmentsDrawn.ToString(CultureInfo.InvariantCulture)} of {tally.AttachmentSlots.ToString(CultureInfo.InvariantCulture)}. " +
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
        PersistentCapturer capturer,
        FileSystem rolFileSystem,
        RiseOfLegendsUnitCatalog catalog,
        RiseOfLegendsAmmoCatalog ammoCatalog,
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
                        " (drawn when the resolver classifies the window as full clip)"));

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

            subject = $"preparing Exist attachments of '{clip.Stance}'";
            var attachments = new List<RiseOfLegendsBhaProofAttachment>();
            if (choice.Attachments.Count > 0)
            {
                tally.AttachmentSlots += choice.Attachments.Count;
                foreach (var existAttachment in choice.Attachments)
                {
                    var prepared = RiseOfLegendsBhaProofAttachment.Prepare(
                        binding,
                        existAttachment,
                        ammoCatalog,
                        duration,
                        model,
                        rolFileSystem,
                        loadContext,
                        reporter,
                        label);
                    if (prepared is null)
                    {
                        return null;
                    }

                    attachments.Add(prepared);
                }
            }

            int[] interestBones = [];
            int[] forearmSlots = [];
            var rightHandIndex = -1;
            var leftHandIndex = -1;
            if (attachments.Count > 0)
            {
                subject = "locating hand bones for attachment checks";
                var rightHand = FindBoneIndex(model, "Bip01 R Hand");
                var leftHand = FindBoneIndex(model, "Bip01 L Hand");
                var rightForearm = rightHand is null ? null : model.BoneHierarchy.Bones[rightHand.Value].Parent?.Index;
                var leftForearm = leftHand is null ? null : model.BoneHierarchy.Bones[leftHand.Value].Parent?.Index;
                if (rightHand is null || leftHand is null || rightForearm is null || leftForearm is null)
                {
                    reporter.Error(
                        $"[{label}] hand and forearm bones ('Bip01 R Hand', 'Bip01 L Hand' and their parents) are required for the attachment " +
                        "proximity log and close view; the clip fails rather than skipping the checks.");
                    return null;
                }

                rightHandIndex = rightHand.Value;
                leftHandIndex = leftHand.Value;
                interestBones = [rightHandIndex, leftHandIndex, rightForearm.Value, leftForearm.Value];
                forearmSlots = [2, 3];
            }

            subject = $"framing '{clip.Stance}' over {frameCount.ToString(CultureInfo.InvariantCulture)} fixed poses";
            var posedBounds = new AxisAlignedBoundingBox[frameCount];
            var posedHeights = new float[frameCount];
            var translations = new Vector3[frameCount][];
            var attachmentWorlds = attachments.Select(attachment => new Matrix4x4[frameCount]).ToArray();
            var attachmentWorldBounds = attachments.Select(attachment => new AxisAlignedBoundingBox[frameCount]).ToArray();
            var interestWorldBounds = new AxisAlignedBoundingBox?[frameCount][];
            AxisAlignedBoundingBox? fit = null;
            for (var i = 0; i < frameCount; i++)
            {
                var sample = SamplePose(model, clipModel.Imported, animation, world, times[i], loadContext, interestBones);
                posedBounds[i] = sample.Bounds;
                posedHeights[i] = sample.Bounds.Max.Z - sample.Bounds.Min.Z;
                translations[i] = Array.ConvertAll(sample.RelativeTransforms, transform => transform.Translation);
                interestWorldBounds[i] = sample.InterestBounds;
                for (var a = 0; a < attachments.Count; a++)
                {
                    attachmentWorlds[a][i] = attachments[a].WorldFor(sample.RelativeTransforms[attachments[a].GripBoneIndex], world);
                    attachmentWorldBounds[a][i] = AxisAlignedBoundingBox.Transform(attachments[a].LocalBounds, attachmentWorlds[a][i]);
                }

                fit = fit is { } current ? AxisAlignedBoundingBox.CreateMerged(current, sample.Bounds) : sample.Bounds;
                for (var a = 0; a < attachments.Count; a++)
                {
                    fit = AxisAlignedBoundingBox.CreateMerged(fit.Value, attachmentWorldBounds[a][i]);
                }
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

            var bindSample = SamplePose(model, clipModel.Imported, null, world, 0f, loadContext, interestBones);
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

            for (var a = 0; a < attachments.Count; a++)
            {
                // Scale check: the musket's world long-axis extent must equal the raw source
                // extent x XML scale x LegendsToEngineScale, the unit factor arriving only through
                // the posed grip bone transform.
                var attachment = attachments[a];
                subject = $"checking attachment scale of '{attachment.AmmoName}'";
                var localExtent = Vector3.Distance(attachment.LongAxisLocalStart, attachment.LongAxisLocalEnd);
                var expected = localExtent * binding.Scale * RiseOfLegendsModelImporter.LegendsToEngineScale;
                var minExtent = float.PositiveInfinity;
                var maxExtent = 0f;
                for (var i = 0; i < frameCount; i++)
                {
                    var length = Vector3.Distance(
                        attachment.LongAxisWorldStart(attachmentWorlds[a][i]),
                        attachment.LongAxisWorldEnd(attachmentWorlds[a][i]));
                    minExtent = MathF.Min(minExtent, length);
                    maxExtent = MathF.Max(maxExtent, length);
                }

                reporter.Info(
                    $"[{label}] attachment scale: '{attachment.AmmoName}' long-axis world extent min {minExtent.ToString("0.####", CultureInfo.InvariantCulture)} / " +
                    $"max {maxExtent.ToString("0.####", CultureInfo.InvariantCulture)} engine units over {frameCount.ToString(CultureInfo.InvariantCulture)} frames, " +
                    $"expected local extent {localExtent.ToString("0.###", CultureInfo.InvariantCulture)} x XML scale {binding.Scale.ToString("0.######", CultureInfo.InvariantCulture)} x " +
                    $"calibration {RiseOfLegendsModelImporter.LegendsToEngineScale.ToString("0.######", CultureInfo.InvariantCulture)} = " +
                    $"{expected.ToString("0.####", CultureInfo.InvariantCulture)} (asserted within 0.5 percent).");
                if (MathF.Abs(minExtent - expected) > expected * 0.005f || MathF.Abs(maxExtent - expected) > expected * 0.005f)
                {
                    reporter.Error(
                        $"[{label}] attachment '{attachment.AmmoName}' world extent {minExtent.ToString("0.####", CultureInfo.InvariantCulture)}.." +
                        $"{maxExtent.ToString("0.####", CultureInfo.InvariantCulture)} deviates from the expected {expected.ToString("0.####", CultureInfo.InvariantCulture)} " +
                        "by more than 0.5 percent; the clip fails.");
                    return null;
                }
            }

            if (attachments.Count > 0)
            {
                // Proximity log: hand-to-musket-long-axis and grip-to-right-hand distances over
                // all frames, log only, no threshold.
                subject = "logging attachment proximity";
                var attachment = attachments[0];
                var rightHandMin = float.PositiveInfinity;
                var rightHandMax = 0f;
                var leftHandMin = float.PositiveInfinity;
                var leftHandMax = 0f;
                var gripHandMin = float.PositiveInfinity;
                var gripHandMax = 0f;
                for (var i = 0; i < frameCount; i++)
                {
                    var segmentStart = attachment.LongAxisWorldStart(attachmentWorlds[0][i]);
                    var segmentEnd = attachment.LongAxisWorldEnd(attachmentWorlds[0][i]);
                    var rightHandWorld = Vector3.Transform(translations[i][rightHandIndex], world);
                    var leftHandWorld = Vector3.Transform(translations[i][leftHandIndex], world);
                    var gripWorld = Vector3.Transform(translations[i][attachment.GripBoneIndex], world);
                    rightHandMin = MathF.Min(rightHandMin, RiseOfLegendsBhaProofAttachment.DistancePointSegment(rightHandWorld, segmentStart, segmentEnd));
                    rightHandMax = MathF.Max(rightHandMax, RiseOfLegendsBhaProofAttachment.DistancePointSegment(rightHandWorld, segmentStart, segmentEnd));
                    leftHandMin = MathF.Min(leftHandMin, RiseOfLegendsBhaProofAttachment.DistancePointSegment(leftHandWorld, segmentStart, segmentEnd));
                    leftHandMax = MathF.Max(leftHandMax, RiseOfLegendsBhaProofAttachment.DistancePointSegment(leftHandWorld, segmentStart, segmentEnd));
                    gripHandMin = MathF.Min(gripHandMin, Vector3.Distance(gripWorld, rightHandWorld));
                    gripHandMax = MathF.Max(gripHandMax, Vector3.Distance(gripWorld, rightHandWorld));
                }

                reporter.Info(
                    $"[{label}] attachment proximity: '{attachment.AmmoName}' long-axis segment to right hand min " +
                    $"{rightHandMin.ToString("0.####", CultureInfo.InvariantCulture)} / max {rightHandMax.ToString("0.####", CultureInfo.InvariantCulture)}, " +
                    $"to left hand min {leftHandMin.ToString("0.####", CultureInfo.InvariantCulture)} / max {leftHandMax.ToString("0.####", CultureInfo.InvariantCulture)}, " +
                    $"grip node to right hand min {gripHandMin.ToString("0.####", CultureInfo.InvariantCulture)} / max {gripHandMax.ToString("0.####", CultureInfo.InvariantCulture)} " +
                    $"engine units over {frameCount.ToString(CultureInfo.InvariantCulture)} frames (log only, no threshold).");
            }

            float? handGapMin = null;
            float? handGapMax = null;
            var handGapVertices = 0;
            if (attachments.Count > 0)
            {
                // Hand-to-musket-surface gap over all frames, log only, no threshold: per frame
                // the closest distance over the right-hand vertices (the hand and its named
                // finger bones only) to the musket's index-buffer triangle surface; the log
                // carries the min and max of that per-frame value. Zero vertices fail the clip.
                subject = "measuring hand-to-musket surface gap";
                var gap = MeasureHandSurfaceGap(model, clipModel.Imported, animation, attachments[0], attachmentWorlds[0], world, times, loadContext);
                handGapMin = gap.Min;
                handGapMax = gap.Max;
                handGapVertices = gap.VertexCount;
                reporter.Info(
                    $"[{label}] musket hand gap: closest distance per frame from the posed vertices dominated by 'Bip01 R Hand' and its 'Bip01 R Finger' bones " +
                    $"({gap.VertexCount.ToString(CultureInfo.InvariantCulture)} vertices) to the musket triangle surface built from the mesh index buffer, " +
                    $"min {gap.Min.ToString("0.####", CultureInfo.InvariantCulture)} / max {gap.Max.ToString("0.####", CultureInfo.InvariantCulture)} " +
                    $"engine units over {frameCount.ToString(CultureInfo.InvariantCulture)} frames (per-frame closest vertex-to-surface distance; no intersection test, " +
                    "zero would mean the closest vertex lies on the surface; log only, no threshold).");
            }

            var options = new StandaloneCaptureOptions(
                Background: Background,
                CameraFitBounds: fitBounds);

            subject = $"warming up renders of '{clip.FileName}'";
            for (var w = 0; w < WarmUpRenders; w++)
            {
                var warmPath = GuardedCapturePath(warmupDirectory, $"{clip.FileName}-warmup-{w}.png");
                RenderFrame(game, capturer, model, animation, attachments, attachmentWorlds, 0, world, 0f, loadContext, warmPath, options);
            }

            subject = $"capturing frames of '{clip.FileName}'";
            var hashLines = new List<string>(frameCount);
            var gifs = new List<(string GifFileName, string Pattern)> { (clip.FileName + ".gif", $"{clip.FileName}-???.png") };
            var frameHashes = new List<string>(frameCount);
            var frameFiles = new List<string>(frameCount);
            for (var i = 0; i < frameCount; i++)
            {
                var name = $"{clip.FileName}-{i:000}.png";
                var path = Path.Combine(framesDirectory, name);
                RenderFrame(game, capturer, model, animation, attachments, attachmentWorlds, i, world, times[i], loadContext, path, options);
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

            if (attachments.Count > 0)
            {
                var viewErrors = CaptureAttachmentViews(
                    game,
                    capturer,
                    model,
                    animation,
                    attachments,
                    clipModel.Imported,
                    clip,
                    label,
                    times,
                    loadContext,
                    interestBones,
                    forearmSlots,
                    framesDirectory,
                    warmupDirectory,
                    reporter,
                    hashLines,
                    gifs);
                if (viewErrors > 0)
                {
                    reporter.Error($"[{label}] {viewErrors.ToString(CultureInfo.InvariantCulture)} attachment view captures failed; the clip fails.");
                    return null;
                }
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
            RenderFrame(game, capturer, model, animation, attachments, attachmentWorlds, 0, world, times[0], loadContext, repeatPath, options);
            var repeatSha = Sha256Hex(repeatPath);
            if (!string.Equals(repeatSha, frameHashes[0], StringComparison.Ordinal))
            {
                tally.DeterminismFailures++;
                reporter.Error($"[{label}] repeat render of frame 0 differs from the first render.");
                return null;
            }

            tally.AttachmentsDrawn += attachments.Count;
            reporter.Info(
                $"[{label}] captured {frameCount.ToString(CultureInfo.InvariantCulture)} frames at {FramesPerSecond.ToString(CultureInfo.InvariantCulture)} fps " +
                $"({duration.ToString("0.####", CultureInfo.InvariantCulture)} s clip), min coverage {Pct(minCoverage)}, " +
                $"{distinct.ToString(CultureInfo.InvariantCulture)} distinct frames, repeat render identical.");
            return new ClipReport(
                clip.FileName,
                clip.Check,
                frameCount,
                hashLines,
                gifs,
                clipModel,
                animation,
                closure,
                attachments,
                string.Join(
                    "; ",
                    attachments.Select(attachment => $"{attachment.AmmoName} on '{attachment.NodeName}' " +
                        $"(window [{attachment.StartMilliseconds.ToString(CultureInfo.InvariantCulture)}..{attachment.EndMilliseconds.ToString(CultureInfo.InvariantCulture)}] ms)")),
                handGapMin,
                handGapMax,
                handGapVertices);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            reporter.Error($"[{label}] failed while {subject}: {exception}");
            return null;
        }
    }

    /// <summary>
    /// The four attachment views of one clip, at the same sampled times as the main frames:
    /// close (musket plus both forearms in the fit, front three-quarter, which shares the main
    /// view's yaw so its poses are reused), side (full body plus musket, yaw 0, one profile),
    /// farside (full body plus musket, yaw 180, the opposite profile), and back (full body plus
    /// musket, opposite three-quarter). Each view gets warm-up renders, its own camera fit, frame
    /// hashes, and a GIF plan; a failed capture reports an error the caller turns into a clip
    /// failure.
    /// </summary>
    private static int CaptureAttachmentViews(
        Game game,
        PersistentCapturer capturer,
        Model model,
        ModelAnimation animation,
        List<RiseOfLegendsBhaProofAttachment> attachments,
        ImportedModel imported,
        (string UnitKey, int Lod, string Stance, string FileName, string Check) clip,
        string label,
        float[] times,
        AssetLoadContext loadContext,
        int[] interestBones,
        int[] forearmSlots,
        string framesDirectory,
        string warmupDirectory,
        ITestHarnessReporter reporter,
        List<string> hashLines,
        List<(string GifFileName, string Pattern)> gifs)
    {
        var failures = 0;
        var frameCount = times.Length;
        var views = new (string Suffix, float YawDegrees, bool CloseFit)[]
        {
            ("close", CaptureYawDegrees, true),
            ("side", 0f, false),
            ("farside", 180f, false),
            ("back", CaptureYawDegrees + 180f, false),
        };
        foreach (var view in views)
        {
            var viewWorld = Yaw(view.YawDegrees);
            var viewAttachmentWorlds = attachments.Select(attachment => new Matrix4x4[frameCount]).ToArray();
            AxisAlignedBoundingBox? viewFit = null;
            for (var i = 0; i < frameCount; i++)
            {
                var sample = SamplePose(model, imported, animation, viewWorld, times[i], loadContext, interestBones);
                for (var a = 0; a < attachments.Count; a++)
                {
                    viewAttachmentWorlds[a][i] = attachments[a].WorldFor(sample.RelativeTransforms[attachments[a].GripBoneIndex], viewWorld);
                    var attachmentBounds = AxisAlignedBoundingBox.Transform(attachments[a].LocalBounds, viewAttachmentWorlds[a][i]);
                    viewFit = viewFit is { } current ? AxisAlignedBoundingBox.CreateMerged(current, attachmentBounds) : attachmentBounds;
                    if (view.CloseFit)
                    {
                        foreach (var slot in forearmSlots)
                        {
                            if (sample.InterestBounds[slot] is { } box)
                            {
                                viewFit = AxisAlignedBoundingBox.CreateMerged(viewFit.Value, box);
                            }
                        }
                    }
                    else
                    {
                        viewFit = AxisAlignedBoundingBox.CreateMerged(viewFit.Value, sample.Bounds);
                    }
                }
            }

            if (viewFit is not { } fitBounds)
            {
                reporter.Error($"[{label}] attachment view '{view.Suffix}' produced no fit bounds.");
                failures++;
                continue;
            }

            var viewLabel = $"{clip.FileName}-{view.Suffix}";
            var viewOptions = new StandaloneCaptureOptions(Background: Background, CameraFitBounds: fitBounds);
            for (var w = 0; w < WarmUpRenders; w++)
            {
                var warmPath = GuardedCapturePath(warmupDirectory, $"{viewLabel}-warmup-{w}.png");
                RenderFrame(game, capturer, model, animation, attachments, viewAttachmentWorlds, 0, viewWorld, 0f, loadContext, warmPath, viewOptions);
            }

            var failed = false;
            for (var i = 0; i < frameCount; i++)
            {
                var name = $"{viewLabel}-{i:000}.png";
                var path = Path.Combine(framesDirectory, name);
                RenderFrame(game, capturer, model, animation, attachments, viewAttachmentWorlds, i, viewWorld, times[i], loadContext, path, viewOptions);
                if (!File.Exists(path) || new FileInfo(path).Length == 0)
                {
                    reporter.Error($"[{label}] frame '{path}' was not written.");
                    failed = true;
                    break;
                }

                hashLines.Add($"{FramesDirectoryName}/{name}\t{Sha256Hex(path)}");
            }

            if (failed)
            {
                failures++;
                continue;
            }

            gifs.Add(($"{viewLabel}.gif", $"{viewLabel}-???.png"));
            reporter.Info(
                $"[{label}] attachment view '{view.Suffix}': {frameCount.ToString(CultureInfo.InvariantCulture)} frames at yaw " +
                $"{view.YawDegrees.ToString("0", CultureInfo.InvariantCulture)} degrees, fit bounds " +
                $"{Describe(fitBounds)}, GIF '{viewLabel}.gif'.");
        }

        return failures;
    }

    private static string Describe(in AxisAlignedBoundingBox bounds)
    {
        return $"min ({bounds.Min.X:0.###}, {bounds.Min.Y:0.###}, {bounds.Min.Z:0.###}), size " +
            $"({bounds.Max.X - bounds.Min.X:0.###}, {bounds.Max.Y - bounds.Min.Y:0.###}, {bounds.Max.Z - bounds.Min.Z:0.###})";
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
            reporter.Error($"[{label}] failed while {subject}: {exception}");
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
    /// model-space relative bone transforms for the seam, closure, and attachment placement logs,
    /// plus per-interest-bone deformed world bounds for the attachment close view. A null
    /// animation skips stepping: the bounds are the rest (bind) pose and the transforms the bind
    /// pose's.
    /// </summary>
    private static PoseSample SamplePose(
        Model model,
        ImportedModel imported,
        ModelAnimation? animation,
        Matrix4x4 world,
        float seconds,
        AssetLoadContext loadContext,
        int[] interestBones)
    {
        var min = new Vector3(float.MaxValue);
        var max = new Vector3(float.MinValue);
        var bones = model.BoneHierarchy.Bones;
        var interestBounds = new AxisAlignedBoundingBox?[interestBones.Length];
        var interestMin = new Vector3[interestBones.Length];
        var interestMax = new Vector3[interestBones.Length];

        using var instance = model.CreateInstance(loadContext);
        if (animation is not null)
        {
            PlayToTime(instance, animation, seconds);
        }

        instance.Update(TimeInterval.Zero);

        var relative = instance.RelativeBoneTransforms;
        var transforms = new Matrix4x4[bones.Length];
        for (var i = 0; i < bones.Length; i++)
        {
            transforms[i] = relative[i];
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
                    if (interestBones.Length > 0)
                    {
                        var dominant = DominantBoneIndex(vertex);
                        for (var b = 0; b < interestBones.Length; b++)
                        {
                            if (interestBones[b] != dominant)
                            {
                                continue;
                            }

                            interestMin[b] = interestBounds[b] is null ? deformed : Vector3.Min(interestMin[b], deformed);
                            interestMax[b] = interestBounds[b] is null ? deformed : Vector3.Max(interestMax[b], deformed);
                            interestBounds[b] = new AxisAlignedBoundingBox(interestMin[b], interestMax[b]);
                        }
                    }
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

        for (var b = 0; b < interestBones.Length; b++)
        {
            if (interestBounds[b] is { } box)
            {
                interestBounds[b] = AxisAlignedBoundingBox.Transform(box, world);
            }
        }

        return new PoseSample(new AxisAlignedBoundingBox(min, max), transforms, interestBounds);
    }

    /// <summary>The skinning slot carrying the largest weight; buckets a vertex to its dominant bone.</summary>
    private static int DominantBoneIndex(ImportedVertex vertex)
    {
        var index = vertex.BoneIndex0;
        var best = vertex.BoneWeight0;
        if (vertex.BoneWeight1 > best)
        {
            index = vertex.BoneIndex1;
            best = vertex.BoneWeight1;
        }

        if (vertex.BoneWeight2 > best)
        {
            index = vertex.BoneIndex2;
            best = vertex.BoneWeight2;
        }

        if (vertex.BoneWeight3 > best)
        {
            index = vertex.BoneIndex3;
        }

        return (int)index;
    }

    /// <summary>
    /// Hand-to-musket surface gap over the sampled frames (log only): per frame, the closest
    /// distance from any posed vertex whose dominant skinning bone is 'Bip01 R Hand' or one of
    /// its 'Bip01 R Finger' bones to the attachment's triangle surface in world space; the
    /// reported min and max are the extremes of that per-frame closest distance over the frames.
    /// The musket triangles come from the attachment mesh's index buffer. Vertex-to-surface
    /// distance only; intersection is not detected, and zero would mean the closest vertex lies
    /// on the surface.
    /// </summary>
    private static (float Min, float Max, int VertexCount) MeasureHandSurfaceGap(
        Model model,
        ImportedModel imported,
        ModelAnimation animation,
        RiseOfLegendsBhaProofAttachment attachment,
        Matrix4x4[] attachmentWorlds,
        Matrix4x4 world,
        float[] times,
        AssetLoadContext loadContext)
    {
        var bones = model.BoneHierarchy.Bones;
        var handIndex = FindBoneIndex(model, "Bip01 R Hand")
            ?? throw new InvalidOperationException("The model carries no 'Bip01 R Hand' bone; the hand gap is undefined.");

        // The vertex set is the hand bone plus its named finger bones only, never the whole
        // subtree: the grip0 attachment node is a hand child and its vertices are not hand skin.
        var handBones = new HashSet<int> { handIndex };
        for (var i = 0; i < bones.Length; i++)
        {
            if (bones[i].Name.StartsWith("Bip01 R Finger", StringComparison.OrdinalIgnoreCase))
            {
                handBones.Add(i);
            }
        }

        // The musket's triangles come from the attachment mesh's index buffer: each triple of
        // indices addresses one triangle of the local geometry, transformed per frame by the
        // attachment world matrix.
        var triangles = new List<(Vector3 A, Vector3 B, Vector3 C)>();
        foreach (var subObject in attachment.Imported.SubObjects)
        {
            if (subObject.RenderObject is ImportedMesh mesh)
            {
                for (var triangle = 0; triangle + 2 < mesh.Indices.Count; triangle += 3)
                {
                    triangles.Add((
                        mesh.Vertices[mesh.Indices[triangle]].Position,
                        mesh.Vertices[mesh.Indices[triangle + 1]].Position,
                        mesh.Vertices[mesh.Indices[triangle + 2]].Position));
                }
            }
        }

        // The right-hand vertex set is fixed across frames: skinning weights are import data and
        // do not move between bones during playback.
        var handVertices = new List<ImportedVertex>();
        for (var i = 0; i < model.SubObjects.Length && i < imported.SubObjects.Count; i++)
        {
            if (imported.SubObjects[i].RenderObject is not ImportedMesh mesh || !mesh.IsSkinned)
            {
                continue;
            }

            foreach (var vertex in mesh.Vertices)
            {
                if (handBones.Contains(DominantBoneIndex(vertex)))
                {
                    handVertices.Add(vertex);
                }
            }
        }

        if (handVertices.Count == 0)
        {
            throw new InvalidOperationException(
                "No posed vertices are dominated by 'Bip01 R Hand' or its 'Bip01 R Finger' bones; the hand gap has no measurement.");
        }

        var min = float.PositiveInfinity;
        var max = 0f;
        using var instance = model.CreateInstance(loadContext);
        for (var frame = 0; frame < times.Length; frame++)
        {
            PlayToTime(instance, animation, times[frame]);
            instance.Update(TimeInterval.Zero);
            var relative = instance.RelativeBoneTransforms;
            var attachmentWorld = attachmentWorlds[frame];

            // Per frame: the closest vertex-to-surface distance over the right-hand vertices;
            // the reported min and max are the extremes of this value across the frames.
            var frameClosest = float.PositiveInfinity;
            foreach (var vertex in handVertices)
            {
                var deformed =
                    Vector3.Transform(vertex.Position, bones[vertex.BoneIndex0].InverseBindMatrix * relative[vertex.BoneIndex0]) * vertex.BoneWeight0
                    + Vector3.Transform(vertex.Position, bones[vertex.BoneIndex1].InverseBindMatrix * relative[vertex.BoneIndex1]) * vertex.BoneWeight1
                    + Vector3.Transform(vertex.Position, bones[vertex.BoneIndex2].InverseBindMatrix * relative[vertex.BoneIndex2]) * vertex.BoneWeight2
                    + Vector3.Transform(vertex.Position, bones[vertex.BoneIndex3].InverseBindMatrix * relative[vertex.BoneIndex3]) * vertex.BoneWeight3;
                var point = Vector3.Transform(deformed, world);
                frameClosest = MathF.Min(frameClosest, MusketSurfaceDistance(point, triangles, attachmentWorld));
            }

            min = MathF.Min(min, frameClosest);
            max = MathF.Max(max, frameClosest);
        }

        return (min, max, handVertices.Count);
    }

    /// <summary>
    /// Shortest distance from the point to the attachment triangles transformed by the attachment
    /// world: the minimum over triangles of the exact point-to-triangle distance, so the result is
    /// a vertex-to-surface distance and never detects or requires intersection.
    /// </summary>
    private static float MusketSurfaceDistance(Vector3 point, List<(Vector3 A, Vector3 B, Vector3 C)> triangles, Matrix4x4 attachmentWorld)
    {
        var best = float.PositiveInfinity;
        foreach (var (a, b, c) in triangles)
        {
            best = MathF.Min(best, PointTriangleDistance(
                point,
                Vector3.Transform(a, attachmentWorld),
                Vector3.Transform(b, attachmentWorld),
                Vector3.Transform(c, attachmentWorld)));
        }

        return best;
    }

    /// <summary>Exact point-to-triangle distance by the closest-point region test (Ericson 5.1.5).</summary>
    private static float PointTriangleDistance(Vector3 point, Vector3 a, Vector3 b, Vector3 c)
    {
        var ab = b - a;
        var ac = c - a;
        var ap = point - a;
        var normal = Vector3.Cross(ab, ac);
        var normalLengthSquared = normal.LengthSquared();

        var d1 = Vector3.Dot(ab, ap);
        var d2 = Vector3.Dot(ac, ap);
        if (d1 <= 0f && d2 <= 0f)
        {
            return Vector3.Distance(point, a);
        }

        var bp = point - b;
        var d3 = Vector3.Dot(ab, bp);
        var d4 = Vector3.Dot(ac, bp);
        if (d3 >= 0f && d4 <= d3)
        {
            return Vector3.Distance(point, b);
        }

        var vc = (d1 * d4) - (d3 * d2);
        if (vc <= 0f && d1 >= 0f && d3 <= 0f)
        {
            var v = d1 / (d1 - d3);
            return Vector3.Distance(point, a + (v * ab));
        }

        var cp = point - c;
        var d5 = Vector3.Dot(ab, cp);
        var d6 = Vector3.Dot(ac, cp);
        if (d6 >= 0f && d5 <= d6)
        {
            return Vector3.Distance(point, c);
        }

        var vb = (d5 * d2) - (d1 * d6);
        if (vb <= 0f && d2 >= 0f && d6 <= 0f)
        {
            var w = d2 / (d2 - d6);
            return Vector3.Distance(point, a + (w * ac));
        }

        var va = (d3 * d6) - (d5 * d4);
        if (va <= 0f && (d4 - d3) >= 0f && (d5 - d6) >= 0f)
        {
            var w = (d4 - d3) / ((d4 - d3) + (d5 - d6));
            return Vector3.Distance(point, b + (w * (c - b)));
        }

        if (normalLengthSquared < 1e-12f)
        {
            // Degenerate triangle: the distance to its longest edge is the closest surface
            // analogue.
            return MathF.Min(
                RiseOfLegendsBhaProofAttachment.DistancePointSegment(point, a, b),
                MathF.Min(RiseOfLegendsBhaProofAttachment.DistancePointSegment(point, b, c), RiseOfLegendsBhaProofAttachment.DistancePointSegment(point, c, a)));
        }

        var closest = point - ((Vector3.Dot(point - a, normal) / normalLengthSquared) * normal);
        return Vector3.Distance(point, closest);
    }

    private static int? FindBoneIndex(Model model, string name)
    {
        var bones = model.BoneHierarchy.Bones;
        for (var i = 0; i < bones.Length; i++)
        {
            if (string.Equals(bones[i].Name, name, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        return null;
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
    /// its time, never on the frames before it. Each attachment is placed by its world matrix for
    /// <paramref name="frameIndex"/>; the attachment model itself plays nothing.
    /// </summary>
    private static void RenderFrame(
        Game game,
        PersistentCapturer? capturer,
        Model model,
        ModelAnimation animation,
        IReadOnlyList<RiseOfLegendsBhaProofAttachment> attachments,
        Matrix4x4[][] attachmentWorlds,
        int frameIndex,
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
        for (var a = 0; a < attachments.Count; a++)
        {
            subjects.Add((attachments[a].Model, attachmentWorlds[a][frameIndex], null));
        }

        if (capturer is not null)
        {
            capturer.Capture(subjects, loadContext, path, new Size(CaptureSize, CaptureSize), options);
        }
        else
        {
            StandaloneModelCapture.Capture(game, subjects, loadContext, path, new Size(CaptureSize, CaptureSize), options);
        }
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
        PersistentCapturer capturer,
        Model ranger,
        AssetLoadContext loadContext,
        ITestHarnessReporter reporter,
        string unitKey,
        int lod,
        ClipModel clipModel,
        ModelAnimation idleAnimation,
        List<RiseOfLegendsBhaProofAttachment> attachments,
        string outputPath)
    {
        var label = $"{unitKey} LOD {lod.ToString(CultureInfo.InvariantCulture)} scale still";
        try
        {
            // Model-space posed bounds (identity world): the row grounding and camera fit are
            // computed from the exact pose the configure callback renders, before any yaw.
            var posedBounds = SamplePose(clipModel.Model, clipModel.Imported, idleAnimation, Matrix4x4.Identity, 0f, loadContext, Array.Empty<int>()).Bounds;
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

            // The unit's drawn attachments follow the unit's row world through the same placement
            // rule as the frames: K x posed grip model-space x row world.
            if (attachments.Count > 0)
            {
                var unitWorld = captureSubjects[0].WorldMatrix;
                var zeroTransforms = SampleBoneTransforms(clipModel.Model, idleAnimation, TimeSpan.Zero, loadContext);
                foreach (var attachment in attachments)
                {
                    var attachmentWorld = attachment.WorldFor(zeroTransforms[attachment.GripBoneIndex], unitWorld);
                    fit = AxisAlignedBoundingBox.CreateMerged(
                        fit!.Value,
                        AxisAlignedBoundingBox.Transform(attachment.LocalBounds, attachmentWorld));
                    captureSubjects.Add((attachment.Model, attachmentWorld, null));
                }

                reporter.Info(
                    $"{label}: drawn attachment {string.Join(", ", attachments.Select(attachment => attachment.AmmoName))} placed on the posed grip node.");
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
            if (attachments.Count > 0)
            {
                // The still carries the attachment subjects, so it renders through the persistent
                // capturer like the attachment frames.
                capturer.Capture(captureSubjects, loadContext, warmPath, new Size(ScaleWidth, ScaleHeight), options: options);
                capturer.Capture(captureSubjects, loadContext, outputPath, new Size(ScaleWidth, ScaleHeight), options: options);
            }
            else
            {
                StandaloneModelCapture.Capture(game, captureSubjects, loadContext, warmPath, new Size(ScaleWidth, ScaleHeight), options: options);
                StandaloneModelCapture.Capture(game, captureSubjects, loadContext, outputPath, new Size(ScaleWidth, ScaleHeight), options: options);
            }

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
        writer.WriteLine("Exist attachments on the selected stance choices ARE drawn. The production resolver classifies the window");
        writer.WriteLine("(an attachment is drawn only when its window covers the whole clip: start 0 and end at or past the clip");
        writer.WriteLine("duration in milliseconds), RiseOfLegendsModelImporter.ImportAttachment imports the AMMO model at bind scale 1");
        writer.WriteLine("textured, and placement follows the rule inferred from the corpus (not confirmed against the running game):");
        writer.WriteLine("attachmentWorld = CreateFromQuaternion(K) x the posed grip node's model-space transform x the unit world, per");
        writer.WriteLine("sampled pose, with K the node's stored BH3 bind quaternion reflected once through the");
        writer.WriteLine("RiseOfLegendsCoordinates boundary by RiseOfLegendsAttachNodeResolver, and the unit");
        writer.WriteLine("factor (XML scale x LegendsToEngineScale) arriving only through that bone transform. The placement is inferred, not");
        writer.WriteLine("confirmed against the game; judge it by visual review of the frames and stills. Nothing about the placement, K,");
        writer.WriteLine("or offsets was tuned for appearance.");
        writer.WriteLine();
        writer.WriteLine("Clips with a drawn attachment also capture four attachment views at the same sampled times, each as frames");
        writer.WriteLine("under frames/ plus a GIF and hashes entries: <clip>-close (hands and whole musket, camera fitted to the");
        writer.WriteLine("musket plus both forearms over the clip, front three-quarter), <clip>-side (full body plus musket, yaw 0,");
        writer.WriteLine("one profile), <clip>-farside (full body plus musket, yaw 180, the opposite profile), and <clip>-back (full");
        writer.WriteLine("body plus musket, opposite three-quarter). The camera fit of the main frames includes the attachment at");
        writer.WriteLine("every sampled pose.");
        writer.WriteLine();
        writer.WriteLine("## Clips");
        writer.WriteLine();
        foreach (var report in passed)
        {
            writer.WriteLine(
                $"- `{report.FileName}`: {report.FrameCount} frames under `{FramesDirectoryName}/{report.FileName}-NNN.png`, plus `{report.FileName}.gif`. {report.Check}");
            if (report.Attachments.Count > 0)
            {
                writer.WriteLine(
                    $"  Drawn attachment: {report.AttachmentSummary}, placed by the inferred rule above in every frame, the scale still, and the");
                writer.WriteLine(
                    $"  `{report.FileName}-close` / `{report.FileName}-side` / `{report.FileName}-farside` / `{report.FileName}-back` views (frames plus GIF and hashes entries each).");
            }

            writer.WriteLine(
                $"  Loop closure (log only, no threshold): pose at t=duration vs t=0 max bone translation delta " +
                $"{report.Closure.EndToStartTranslation.ToString("0.####", CultureInfo.InvariantCulture)}, max bone rotation delta " +
                $"{report.Closure.EndToStartRotationDegrees.ToString("0.##", CultureInfo.InvariantCulture)} deg; pose at t=(n-1)*duration/n vs t=duration " +
                $"max bone translation delta {report.Closure.LastToEndTranslation.ToString("0.####", CultureInfo.InvariantCulture)}, " +
                $"max bone rotation delta {report.Closure.LastToEndRotationDegrees.ToString("0.##", CultureInfo.InvariantCulture)} deg. Closure poses step the " +
                "full TimeSpan once, so the final key at duration is evaluated exactly; a non-zero duration-vs-zero delta is the clip's own " +
                "start-end wrap gap, not a sampling artifact.");
            if (report.HandGapMin is { } gapMin)
            {
                writer.WriteLine(
                    $"  Musket hand gap (log only, no threshold): closest distance per frame from the posed vertices dominated by " +
                    $"'Bip01 R Hand' and its 'Bip01 R Finger' bones ({report.HandGapVertexCount.ToString(CultureInfo.InvariantCulture)} vertices) to the musket triangle surface built from " +
                    $"the mesh index buffer, min {gapMin.ToString("0.####", CultureInfo.InvariantCulture)} / " +
                    $"max {report.HandGapMax!.Value.ToString("0.####", CultureInfo.InvariantCulture)} engine units over " +
                    $"{report.FrameCount.ToString(CultureInfo.InvariantCulture)} frames. Per-frame closest vertex-to-surface distance only: no intersection test, so a " +
                    "value of zero would mean the closest vertex lies on the surface.");
            }
        }

        writer.WriteLine();
        writer.WriteLine("## Scale stills");
        writer.WriteLine();
        writer.WriteLine($"- `scale-assassin.png`: Assassin (LOD 0) at its idle frame 0 posed pose beside the Generals Ranger ({RangerModelName}),");
        writer.WriteLine("  one level camera (elevation 0, orbit +90 degrees, narrow field), common ground, no per-subject scaling; the");
        writer.WriteLine("  posed instance is applied through the capture's configure instance callback, and the drawn musket follows");
        writer.WriteLine("  the posed grip node.");
        writer.WriteLine($"- `scale-jaguarknight-lod2.png`: Jaguar Knight (LOD 2) at its idle frame 0 posed pose beside the Ranger, laid out the same way.");
        writer.WriteLine();
        writer.WriteLine("Automated checks establish target validity, texture binding, non-empty coverage, frame motion, and");
        writer.WriteLine("within-run repeat determinism. They do not establish visual correctness: a person must still review the frames.");
        writer.WriteLine($"Clips that failed any check produce no frames entry above (failed clips: {tally.FailedClips}).");
        writer.WriteLine($"Warm-up and repeat renders are kept under `{WarmUpDirectoryName}/` as run-local evidence and are excluded");
        writer.WriteLine($"from {HashesFileName}.");
    }

    /// <summary>
    /// Persistent capture pipeline for the attachment clips: one Scene3D and one RenderPipeline
    /// reused across captures. Each RenderPipeline construction allocates one shader-set id on the
    /// engine's byte-counted ShaderSetStore, and a full attachment run renders more captures than
    /// the byte id can count, so StandaloneModelCapture (a fresh pipeline per capture) stays on
    /// the short clips while every attachment capture goes through here. Everything else mirrors
    /// StandaloneModelCapture.CaptureCore: same fit, lighting, clear colour, camera, output pass,
    /// and PNG writer, with GameTime pinned to zero so reused passes stay deterministic.
    /// </summary>
    private sealed class PersistentCapturer : IDisposable
    {
        private readonly Game _game;
        private readonly Scene3D _scene;
        private readonly RenderPipeline _pipeline;
        private readonly RenderTarget _renderTarget;
        private int _viewportWidth = CaptureSize;
        private int _viewportHeight = CaptureSize;

        public PersistentCapturer(Game game)
        {
            _game = game;
            _scene = new Scene3D(
                game,
                new InputMessageBuffer(),
                () => new Viewport(0, 0, _viewportWidth, _viewportHeight, 0, 1),
                new ArcballCameraController(Vector3.Zero, 10f),
                WorldLighting.CreateDefault(),
                isDiagnosticScene: true);
            _pipeline = new RenderPipeline(game);
            _renderTarget = new RenderTarget(game.GraphicsDevice);
        }

        public void Capture(
            IReadOnlyList<(Model Model, Matrix4x4 WorldMatrix, Action<ModelInstance>? ConfigureInstance)> subjects,
            AssetLoadContext loadContext,
            string outputPath,
            in Size viewportSize,
            StandaloneCaptureOptions? options = null)
        {
            _viewportWidth = viewportSize.Width;
            _viewportHeight = viewportSize.Height;
            AxisAlignedBoundingBox enclosingBounds;
            if (options?.CameraFitBounds is { } fitBounds)
            {
                enclosingBounds = fitBounds;
            }
            else
            {
                var points = new List<Vector3>();
                foreach (var subject in subjects)
                {
                    AddTransformedCorners(points, StandaloneModelCapture.ComputeEnclosingBoundingBox(subject.Model), subject.WorldMatrix);
                }

                enclosingBounds = AxisAlignedBoundingBox.CreateFromPoints(points);
            }

            var (cameraTarget, cameraDistance) = StandaloneModelCapture.FitCamera(enclosingBounds);
            var cameraController = new ArcballCameraController(cameraTarget, cameraDistance);
            _renderTarget.EnsureSize(viewportSize);
            var instances = new List<ModelInstance>();
            try
            {
                foreach (var subject in subjects)
                {
                    var instance = subject.Model.CreateInstance(loadContext);
                    instances.Add(instance);
                    MuzzleFlashBones.HideForStandaloneRender(instance, _game.AssetStore.ObjectDefinitions);
                    subject.ConfigureInstance?.Invoke(instance);
                    instance.Update(TimeInterval.Zero);
                }
            }
            catch
            {
                foreach (var instance in instances)
                {
                    instance.Dispose();
                }

                throw;
            }

            void OnBuildingRenderList(object? sender, BuildingRenderListEventArgs e)
            {
                for (var i = 0; i < subjects.Count; i++)
                {
                    instances[i].SetWorldMatrix(subjects[i].WorldMatrix);
                    instances[i].BuildRenderList(
                        e.RenderList,
                        e.Camera,
                        true,
                        new MeshShaderResources.RenderItemConstantsPS
                        {
                            HouseColor = Vector3.One,
                            Opacity = 1.0f,
                            TintColor = Vector3.One,
                        });
                    StandaloneModelCapture.FlushMeshWorldConstants(_game, instances[i]);
                }
            }

            _pipeline.BuildingRenderList += OnBuildingRenderList;
            try
            {
                ((IEditorCameraController)cameraController).UpdateCamera(_scene.Camera, default, TimeInterval.Zero);
                if (options?.Camera is { } explicitCamera)
                {
                    var offset = new Vector3(
                        MathF.Cos(explicitCamera.ElevationRadians) * MathF.Cos(explicitCamera.OrbitRadians),
                        MathF.Cos(explicitCamera.ElevationRadians) * MathF.Sin(explicitCamera.OrbitRadians),
                        MathF.Sin(explicitCamera.ElevationRadians)) * explicitCamera.Distance;
                    _scene.Camera.SetLookAt(cameraTarget + offset, cameraTarget, Vector3.UnitZ);
                    _scene.Camera.FieldOfView = explicitCamera.FieldOfViewRadians;
                }
                else
                {
                    // A fresh capture camera defaults to 50 degrees; the reused one must too.
                    _scene.Camera.FieldOfView = 50f * MathF.PI / 180f;
                }

                _scene.Camera.NearPlaneDistance = MathF.Max((enclosingBounds.Max - enclosingBounds.Min).Length() / 100f, 0.05f);
                if (options?.Background is { } background)
                {
                    _pipeline.ClearColor = new RgbaFloat(background.R, background.G, background.B, background.A);
                }

                _pipeline.Execute(new RenderContext
                {
                    ContentManager = _game.ContentManager,
                    GameTime = TimeInterval.Zero,
                    GraphicsDevice = _game.GraphicsDevice,
                    RenderTarget = _renderTarget.Framebuffer,
                    Scene2D = null,
                    Scene3D = _scene,
                });

                FrameCapturer.CaptureToPng(_game.GraphicsDevice, _renderTarget.ColorTarget, outputPath);
                if (options?.GroundComparison == true)
                {
                    var ground = _scene.Camera.WorldToScreenPoint(Vector3.Zero);
                    using var image = SixLabors.ImageSharp.Image.Load<SixLabors.ImageSharp.PixelFormats.Rgba32>(outputPath);
                    var y = Math.Clamp((int)MathF.Round(ground.Y), 0, image.Height - 1);
                    for (var x = 0; x < image.Width; x++)
                    {
                        image[x, y] = new SixLabors.ImageSharp.PixelFormats.Rgba32(230, 230, 230, 255);
                    }

                    using var output = File.Create(outputPath);
                    image.Save(output, new SixLabors.ImageSharp.Formats.Png.PngEncoder());
                }
            }
            finally
            {
                _pipeline.BuildingRenderList -= OnBuildingRenderList;
                foreach (var instance in instances)
                {
                    instance.Dispose();
                }
            }
        }

        private static void AddTransformedCorners(List<Vector3> points, in AxisAlignedBoundingBox bounds, in Matrix4x4 matrix)
        {
            points.Add(Vector3.Transform(new Vector3(bounds.Min.X, bounds.Min.Y, bounds.Min.Z), matrix));
            points.Add(Vector3.Transform(new Vector3(bounds.Max.X, bounds.Min.Y, bounds.Min.Z), matrix));
            points.Add(Vector3.Transform(new Vector3(bounds.Min.X, bounds.Max.Y, bounds.Min.Z), matrix));
            points.Add(Vector3.Transform(new Vector3(bounds.Max.X, bounds.Max.Y, bounds.Min.Z), matrix));
            points.Add(Vector3.Transform(new Vector3(bounds.Min.X, bounds.Min.Y, bounds.Max.Z), matrix));
            points.Add(Vector3.Transform(new Vector3(bounds.Max.X, bounds.Min.Y, bounds.Max.Z), matrix));
            points.Add(Vector3.Transform(new Vector3(bounds.Min.X, bounds.Max.Y, bounds.Max.Z), matrix));
            points.Add(Vector3.Transform(new Vector3(bounds.Max.X, bounds.Max.Y, bounds.Max.Z), matrix));
        }

        public void Dispose()
        {
            _renderTarget.Dispose();
            _pipeline.Dispose();
            _scene.Dispose();
        }
    }

    private sealed record TargetValidation(
        int Channels,
        int BoneCount,
        int Targeted,
        int BoundClips,
        int Missing,
        int UntargetedBones,
        string? BindError);

    private sealed record PoseSample(
        AxisAlignedBoundingBox Bounds,
        Matrix4x4[] RelativeTransforms,
        AxisAlignedBoundingBox?[] InterestBounds);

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
        List<(string GifFileName, string Pattern)> Gifs,
        ClipModel ClipModel,
        ModelAnimation Animation,
        LoopClosure Closure,
        List<RiseOfLegendsBhaProofAttachment> Attachments,
        string AttachmentSummary,
        float? HandGapMin = null,
        float? HandGapMax = null,
        int HandGapVertexCount = 0);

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
        public int AttachmentsDrawn;
        public int AttachmentSlots;
        public int MissingTextures;
        public int EmptyFrames;
        public int StaticClips;
        public int DeterminismFailures;
        public int GifFailures;
        public int ScaleStills;
        public int ScaleStillFailures;
    }
}

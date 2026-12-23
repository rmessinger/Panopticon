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
using Panopticon.Content.Importing.Shogun2;
using Panopticon.Content.Loaders;
using Panopticon.Data.Map;
using Panopticon.Graphics;
using Panopticon.Graphics.Animation;
using Panopticon.Graphics.Shaders;
using Panopticon.IO;
using Panopticon.Logic.Object;
using Panopticon.Mathematics;
using Panopticon.Settings;
using Veldrid;

namespace Panopticon.Tools.TestHarness;

/// <summary>
/// WI-C12c animated stage of <see cref="Shogun2ProofScenario"/>: a seeded 16-soldier yari ashigaru squad plays the
/// CHARGE slot and a horse plays STAND_IDLE_1. Both clips reach the proof only through the animation tables, fragments,
/// slots, and the shared seeded pick. Scale is the caller's <c>unitsPerMeter</c>, as in the static captures.
/// </summary>
internal static class Shogun2AnimatedProofStage
{
    /// <summary>Seed of every variant, part, and clip pick in the stage.</summary>
    internal const int Seed = 1;

    private const string SquadUnitKey = "Inf_Spear_Yari_Ashigaru";
    private const string SquadRole = "soldier";
    private const string ChargeSlot = "CHARGE";
    private const string HorseUnitKey = "Cav_Spear_Yari_Cavalry";
    private const string HorseRole = "mount";
    private const string HorseSlot = "STAND_IDLE_1";
    private const string FactionKey = "takeda";
    private const double TintBakeBudgetMs = 1000.0;
    private const string OutputDirectoryName = "shogun2-animated-proof";
    private const string FramesDirectoryName = "frames";
    private const string SquadStillPrefix = "c12c-squad-charge";
    private const string HorseStillPrefix = "c12c-horse-idle";
    private const string SquadGifName = "c12c-squad-charge.gif";
    private const string HorseGifName = "c12c-horse-idle.gif";
    private const string FfmpegFilter = "split[a][b];[a]palettegen[p];[b][p]paletteuse";
    private const int FfmpegTimeoutMs = 300_000;
    internal const int SquadCaptureSize = 1280;
    private const int HorseCaptureSize = 512;
    private const string CloseupName = "c12c-squad-composition-closeup.png";
    private const string CloseupSideName = "c12c-squad-composition-closeup-side.png";
    private const string CloseupFrontName = "c12c-squad-composition-closeup-front.png";
    // Side: camera on -Y, so +X (the charge and the soldiers' facing) is screen right.
    private const float CloseupSideOrbitRadians = -MathF.PI / 2f;
    // Front: camera at +X looking back along -X, toward the soldiers' facing.
    private const float CloseupFrontOrbitRadians = 0f;
    private const float CloseupAxialElevationRadians = 0f;
    private const float WeaponMaxAngleDegrees = 20f;
    private const float WeaponMinForwardDot = 0.9f;
    private const int FrontRowFirstIndex = SquadSize - 2 * GridColumns;

    // Camera at +X, -Y: the soldiers face the camera; the Ranger sits on the far (+Y) side.
    private const float CameraOrbitRadians = -MathF.PI / 4f;
    private const float CameraElevationRadians = 0.3f;
    private const float CameraFieldOfViewRadians = 0.45f;
    // Fraction of the half-frame the fit may use: 0.95 leaves 2.5% per side; the closeup keeps at least 5%.
    private const float SquadNdcLimit = 0.95f;
    private const float CloseupNdcLimit = 0.90f;
    private const double MinRangerGapPixels = 8.0;
    private const double CloseupMinMarginFraction = 0.04;
    private const int RangerSearchMinMeters = -6;
    private const int RangerSearchMaxMeters = 14;
    private const int RangerSearchHalfWidthMeters = 8;
    internal const int SquadSize = 16;
    private const int GridColumns = 4;
    private const float SpacingMeters = 1.2f;
    private const float ChargeDistanceMeters = 6f;
    private const float SquadFrameStepSeconds = 0.05f;
    private const int SquadFrameCount = 13;
    private const float HorseFrameStepSeconds = 0.1f;
    private const int HorseFrameCount = 21;
    private const float ClipGapFactor = 0.3f;
    private const int SquadGifFramesPerSecond = 20;
    private const int HorseGifFramesPerSecond = 10;

    private const int ExitSetupError = 1;
    private const int ExitCheckFailed = 5;

    private static readonly float[] SquadStillSeconds = [0f, 0.3f, 0.6f];
    private static readonly float[] HorseStillSeconds = [0f, 0.5f, 1.0f];

    public static Outcome Run(
        Game game,
        Model ranger,
        float unitsPerMeter,
        AssetLoadContext loadContext,
        AssetImportContext importContext,
        ITestHarnessReporter reporter)
    {
        var outputDirectory = Path.Combine("artifacts", "proofs", OutputDirectoryName);
        var framesDirectory = Path.Combine(outputDirectory, FramesDirectoryName);
        Directory.CreateDirectory(framesDirectory);

        var tally = new Tally();
        var subject = "reading the animation and variant tables";
        try
        {
            reporter.Info($"Animated proof seed: {Seed}.");
            var variants = Shogun2UnitVariantResolver.Load(importContext.FileSystem);
            var animations = Shogun2AnimationResolver.Load(importContext.FileSystem);

            subject = $"resolving the soldier variant of '{SquadUnitKey}'";
            var squadSet = variants.Resolve(SquadUnitKey, faction: null);
            if (!squadSet.Soldier.Exists)
            {
                throw new FileNotFoundException(
                    $"Soldier variant '{squadSet.Soldier.Path}' of '{SquadUnitKey}' is not in the packs.",
                    squadSet.Soldier.Path);
            }

            subject = $"resolving {ChargeSlot} of '{SquadUnitKey}'";
            var charge = animations.Resolve(SquadUnitKey, ChargeSlot, Shogun2AnimationRole.Man);
            if (charge.Slot is null)
            {
                throw new InvalidDataException($"{ChargeSlot} of '{SquadUnitKey}' did not resolve: {charge.Reason}.");
            }

            subject = $"resolving {HorseSlot} of '{HorseUnitKey}'";
            var idle = animations.Resolve(HorseUnitKey, HorseSlot, Shogun2AnimationRole.Mount);
            if (idle.Slot is null)
            {
                throw new InvalidDataException($"{HorseSlot} of '{HorseUnitKey}' did not resolve: {idle.Reason}.");
            }

            subject = $"resolving the mount variant of '{HorseUnitKey}'";
            var mount = variants.ResolveMount(HorseUnitKey, Seed, 0)
                ?? throw new InvalidDataException($"'{HorseUnitKey}' has no mount model.");
            if (!mount.File.Exists)
            {
                throw new FileNotFoundException(
                    $"Mount variant '{mount.File.Path}' of '{HorseUnitKey}' is not in the packs.",
                    mount.File.Path);
            }

            reporter.Info(
                $"Charge: {SquadUnitKey} table {charge.Slot.TableName} (skeleton {charge.Slot.SkeletonType}), " +
                $"fragment {charge.Slot.WinningFragment}, slot {charge.Slot.Slot}, {charge.Slot.Variants.Count} variants.");
            reporter.Info(
                $"Idle: {HorseUnitKey} table {idle.Slot.TableName} (skeleton {idle.Slot.SkeletonType}), " +
                $"fragment {idle.Slot.WinningFragment}, slot {idle.Slot.Slot}, {idle.Slot.Variants.Count} variants.");

            subject = $"resolving faction colours of '{FactionKey}'";
            var tintDiagnostics = new Shogun2ImportDiagnostics();
            var squadFaction = Shogun2FactionColours.Resolve(importContext.FileSystem, FactionKey, squadSet.UniformName, SquadRole, tintDiagnostics);
            var horseUniformName = variants.Resolve(HorseUnitKey, faction: null).UniformName;
            var horseFaction = Shogun2FactionColours.Resolve(importContext.FileSystem, FactionKey, horseUniformName, HorseRole, tintDiagnostics);
            foreach (var warning in tintDiagnostics.Warnings)
            {
                reporter.Info($"Warning: {warning}");
            }

            reporter.Info(
                $"Faction colours {FactionKey}: soldier [{squadFaction?.Key ?? "none"}] (uniform '{squadSet.UniformName}'), " +
                $"horse [{horseFaction?.Key ?? "none"}] (uniform '{horseUniformName}').");

            subject = $"resolving the weapon of '{SquadUnitKey}'";
            var weaponDiagnostics = new Shogun2ImportDiagnostics();
            var weaponTable = Shogun2WeaponResolver.LoadUnitStatsLand(importContext.FileSystem);
            var weapon = Shogun2WeaponResolver.ResolveUnit(SquadUnitKey, weaponTable, importContext, weaponDiagnostics);
            LogWeapon(SquadUnitKey, weapon, weaponDiagnostics, reporter);

            subject = $"composing the squad from '{squadSet.Soldier.Path}'";
            // Untinted composition first, as the timing baseline; its cache is not used afterwards.
            var untintedCache = new Shogun2PartCache();
            var untinted = MeasureSquad(squadSet.Soldier.Path, importContext, untintedCache, charge.Slot, faction: null, weapon: weapon);
            LogSquadTiming("without tint", untinted, untintedCache, reporter);

            var cache = new Shogun2PartCache();
            var tinted = MeasureSquad(squadSet.Soldier.Path, importContext, cache, charge.Slot, squadFaction, weapon);
            LogSquadTiming($"with tint {FactionKey}", tinted, cache, reporter);
            var squad = tinted.Picks;
            LogWeaponAttachment(squad, weapon, reporter);
            LogTintBakes(cache.TintBakes, reporter);

            // The repeat uses a fresh cache so the comparison covers the whole composition path.
            var repeat = ComposeSquad(squadSet.Soldier.Path, importContext, new Shogun2PartCache(), charge.Slot, squadFaction, weapon);
            for (var i = 0; i < squad.Count; i++)
            {
                if (!string.Equals(squad[i].Composed.Signature, repeat[i].Composed.Signature, StringComparison.Ordinal)
                    || !string.Equals(squad[i].Variant.PackPath, repeat[i].Variant.PackPath, StringComparison.Ordinal))
                {
                    tally.DeterminismMismatches++;
                    reporter.Error($"Determinism: soldier {i:00} differs between two compositions with seed {Seed}.");
                }
            }

            subject = $"composing the horse from '{mount.File.Path}'";
            var horseTimer = Stopwatch.GetTimestamp();
            var horseComposed = Shogun2UnitVariantComposer.Compose(
                mount.File.Path, HorseUnitKey, HorseRole, 0, Seed, importContext, cache, horseFaction);
            var horseComposeMs = Stopwatch.GetElapsedTime(horseTimer).TotalMilliseconds;
            var horseVariant = Shogun2AnimationResolver.Pick(idle.Slot, Seed, HorseUnitKey, 0);

            var clips = new Dictionary<string, ModelAnimation>(StringComparer.Ordinal);
            var animationImporter = new Shogun2AnimationImporter();
            var rangerBounds = StandaloneModelCapture.ComputeGeometryBounds(game, ranger, out var rangerFoot);

            var spacing = SpacingMeters * unitsPerMeter;
            var gridCenterX = -(ChargeDistanceMeters / 2f) * unitsPerMeter;
            var squadActors = new List<Actor>(SquadSize);
            foreach (var pick in squad)
            {
                subject = $"materializing soldier {pick.Index:00}";
                var composed = pick.Composed;
                var model = ImportedModelMaterializer.MaterializeModel(composed.Model, loadContext);
                var missingTextures = CountMissingTextures(composed.Model, importContext);
                tally.MissingTextures += missingTextures;
                tally.RigidParts += composed.RigidPartCount;

                subject = $"importing clip '{pick.Variant.PackPath}'";
                var animation = LoadClip(pick.Variant.PackPath, animationImporter, importContext, clips);
                var missingTargets = CountMissingTargets(model, animation);
                tally.MissingTargets += missingTargets;

                var row = pick.Index / GridColumns;
                var column = pick.Index % GridColumns;
                var bounds = StandaloneModelCapture.ComputeGeometryBounds(game, model, out var footDepth);
                var world = Ground(
                    bounds,
                    footDepth,
                    unitsPerMeter,
                    gridCenterX + (row - 1.5f) * spacing,
                    (column - 1.5f) * spacing);
                squadActors.Add(new Actor(composed.Model, model, animation, pick.Variant.PackPath, world, bounds, footDepth));

                tally.SquadComposeMs.Add(pick.ComposeMs);
                reporter.Info(
                    $"Soldier {pick.Index:00}: unit {SquadUnitKey}; composition [{composed.Signature}]; " +
                    $"table {charge.Slot.TableName}; fragment {charge.Slot.WinningFragment}; slot {charge.Slot.Slot}; " +
                    $"variant {pick.Variant.PackPath}; compose {Ms(pick.ComposeMs)} ms; " +
                    $"missing textures {missingTextures}; missing targets {missingTargets}.");
            }

            var distinctCompositions = squad.Select(pick => pick.Composed.Signature).Distinct(StringComparer.Ordinal).Count();
            var distinctVariants = squad.Select(pick => pick.Variant.PackPath).Distinct(StringComparer.Ordinal).Count();
            reporter.Info(
                $"Squad: {SquadSize} soldiers, distinct compositions {distinctCompositions}, " +
                $"distinct charge variants {distinctVariants}.");
            reporter.Info(
                $"Composition time: total {Ms(tally.SquadComposeMs.Sum())} ms for {SquadSize} soldiers; " +
                $"part cache {cache.Hits} hits, {cache.Imports} imports, {cache.Count} distinct parts.");
            reporter.Info($"Rigid parts (diagnostic only): {tally.RigidParts}.");
            if (distinctCompositions < 2)
            {
                reporter.Error($"Squad has {distinctCompositions} distinct composition(s); at least 2 are required.");
            }

            subject = $"materializing the horse from '{mount.File.Path}'";
            var horseModel = ImportedModelMaterializer.MaterializeModel(horseComposed.Model, loadContext);
            var horseTextures = CountMissingTextures(horseComposed.Model, importContext);
            tally.MissingTextures += horseTextures;
            tally.RigidParts += horseComposed.RigidPartCount;

            subject = $"importing clip '{horseVariant.PackPath}'";
            var horseAnimation = LoadClip(horseVariant.PackPath, animationImporter, importContext, clips);
            var horseMissingTargets = CountMissingTargets(horseModel, horseAnimation);
            tally.MissingTargets += horseMissingTargets;

            var horseBounds = StandaloneModelCapture.ComputeGeometryBounds(game, horseModel, out var horseFoot);
            var horseScaled = AxisAlignedBoundingBox.Transform(horseBounds, Matrix4x4.CreateScale(unitsPerMeter));
            var rangerScaledWidth = rangerBounds.Max.X - rangerBounds.Min.X;
            var horseScaledWidth = horseScaled.Max.X - horseScaled.Min.X;
            var gap = MathF.Max(horseScaled.Max.Z - horseScaled.Min.Z, rangerBounds.Max.Z - rangerBounds.Min.Z) * ClipGapFactor;
            var horseWorld = Ground(horseBounds, horseFoot, unitsPerMeter, (horseScaledWidth + gap) / 2f, 0f);
            var horseRangerWorld = Ground(rangerBounds, rangerFoot, 1f, -(rangerScaledWidth + gap) / 2f, 0f);
            var horseActor = new Actor(horseComposed.Model, horseModel, horseAnimation, horseVariant.PackPath, horseWorld, horseBounds, horseFoot);
            reporter.Info(
                $"Horse: unit {HorseUnitKey}; composition [{horseComposed.Signature}]; " +
                $"table {idle.Slot.TableName} (skeleton {idle.Slot.SkeletonType}); fragment {idle.Slot.WinningFragment}; " +
                $"slot {idle.Slot.Slot}; variant {horseVariant.PackPath}; compose {Ms(horseComposeMs)} ms; " +
                $"missing textures {horseTextures}; missing targets {horseMissingTargets}.");
            reporter.Info($"Missing animation targets: {tally.MissingTargets}; missing textures: {tally.MissingTextures}.");
            reporter.Info($"Determinism: {tally.DeterminismMismatches} mismatches across two compositions.");

            ReportTint(
                squadFaction ?? horseFaction,
                horseComposed,
                squad.Skip(FrontRowFirstIndex).ToList(),
                reporter,
                tally);

            if (tally.MissingTargets > 0)
            {
                reporter.Error("Captures skipped: animation targets are missing, so the clips cannot bind.");
                return Finish(tally, distinctCompositions, ExitCheckFailed, gifFailed: false);
            }

            var frameSeconds = Enumerable.Range(0, SquadFrameCount).Select(i => i * SquadFrameStepSeconds).ToArray();
            var posed = PosedTable(squadActors, frameSeconds, loadContext);
            var placement = ChooseRangerPlacement(rangerBounds, rangerFoot, spacing, gridCenterX, unitsPerMeter, posed, reporter);
            if (placement is null || placement.MinGap <= MinRangerGapPixels)
            {
                reporter.Error($"Ranger placement failed: no candidate keeps a screen gap above {MinRangerGapPixels} px.");
                return Finish(tally, distinctCompositions, ExitCheckFailed, gifFailed: false);
            }

            var rangerWorldSquad = placement.World;
            var squadOptions = placement.Camera.Options;
            reporter.Info(
                $"Ranger placement: {placement.Name}; min screen gap {Px(placement.MinGap)} px over {SquadFrameCount} frame times " +
                $"(threshold {Px(MinRangerGapPixels)} px); t0.00 {Px(placement.MinGapByTime[0])} px, " +
                $"t0.30 {Px(placement.MinGapByTime[6])} px, t0.60 {Px(placement.MinGapByTime[12])} px.");

            var squadRangerSubject = (ranger, rangerWorldSquad, (Action<ModelInstance>?)null);
            foreach (var seconds in SquadStillSeconds)
            {
                var name = $"{SquadStillPrefix}-t{seconds.ToString("0.00", CultureInfo.InvariantCulture)}.png";
                var subjects = SquadSubjects(squadActors, squadRangerSubject, seconds);
                subject = $"capturing {name}";
                CaptureStill(game, subjects, loadContext, name, outputDirectory, squadOptions, reporter, tally, SquadCaptureSize);
                tally.Captures.Add(($"{OutputDirectoryName}/{name}", SquadStillCheck(seconds)));
            }

            // Closeup: soldiers 08-15 (rows 2 and 3, nearest the camera at +X) alone, with no Ranger.
            var frontActors = squadActors.Skip(FrontRowFirstIndex).ToList();
            var frontIndices = Enumerable.Range(FrontRowFirstIndex, SquadSize - FrontRowFirstIndex).ToList();
            var closeupFit = Union(frontIndices.Select(a => posed[0, a]));
            var closeupCamera = Frame(closeupFit, CloseupNdcLimit);
            var closeupRect = Union(frontIndices.Select(a => ScreenRectOf(posed[0, a], closeupCamera)));
            var closeupMargins = new[]
            {
                closeupRect.MinX / SquadCaptureSize,
                (SquadCaptureSize - closeupRect.MaxX) / SquadCaptureSize,
                closeupRect.MinY / SquadCaptureSize,
                (SquadCaptureSize - closeupRect.MaxY) / SquadCaptureSize,
            };
            reporter.Info(
                $"Closeup margins of soldiers {FrontRowFirstIndex:00}-{SquadSize - 1:00} at t0.00 (fraction of frame): " +
                $"left {Pct(closeupMargins[0])}, right {Pct(closeupMargins[1])}, top {Pct(closeupMargins[2])}, " +
                $"bottom {Pct(closeupMargins[3])}; minimum {Pct(closeupMargins.Min())} (required {Pct(CloseupMinMarginFraction)}).");
            if (closeupMargins.Min() < CloseupMinMarginFraction)
            {
                reporter.Error("Closeup margin below the required fraction of the frame.");
                tally.LayoutFailures++;
            }

            var closeupCompositions = string.Join(
                "; ",
                squad.Skip(FrontRowFirstIndex).Select(pick => $"soldier {pick.Index:00} [{pick.Composed.Signature}]"));
            reporter.Info($"Composition closeup at t0.00 (front two rows, soldiers {FrontRowFirstIndex:00}-{SquadSize - 1:00}): {closeupCompositions}.");
            subject = $"capturing {CloseupName}";
            CaptureStill(
                game,
                frontActors.Select(actor => ActorSubject(actor, 0f)).ToList(),
                loadContext,
                CloseupName,
                outputDirectory,
                closeupCamera.Options,
                reporter,
                tally,
                SquadCaptureSize);
            tally.Captures.Add(($"{OutputDirectoryName}/{CloseupName}", CloseupCheck));

            // Side and front closeups: the same soldiers at the same time and the same framing logic and margins.
            foreach (var view in new[]
            {
                (Name: CloseupSideName, Orbit: CloseupSideOrbitRadians, Label: "side"),
                (Name: CloseupFrontName, Orbit: CloseupFrontOrbitRadians, Label: "front"),
            })
            {
                var viewCamera = Frame(closeupFit, CloseupNdcLimit, view.Orbit, CloseupAxialElevationRadians);
                var viewRect = Union(frontIndices.Select(a => ScreenRectOf(posed[0, a], viewCamera)));
                var viewMargins = new[]
                {
                    viewRect.MinX / SquadCaptureSize,
                    (SquadCaptureSize - viewRect.MaxX) / SquadCaptureSize,
                    viewRect.MinY / SquadCaptureSize,
                    (SquadCaptureSize - viewRect.MaxY) / SquadCaptureSize,
                };
                reporter.Info(
                    $"Closeup {view.Label} (orbit {Degrees(view.Orbit)} deg, elevation {Degrees(CloseupAxialElevationRadians)} deg): " +
                    $"margins left {Pct(viewMargins[0])}, right {Pct(viewMargins[1])}, top {Pct(viewMargins[2])}, " +
                    $"bottom {Pct(viewMargins[3])}; minimum {Pct(viewMargins.Min())} (required {Pct(CloseupMinMarginFraction)}).");
                if (viewMargins.Min() < CloseupMinMarginFraction)
                {
                    reporter.Error($"Closeup {view.Label} margin below the required fraction of the frame.");
                    tally.LayoutFailures++;
                }

                subject = $"capturing {view.Name}";
                CaptureStill(
                    game,
                    frontActors.Select(actor => ActorSubject(actor, 0f)).ToList(),
                    loadContext,
                    view.Name,
                    outputDirectory,
                    viewCamera.Options,
                    reporter,
                    tally,
                    SquadCaptureSize);
                tally.Captures.Add(($"{OutputDirectoryName}/{view.Name}", CloseupViewCheck(view.Label)));
            }

            subject = "checking the drawn yari axes of the closeup soldiers";
            CheckWeaponAxes(frontActors, 0f, loadContext, reporter, tally);

            subject = "capturing the squad frames";
            RenderWarmUp(game, SquadSubjects(squadActors, squadRangerSubject, 0f), loadContext, "squad-frames", squadOptions, SquadCaptureSize);
            for (var i = 0; i < SquadFrameCount; i++)
            {
                var path = Path.Combine(framesDirectory, $"squad-charge-{i:00}.png");
                Render(game, SquadSubjects(squadActors, squadRangerSubject, i * SquadFrameStepSeconds), loadContext, path, squadOptions, SquadCaptureSize);
                tally.Absent += Record(path, reporter) ? 0 : 1;
            }

            var gifFailed = false;
            var squadGif = Path.Combine(outputDirectory, SquadGifName);
            gifFailed |= !RenderGif(framesDirectory, "squad-charge-*.png", SquadGifFramesPerSecond, squadGif, reporter);
            tally.Captures.Add(($"{OutputDirectoryName}/{SquadGifName}", SquadGifCheck));

            var horseRangerSubject = (ranger, horseRangerWorld, (Action<ModelInstance>?)null);
            var horseOptions = Options(AxisAlignedBoundingBox.CreateMerged(
                PosedUnion(new List<Actor> { horseActor }, loadContext, HorseFrameStepSeconds * (HorseFrameCount - 1)),
                AxisAlignedBoundingBox.Transform(rangerBounds, horseRangerWorld)));
            foreach (var seconds in HorseStillSeconds)
            {
                var name = $"{HorseStillPrefix}-t{seconds.ToString("0.00", CultureInfo.InvariantCulture)}.png";
                var subjects = SubjectsFor(horseActor, horseRangerSubject, seconds);
                subject = $"capturing {name}";
                CaptureStill(game, subjects, loadContext, name, outputDirectory, horseOptions, reporter, tally, HorseCaptureSize);
                tally.Captures.Add(($"{OutputDirectoryName}/{name}", HorseStillCheck(seconds)));
            }

            subject = "capturing the horse frames";
            RenderWarmUp(game, SubjectsFor(horseActor, horseRangerSubject, 0f), loadContext, "horse-frames", horseOptions, HorseCaptureSize);
            for (var i = 0; i < HorseFrameCount; i++)
            {
                var path = Path.Combine(framesDirectory, $"horse-idle-{i:00}.png");
                Render(game, SubjectsFor(horseActor, horseRangerSubject, i * HorseFrameStepSeconds), loadContext, path, horseOptions, HorseCaptureSize);
                tally.Absent += Record(path, reporter) ? 0 : 1;
            }

            var horseGif = Path.Combine(outputDirectory, HorseGifName);
            gifFailed |= !RenderGif(framesDirectory, "horse-idle-*.png", HorseGifFramesPerSecond, horseGif, reporter);
            tally.Captures.Add(($"{OutputDirectoryName}/{HorseGifName}", HorseGifCheck));

            return Finish(tally, distinctCompositions, null, gifFailed);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            reporter.Error($"Animated proof setup failed while {subject}: {exception.GetType().Name}: {exception.Message}");
            return new Outcome(ExitSetupError, tally.Captures);
        }
    }

    /// <summary>
    /// Camera-independent yari check at one time. The drawn weapon matrix is the instance's AbsoluteBoneTransforms
    /// after SetWorldMatrix(actor.World), the value the rigid draw consumes. The tip is the shaft end whose narrowest
    /// cross-section over its outer 5 percent of length is smaller. The charge direction is world +X, since the stage
    /// places rows along X with no rotation. Any soldier outside the limits fails the run.
    /// </summary>
    private static void CheckWeaponAxes(
        List<Actor> actors,
        float seconds,
        AssetLoadContext loadContext,
        ITestHarnessReporter reporter,
        Tally tally)
    {
        var angles = new List<double>();
        foreach (var actor in actors)
        {
            var weapon = actor.Imported.SubObjects.FirstOrDefault(s => s.FullName.StartsWith("weapon.", StringComparison.Ordinal));
            if (weapon is null)
            {
                reporter.Error($"Weapon axis: {actor.ClipPath} has no weapon sub-object.");
                tally.LayoutFailures++;
                continue;
            }

            using var instance = actor.Model.CreateInstance(loadContext);
            PlayToTime(instance, actor.Animation, seconds);
            instance.Update(TimeInterval.Zero);
            instance.SetWorldMatrix(actor.World);
            var drawn = instance.AbsoluteBoneTransforms[weapon.ParentBoneIndex];
            var vertices = ((ImportedMesh)weapon.RenderObject).Vertices.Select(v => v.Position).ToList();
            var (tip, butt) = SpearEnds(vertices, drawn);
            var axis = Vector3.Normalize(tip - butt);
            var angle = AngleDegrees(axis, Vector3.UnitX);
            angles.Add(angle);
            var forwardDot = Vector3.Dot(axis, Vector3.UnitX);
            if (angle >= WeaponMaxAngleDegrees || forwardDot <= WeaponMinForwardDot)
            {
                reporter.Error(
                    $"Weapon axis at t{seconds:0.00}: soldier angle {angle:F1} deg (limit {WeaponMaxAngleDegrees:F0}), " +
                    $"tip dot with charge {forwardDot:F3} (required above {WeaponMinForwardDot:F1}).");
                tally.LayoutFailures++;
            }
        }

        reporter.Info(
            $"Weapon axes at t{seconds:0.00}: {angles.Count} soldiers, angle to charge direction min {angles.Min():F1} deg, " +
            $"max {angles.Max():F1} deg (limit {WeaponMaxAngleDegrees:F0}); tip dot with charge above {WeaponMinForwardDot:F1}.");
    }

    private static (Vector3 Tip, Vector3 Butt) SpearEnds(IReadOnlyList<Vector3> vertices, Matrix4x4 bone)
    {
        var points = vertices.Select(v => Vector3.Transform(v, bone)).ToList();
        var centroid = points.Aggregate(Vector3.Zero, (a, p) => a + p) / points.Count;
        var first = points.OrderByDescending(p => (p - centroid).LengthSquared()).First();
        var second = points.OrderByDescending(p => (p - first).LengthSquared()).First();
        var axis = Vector3.Normalize(second - first);
        var t = points.Select(p => Vector3.Dot(p - centroid, axis)).ToList();
        var band = 0.05f * (t.Max() - t.Min());

        float Radius(int i)
        {
            var d = points[i] - centroid;
            return (d - axis * Vector3.Dot(d, axis)).Length();
        }

        var low = Enumerable.Range(0, points.Count).Where(i => t[i] <= t.Min() + band).ToList();
        var high = Enumerable.Range(0, points.Count).Where(i => t[i] >= t.Max() - band).ToList();
        var lowCentre = low.Aggregate(Vector3.Zero, (a, i) => a + points[i]) / low.Count;
        var highCentre = high.Aggregate(Vector3.Zero, (a, i) => a + points[i]) / high.Count;
        return high.Min(Radius) < low.Min(Radius) ? (highCentre, lowCentre) : (lowCentre, highCentre);
    }

    private static float AngleDegrees(Vector3 a, Vector3 b)
    {
        var cos = Math.Clamp(Vector3.Dot(Vector3.Normalize(a), Vector3.Normalize(b)), -1f, 1f);
        return MathF.Acos(cos) * 180f / MathF.PI;
    }

    private static string Degrees(float radians)
    {
        return (radians * 180f / MathF.PI).ToString("0", CultureInfo.InvariantCulture);
    }

    private static Outcome Finish(Tally tally, int distinctCompositions, int? forcedExit, bool gifFailed)
    {
        if (forcedExit is { } exit)
        {
            return new Outcome(exit, tally.Captures);
        }

        var failed = tally.MissingTargets > 0
            || tally.MissingTextures > 0
            || distinctCompositions < 2
            || tally.DeterminismMismatches > 0
            || tally.Absent > 0
            || tally.LayoutFailures > 0
            || tally.BindingFailures > 0
            || tally.TintFailures > 0
            || gifFailed;
        return new Outcome(failed ? ExitCheckFailed : 0, tally.Captures);
    }

    /// <summary>
    /// One squad composition with its wall time and managed memory. The heap delta is the live heap after a forced
    /// collection minus the live heap before it; the allocated figure is the total bytes allocated during the call.
    /// </summary>
    private static SquadMeasurement MeasureSquad(
        string variantPath,
        AssetImportContext importContext,
        Shogun2PartCache cache,
        ResolvedAnimationSlot charge,
        Shogun2FactionColours? faction,
        Shogun2WeaponAttachment? weapon)
    {
        var heapBefore = GC.GetTotalMemory(forceFullCollection: true);
        var allocatedBefore = GC.GetTotalAllocatedBytes();
        var started = Stopwatch.GetTimestamp();
        var picks = ComposeSquad(variantPath, importContext, cache, charge, faction, weapon);
        var wallMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        var allocated = GC.GetTotalAllocatedBytes() - allocatedBefore;
        var heapAfter = GC.GetTotalMemory(forceFullCollection: true);
        return new SquadMeasurement(picks, wallMs, heapAfter - heapBefore, allocated);
    }

    private static void LogSquadTiming(string label, SquadMeasurement measurement, Shogun2PartCache cache, ITestHarnessReporter reporter)
    {
        reporter.Info(
            $"Timing, squad composition {label}: wall {Ms(measurement.WallMs)} ms for {measurement.Picks.Count} soldiers; " +
            $"managed heap delta {Mib(measurement.HeapDeltaBytes)} MiB; allocated {Mib(measurement.AllocatedBytes)} MiB; " +
            $"part cache {cache.Hits} hits, {cache.Imports} imports.");
    }

    /// <summary>
    /// Per-phase totals, per-phase maxima, the largest atlas, and one line per bake. Requests are bake lookups that
    /// reached the bake cache; the part cache answers repeats before that, so requests equal distinct combinations.
    /// </summary>
    private static void LogTintBakes(Shogun2TintBakeCache bakes, ITestHarnessReporter reporter)
    {
        var largest = bakes.Largest;
        reporter.Info(
            $"Tint bakes: {bakes.Bakes} distinct (stem, faction, blend) combinations, {bakes.Hits} cache hits, " +
            $"{bakes.Bakes + bakes.Hits} bake requests.");
        reporter.Info(
            $"Tint bake phases, total: decode {Ms(bakes.TotalDecodeMs)} ms, bake {Ms(bakes.TotalBakeMs)} ms, " +
            $"encode {Ms(bakes.TotalEncodeMs)} ms, all {Ms(bakes.TotalMs)} ms.");
        reporter.Info(
            $"Tint bake phases, max single bake: decode {Ms(bakes.MaxDecodeMs)} ms, bake {Ms(bakes.MaxBakeMs)} ms, " +
            $"encode {Ms(bakes.MaxEncodeMs)} ms, all {Ms(bakes.MaxTotalMs)} ms.");
        if (largest is not null)
        {
            reporter.Info($"Tint bakes, largest atlas: {largest.Width}x{largest.Height} ({largest.BasePath}).");
        }

        foreach (var record in bakes.Records)
        {
            reporter.Info(
                $"Tint bake {record.Width}x{record.Height} {record.BasePath}: decode {Ms(record.DecodeMs)} ms, " +
                $"bake {Ms(record.BakeMs)} ms, encode {Ms(record.EncodeMs)} ms.");
        }

        if (bakes.MaxTotalMs > TintBakeBudgetMs)
        {
            reporter.Info(
                $"Warning: a single tint bake took {Ms(bakes.MaxTotalMs)} ms, above the {Ms(TintBakeBudgetMs)} ms budget for a 4096 atlas.");
        }
    }

    /// <summary>
    /// Logs the bound textures, colour mask, tint state, and blend of every part of the horse and of soldiers
    /// 08-15, then the summary. Sets an error for a texture stem without a BaseColor binding, and for a mask with a
    /// non-zero blend and faction colours that was not tinted.
    /// </summary>
    private static void ReportTint(
        Shogun2FactionColours? faction,
        Shogun2ComposedSoldier horse,
        List<SquadPick> front,
        ITestHarnessReporter reporter,
        Tally tally)
    {
        var tinted = 0;
        var maskBlendZero = 0;
        var parts = new List<(string Label, Shogun2ComposedSoldier Composed)> { ("horse", horse) };
        parts.AddRange(front.Select(pick => ($"soldier {pick.Index:00}", pick.Composed)));
        foreach (var (label, composed) in parts)
        {
            foreach (var subObject in composed.Model.SubObjects)
            {
                if (subObject.RenderObject is not ImportedMesh mesh)
                {
                    continue;
                }

                var slot = composed.Picks.FirstOrDefault(pick =>
                    subObject.FullName.StartsWith($"{pick.Slot}.{pick.ChoiceIndex}.", StringComparison.OrdinalIgnoreCase))?.Slot ?? "?";
                foreach (var material in mesh.Materials)
                {
                    var pbr = material.PbrMetallicRoughness;
                    var stem = TextProperty(material, Shogun2MaterialConverter.TextureStemPropertyName) ?? string.Empty;
                    var mask = BoolProperty(material, Shogun2MaterialConverter.ColourMaskPropertyName);
                    var applied = BoolProperty(material, Shogun2MaterialConverter.TintAppliedPropertyName);
                    var hasFaction = TextProperty(material, Shogun2MaterialConverter.TintFactionPropertyName) is not null;
                    var blend = Vector3Property(material, Shogun2MaterialConverter.TintBlendPropertyName);
                    var blendNonZero = blend is { } b && b != Vector3.Zero;
                    var blendText = blend is { } v ? $"({v.X:0.###}, {v.Y:0.###}, {v.Z:0.###})" : "n/a";

                    reporter.Info(
                        $"Part {label} {subObject.FullName}: slot {slot}; stem '{stem}'; " +
                        $"bound BaseColor {Bound(pbr?.BaseColorTexture)}, MetallicRoughness {Bound(pbr?.MetallicRoughnessTexture)}, " +
                        $"Normal {Bound(pbr?.NormalTexture)}, Occlusion {Bound(pbr?.OcclusionTexture)}; " +
                        $"colour mask {(mask ? "present" : "absent")}; tint {(applied ? "applied" : "not applied")}; blend {blendText}.");

                    if (stem.Length > 0 && pbr?.BaseColorTexture is null)
                    {
                        reporter.Error($"Part {label} {subObject.FullName}: texture stem '{stem}' has no BaseColor binding.");
                        tally.BindingFailures++;
                    }

                    if (applied)
                    {
                        tinted++;
                    }
                    else if (mask && hasFaction && !blendNonZero)
                    {
                        maskBlendZero++;
                    }

                    if (mask && hasFaction && blendNonZero && !applied)
                    {
                        reporter.Error($"Part {label} {subObject.FullName}: colour mask with blend {blendText} was not tinted.");
                        tally.TintFailures++;
                    }
                }
            }
        }

        reporter.Info($"Tint scope: horse and soldiers {FrontRowFirstIndex:00}-{SquadSize - 1:00}.");
        reporter.Info(
            $"Tint: faction {faction?.FactionKey ?? "none"}, {tinted} parts tinted, " +
            $"{maskBlendZero} parts with a mask not tinted (blend zero).");
        tally.TintedParts += tinted;
        tally.MaskBlendZeroParts += maskBlendZero;
    }

    private static string Bound(ImportedTextureBinding? binding)
    {
        return binding is null ? "no" : "yes";
    }

    private static string? TextProperty(ImportedMaterial material, string name)
    {
        return material.Properties.FirstOrDefault(p => p.Name == name && p.Kind == ImportedMaterialPropertyKind.TextureName)?.TextureName;
    }

    private static bool BoolProperty(ImportedMaterial material, string name)
    {
        var property = material.Properties.FirstOrDefault(p => p.Name == name && p.Kind == ImportedMaterialPropertyKind.Bool);
        return property is not null && property.BoolValue;
    }

    private static Vector3? Vector3Property(ImportedMaterial material, string name)
    {
        var property = material.Properties.FirstOrDefault(p => p.Name == name && p.Kind == ImportedMaterialPropertyKind.Vector3);
        return property?.Vector3Value;
    }

    private static string Mib(long bytes)
    {
        return (bytes / (1024.0 * 1024.0)).ToString("F1", CultureInfo.InvariantCulture);
    }

    /// <summary>One line for the unit: the matched theme, prop, LOD and vertex count, or why no weapon was imported.</summary>
    private static void LogWeapon(
        string unitKey,
        Shogun2WeaponAttachment? weapon,
        Shogun2ImportDiagnostics diagnostics,
        ITestHarnessReporter reporter)
    {
        if (weapon is null)
        {
            reporter.Info($"Weapon {unitKey}: none imported.");
        }
        else
        {
            reporter.Info(
                $"Weapon {unitKey}: equipment_theme '{weapon.EquipmentTheme}', prop '{weapon.Prop}' from '{weapon.MeshPath}' " +
                $"(texture '{weapon.TextureStem}'{(weapon.MeshPath == Shogun2WeaponResolver.Mesh2Path ? ", INFERRED pairing" : string.Empty)}), " +
                $"LOD {weapon.Lod}, {weapon.VertexCount} vertices, " +
                $"bone {Shogun2WeaponResolver.WeaponBoneIndex} '{Shogun2WeaponResolver.WeaponBoneName}'.");
        }

        foreach (var warning in diagnostics.Warnings)
        {
            reporter.Info($"Warning: {warning}");
        }
    }

    /// <summary>Counts the soldiers whose weapon bound to bone 1; a soldier without one is an error.</summary>
    private static void LogWeaponAttachment(List<SquadPick> squad, Shogun2WeaponAttachment? weapon, ITestHarnessReporter reporter)
    {
        if (weapon is null)
        {
            return;
        }

        var attached = squad.Count(p => p.Composed.WeaponAttached);
        reporter.Info($"Weapon attached: {attached} of {squad.Count} soldiers, bone {Shogun2WeaponResolver.WeaponBoneIndex}.");
        foreach (var warning in squad.Select(p => p.Composed.WeaponWarning).Where(w => w is not null).Distinct())
        {
            reporter.Info($"Warning: {warning}");
        }

        if (attached != squad.Count)
        {
            reporter.Error($"Weapon: {squad.Count - attached} soldiers without a weapon.");
        }
    }

    private static List<SquadPick> ComposeSquad(
        string variantPath,
        AssetImportContext importContext,
        Shogun2PartCache cache,
        ResolvedAnimationSlot charge,
        Shogun2FactionColours? faction,
        Shogun2WeaponAttachment? weapon)
    {
        var picks = new List<SquadPick>(SquadSize);
        for (var i = 0; i < SquadSize; i++)
        {
            var started = Stopwatch.GetTimestamp();
            var composed = Shogun2UnitVariantComposer.Compose(variantPath, SquadUnitKey, SquadRole, i, Seed, importContext, cache, faction, weapon);
            var composeMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            var variant = Shogun2AnimationResolver.Pick(charge, Seed, SquadUnitKey, i);
            picks.Add(new SquadPick(i, composed, composeMs, variant));
        }

        return picks;
    }

    private static Matrix4x4 Ground(in AxisAlignedBoundingBox bounds, float footDepth, float scale, float centerX, float centerY)
    {
        var footShift = (bounds.GetCenter().Y - footDepth) * scale;
        return StandaloneModelCapture.GroundTransform(bounds, scale, centerX) * Matrix4x4.CreateTranslation(0f, footShift + centerY, 0f);
    }

    /// <summary>
    /// Proof-only lighting for the SHOGUN 2 stage. Source: <c>weather\japan\land\autumn\day\dry\default_autumn_day_dry.environment</c>,
    /// LIGHTING keys. The ambient is the mean of the six <c>ambient_cube_*</c> faces times
    /// <c>ambient_light_fudge_factor</c> (0.909091). The game uses a six-face cube; one flat ambient approximates it
    /// (six-face cube ambient follow-up: OP #1263). The sun colour is <c>sun_colour</c> (1.0, 0.911216, 0.78481) times <see cref="ProofSunScale"/>.
    /// The file's <c>sun_colour_scale</c> (84121.6) is in physical units and is not applied. The sun direction is the
    /// default one. Shared render defaults are not changed.
    /// </summary>
    private static readonly Vector3[] AmbientCubeFaces =
    [
        new(0.413876f, 0.452583f, 0.531646f), // left
        new(0.377825f, 0.402483f, 0.455696f), // right
        new(0.728609f, 0.791894f, 0.892405f), // front
        new(0.437631f, 0.498648f, 0.601266f), // back
        new(0.875982f, 0.916705f, 0.974684f), // top
        new(0.332648f, 0.405594f, 0.225738f), // bottom
    ];

    private const float AmbientLightFudgeFactor = 0.909091f;
    private static readonly Vector3 SunColour = new(1.0f, 0.911216f, 0.78481f);

    /// <summary>
    /// Calibrated multiplier of <see cref="SunColour"/>. Not a game value: 1.0 was the smallest of 0.7, 1.0, and 1.4 that
    /// kept the red armour readable (0.7 read as near-black maroon) while clipping under 1 percent of body pixels.
    /// </summary>
    private const float ProofSunScale = 1.0f;

    private static readonly WorldLighting ProofLighting = CreateProofLighting();

    private static WorldLighting CreateProofLighting()
    {
        var sum = Vector3.Zero;
        foreach (var face in AmbientCubeFaces)
        {
            sum += face;
        }

        var light = new GlobalShaderResources.Light
        {
            Ambient = sum / AmbientCubeFaces.Length * AmbientLightFudgeFactor,
            Direction = Vector3.Normalize(new Vector3(-0.3f, 0.2f, -0.8f)),
            Color = SunColour * ProofSunScale,
        };
        var lights = new GlobalShaderResources.LightingConfiguration { Light0 = light };
        var settings = new LightSettings(lights, lights);
        return new WorldLighting(
            new Dictionary<TimeOfDay, LightSettings> { { TimeOfDay.Morning, settings } },
            TimeOfDay.Morning);
    }

    private static StandaloneCaptureOptions Options(AxisAlignedBoundingBox fit)
    {
        return new StandaloneCaptureOptions(
            Background: new Mathematics.ColorRgbaF(0.2f, 0.4f, 0.9f, 1f),
            Lighting: ProofLighting,
            CameraFitBounds: fit);
    }

    /// <summary>
    /// Explicit camera at the smallest distance whose view frustum keeps every corner of the fit inside
    /// <paramref name="ndcLimit"/> of the half-frame. Corners are tested at their own depth, so near corners are not
    /// under-counted. The returned pose is the one <see cref="StandaloneModelCapture"/> builds from the options.
    /// </summary>
    private static FramedCamera Frame(
        AxisAlignedBoundingBox fit,
        float ndcLimit,
        float orbitRadians = CameraOrbitRadians,
        float elevationRadians = CameraElevationRadians)
    {
        var center = fit.GetCenter();
        var offset = new Vector3(
            MathF.Cos(elevationRadians) * MathF.Cos(orbitRadians),
            MathF.Cos(elevationRadians) * MathF.Sin(orbitRadians),
            MathF.Sin(elevationRadians));
        var forward = -offset;
        var right = Vector3.Normalize(Vector3.Cross(forward, Vector3.UnitZ));
        var up = Vector3.Cross(right, forward);
        var tangent = MathF.Tan(CameraFieldOfViewRadians / 2f);
        var radius = Vector3.Distance(center, fit.Max);

        var distance = 0.5f * radius;
        foreach (var corner in Corners(fit))
        {
            var local = corner - center;
            var lateral = MathF.Max(MathF.Abs(Vector3.Dot(local, right)), MathF.Abs(Vector3.Dot(local, up)));
            distance = MathF.Max(distance, lateral / (tangent * ndcLimit) - Vector3.Dot(local, forward));
        }

        var options = new StandaloneCaptureOptions(
            Background: new Mathematics.ColorRgbaF(0.2f, 0.4f, 0.9f, 1f),
            Camera: new StandaloneCaptureCamera(orbitRadians, elevationRadians, distance, CameraFieldOfViewRadians),
            Lighting: ProofLighting,
            CameraFitBounds: fit);
        return new FramedCamera(options, center - forward * distance, forward, right, up, tangent);
    }

    private static Vector2 Project(Vector3 point, FramedCamera camera)
    {
        var local = point - camera.Position;
        var depth = Vector3.Dot(local, camera.Forward) * camera.Tangent;
        var x = Vector3.Dot(local, camera.Right) / depth;
        var y = Vector3.Dot(local, camera.Up) / depth;
        return new Vector2((x + 1f) * 0.5f * SquadCaptureSize, (1f - y) * 0.5f * SquadCaptureSize);
    }

    /// <summary>Pixel rectangle of a box's projected corners; it contains the projection of every point in the box.</summary>
    private static ScreenRect ScreenRectOf(AxisAlignedBoundingBox box, FramedCamera camera)
    {
        var rect = new ScreenRect(double.PositiveInfinity, double.PositiveInfinity, double.NegativeInfinity, double.NegativeInfinity);
        foreach (var corner in Corners(box))
        {
            var pixel = Project(corner, camera);
            rect = new ScreenRect(
                Math.Min(rect.MinX, pixel.X),
                Math.Min(rect.MinY, pixel.Y),
                Math.Max(rect.MaxX, pixel.X),
                Math.Max(rect.MaxY, pixel.Y));
        }

        return rect;
    }

    private static ScreenRect Union(IEnumerable<ScreenRect> rects)
    {
        var union = new ScreenRect(double.PositiveInfinity, double.PositiveInfinity, double.NegativeInfinity, double.NegativeInfinity);
        foreach (var rect in rects)
        {
            union = new ScreenRect(
                Math.Min(union.MinX, rect.MinX),
                Math.Min(union.MinY, rect.MinY),
                Math.Max(union.MaxX, rect.MaxX),
                Math.Max(union.MaxY, rect.MaxY));
        }

        return union;
    }

    private static AxisAlignedBoundingBox Union(IEnumerable<AxisAlignedBoundingBox> boxes)
    {
        AxisAlignedBoundingBox? union = null;
        foreach (var box in boxes)
        {
            union = union is { } current ? AxisAlignedBoundingBox.CreateMerged(current, box) : box;
        }

        return union ?? throw new InvalidOperationException("No boxes to union.");
    }

    /// <summary>Gap in pixels between two rectangles: positive when separated on an axis, negative when overlapping.</summary>
    private static double Gap(ScreenRect a, ScreenRect b)
    {
        return Math.Max(
            Math.Max(a.MinX - b.MaxX, b.MinX - a.MaxX),
            Math.Max(a.MinY - b.MaxY, b.MinY - a.MaxY));
    }

    private static AxisAlignedBoundingBox[,] PosedTable(List<Actor> actors, float[] seconds, AssetLoadContext loadContext)
    {
        var table = new AxisAlignedBoundingBox[seconds.Length, actors.Count];
        for (var t = 0; t < seconds.Length; t++)
        {
            for (var a = 0; a < actors.Count; a++)
            {
                table[t, a] = PosedBounds(actors[a], seconds[t], loadContext);
            }
        }

        return table;
    }

    /// <summary>
    /// Searches Ranger centres on a one-metre grid around the squad. A candidate qualifies when its minimum screen gap to
    /// every soldier's posed bounds, over all squad frame times, exceeds the threshold and it is in frame; the qualifying
    /// candidate with the tightest camera wins. Each candidate is framed with its own camera (the fit includes the Ranger),
    /// so the measured gap is the gap in the capture that will be written.
    /// </summary>
    private static RangerPlacement? ChooseRangerPlacement(
        AxisAlignedBoundingBox rangerBounds,
        float rangerFoot,
        float spacing,
        float gridCenterX,
        float unitsPerMeter,
        AxisAlignedBoundingBox[,] posed,
        ITestHarnessReporter reporter)
    {
        var soldiersFit = Union(posed.Cast<AxisAlignedBoundingBox>());
        var grounded = Ground(rangerBounds, rangerFoot, 1f, 0f, 0f);
        var groundedCenter = AxisAlignedBoundingBox.Transform(rangerBounds, grounded).GetCenter();
        RangerPlacement? best = null;
        var evaluated = 0;
        for (var dx = RangerSearchMinMeters; dx <= RangerSearchMaxMeters; dx++)
        {
            for (var dy = -RangerSearchHalfWidthMeters; dy <= RangerSearchHalfWidthMeters; dy++)
            {
                var centerX = gridCenterX + dx * unitsPerMeter;
                var centerY = dy * unitsPerMeter;
                var world = grounded * Matrix4x4.CreateTranslation(centerX - groundedCenter.X, centerY - groundedCenter.Y, 0f);
                var candidateName = $"offset {dx} m, {dy} m from the grid centre";
                evaluated++;
                var rangerBox = AxisAlignedBoundingBox.Transform(rangerBounds, world);
                var camera = Frame(AxisAlignedBoundingBox.CreateMerged(soldiersFit, rangerBox), SquadNdcLimit);
                var rangerRect = ScreenRectOf(rangerBox, camera);
                var gaps = new double[SquadFrameCount];
                for (var t = 0; t < SquadFrameCount; t++)
                {
                    var nearest = double.PositiveInfinity;
                    for (var a = 0; a < SquadSize; a++)
                    {
                        nearest = Math.Min(nearest, Gap(ScreenRectOf(posed[t, a], camera), rangerRect));
                    }

                    gaps[t] = nearest;
                }

                var minGap = gaps.Min();
                var inFrame = rangerRect.MinX >= 0 && rangerRect.MinY >= 0
                    && rangerRect.MaxX <= SquadCaptureSize && rangerRect.MaxY <= SquadCaptureSize;
                // Among placements clear of every soldier by the threshold, the tightest camera keeps soldiers largest.
                var clear = inFrame && minGap > MinRangerGapPixels;
                if (clear && (best is null || camera.Options.Camera!.Distance < best.Camera.Options.Camera!.Distance))
                {
                    best = new RangerPlacement(candidateName, world, camera, gaps, minGap, inFrame);
                }
            }
        }

        if (best is not null)
        {
            reporter.Info($"Ranger search: {evaluated} candidates evaluated; best is {best.Name}.");
        }

        return best;
    }

    private static string Px(double pixels)
    {
        return pixels.ToString("F1", CultureInfo.InvariantCulture);
    }

    private static string Pct(double fraction)
    {
        return (fraction * 100.0).ToString("F1", CultureInfo.InvariantCulture) + "%";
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

    private static AxisAlignedBoundingBox PosedUnion(List<Actor> actors, AssetLoadContext loadContext, float endSeconds)
    {
        AxisAlignedBoundingBox? union = null;
        foreach (var actor in actors)
        {
            var end = Math.Min(endSeconds, (float)actor.Animation.Duration.TotalSeconds);
            foreach (var seconds in new[] { 0f, end })
            {
                var bounds = PosedBounds(actor, seconds, loadContext);
                union = union is { } current ? AxisAlignedBoundingBox.CreateMerged(current, bounds) : bounds;
            }
        }

        return union ?? throw new InvalidOperationException("No actors to frame.");
    }

    private static List<(Model Model, Matrix4x4 WorldMatrix, Action<ModelInstance>? ConfigureInstance)> SquadSubjects(
        List<Actor> actors,
        (Model Model, Matrix4x4 WorldMatrix, Action<ModelInstance>? ConfigureInstance) ranger,
        float seconds)
    {
        var subjects = new List<(Model Model, Matrix4x4 WorldMatrix, Action<ModelInstance>? ConfigureInstance)>(actors.Count + 1);
        foreach (var actor in actors)
        {
            subjects.Add(ActorSubject(actor, seconds));
        }

        subjects.Add(ranger);
        return subjects;
    }

    private static List<(Model Model, Matrix4x4 WorldMatrix, Action<ModelInstance>? ConfigureInstance)> SubjectsFor(
        Actor actor,
        (Model Model, Matrix4x4 WorldMatrix, Action<ModelInstance>? ConfigureInstance) ranger,
        float seconds)
    {
        return [ActorSubject(actor, seconds), ranger];
    }

    private static (Model Model, Matrix4x4 WorldMatrix, Action<ModelInstance>? ConfigureInstance) ActorSubject(Actor actor, float seconds)
    {
        var animation = actor.Animation;
        return (actor.Model, actor.World, instance => PlayToTime(instance, animation, seconds));
    }

    private static bool CaptureStill(
        Game game,
        List<(Model Model, Matrix4x4 WorldMatrix, Action<ModelInstance>? ConfigureInstance)> subjects,
        AssetLoadContext loadContext,
        string fileName,
        string outputDirectory,
        StandaloneCaptureOptions options,
        ITestHarnessReporter reporter,
        Tally tally,
        int size)
    {
        // The first pipeline executions after device creation are unstable; a discarded warm-up absorbs them.
        Render(game, subjects, loadContext, Path.Combine(Path.GetTempPath(), "shogun2-animated-warmup-" + fileName), options, size);
        var path = Path.Combine(outputDirectory, fileName);
        var started = Stopwatch.GetTimestamp();
        Render(game, subjects, loadContext, path, options, size);
        reporter.Info($"Still {fileName}: {size}x{size} px, capture {Ms(Stopwatch.GetElapsedTime(started).TotalMilliseconds)} ms.");
        var written = Record(path, reporter);
        tally.Absent += written ? 0 : 1;
        return written;
    }

    private static void RenderWarmUp(
        Game game,
        List<(Model Model, Matrix4x4 WorldMatrix, Action<ModelInstance>? ConfigureInstance)> subjects,
        AssetLoadContext loadContext,
        string name,
        StandaloneCaptureOptions options,
        int size)
    {
        Render(game, subjects, loadContext, Path.Combine(Path.GetTempPath(), $"shogun2-animated-warmup-{name}.png"), options, size);
    }

    private static void Render(
        Game game,
        List<(Model Model, Matrix4x4 WorldMatrix, Action<ModelInstance>? ConfigureInstance)> subjects,
        AssetLoadContext loadContext,
        string path,
        StandaloneCaptureOptions options,
        int size)
    {
        StandaloneModelCapture.Capture(game, subjects, loadContext, path, new Size(size, size), options);
    }

    private static bool Record(string path, ITestHarnessReporter reporter)
    {
        if (!File.Exists(path) || new FileInfo(path).Length == 0)
        {
            reporter.Error($"Capture '{path}' was not written.");
            return false;
        }

        var hash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();
        reporter.Info($"PNG {path} sha256 {hash}");
        return true;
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

            reporter.Info($"GIF {gifPath} sha256 {Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(gifPath))).ToLowerInvariant()}");
            return true;
        }
        catch (Win32Exception exception)
        {
            reporter.Error($"ffmpeg is unavailable ({exception.Message}); '{gifPath}' was not written.");
            return false;
        }
    }

    private static ModelAnimation LoadClip(
        string packPath,
        Shogun2AnimationImporter importer,
        AssetImportContext importContext,
        Dictionary<string, ModelAnimation> clips)
    {
        if (clips.TryGetValue(packPath, out var cached))
        {
            return cached;
        }

        var imported = importer.ImportAnimation(packPath, importContext)
            ?? throw new FileNotFoundException($"Animation clip '{packPath}' is not in the packs.", packPath);
        var animation = ImportedAnimationMaterializer.Materialize(imported);
        clips.Add(packPath, animation);
        return animation;
    }

    private static int CountMissingTextures(ImportedModel imported, AssetImportContext importContext)
    {
        return Shogun2ProofScenario.EnumerateBindings(imported)
            .Count(binding => Shogun2ProofScenario.IsMissing(binding, importContext));
    }

    private static int CountMissingTargets(Model model, ModelAnimation animation)
    {
        var bones = new HashSet<string>(model.BoneHierarchy.Bones.Select(bone => bone.Name), StringComparer.Ordinal);
        var missingChannels = animation.Channels.Count(channel =>
            channel.Target.Kind == ModelAnimationTargetKind.BoneName && !bones.Contains(channel.Target.BoneName));
        if (missingChannels > 0)
        {
            return missingChannels;
        }

        try
        {
            animation.Bind(model);
            return 0;
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or InvalidDataException or KeyNotFoundException)
        {
            return 1;
        }
    }

    private static AxisAlignedBoundingBox PosedBounds(Actor actor, float seconds, AssetLoadContext loadContext)
    {
        var min = new Vector3(float.MaxValue);
        var max = new Vector3(float.MinValue);
        var bones = actor.Model.BoneHierarchy.Bones;

        using var instance = actor.Model.CreateInstance(loadContext);
        PlayToTime(instance, actor.Animation, seconds);
        instance.Update(TimeInterval.Zero);

        var relative = instance.RelativeBoneTransforms;
        for (var i = 0; i < actor.Model.SubObjects.Length && i < actor.Imported.SubObjects.Count; i++)
        {
            if (actor.Imported.SubObjects[i].RenderObject is not ImportedMesh mesh)
            {
                continue;
            }

            var boneIndex = actor.Model.SubObjects[i].Bone.Index;
            if (mesh.IsSkinned)
            {
                foreach (var vertex in mesh.Vertices)
                {
                    var deformed =
                        Vector3.Transform(vertex.Position, bones[vertex.BoneIndex0].InverseBindMatrix * relative[vertex.BoneIndex0]) * vertex.BoneWeight0
                        + Vector3.Transform(vertex.Position, bones[vertex.BoneIndex1].InverseBindMatrix * relative[vertex.BoneIndex1]) * vertex.BoneWeight1
                        + Vector3.Transform(vertex.Position, bones[vertex.BoneIndex2].InverseBindMatrix * relative[vertex.BoneIndex2]) * vertex.BoneWeight2
                        + Vector3.Transform(vertex.Position, bones[vertex.BoneIndex3].InverseBindMatrix * relative[vertex.BoneIndex3]) * vertex.BoneWeight3;
                    var position = Vector3.Transform(deformed, actor.World);
                    min = Vector3.Min(min, position);
                    max = Vector3.Max(max, position);
                }
            }
            else
            {
                var rigid = relative[boneIndex] * actor.World;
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

    private static string Ms(double milliseconds)
    {
        return milliseconds.ToString("F1", CultureInfo.InvariantCulture);
    }

    private static string SquadStillCheck(float seconds)
    {
        return seconds switch
        {
            0f => "the squad stands in its starting pose: more than one head, torso, and leg composition is visible, and the Ranger stands clear of every soldier",
            _ => $"the soldiers are mid-stride at {seconds:0.00} s and further forward than at 0.00 s, with skinning intact (no stretched or inverted limbs)",
        };
    }

    private const string CloseupCheck =
        "soldiers 08-15 alone (front two rows, no Ranger) at 1280 px: the eight are individual compositions listed in the log, " +
        "and about four visibly distinct looks were counted in review, differing in face and neck tone, chest panel pattern, " +
        "shoulders, sleeves and forearm wraps, and legs; adjacent soldiers may look alike; all eight share one helmet choice " +
        "(helmets:0), so the hats look alike";

    private static string CloseupViewCheck(string label)
    {
        return $"soldiers 08-15 alone from the {label} (no Ranger) at 1280 px, the same time and framing logic as the closeup: " +
            "each spear shaft runs along the soldier's facing with the blade forward, and the shafts are not clipped";
    }

    private static string HorseStillCheck(float seconds)
    {
        return $"the horse stands at {seconds:0.00} s with small idle motion and the picked texture, nothing stretched or inverted, and the Ranger stays beside it";
    }

    private const string SquadGifCheck =
        "the squad charge loop: soldiers advance about 6 m with visible stride and keep their picked compositions; no limb stretches or inverts";

    private const string HorseGifCheck =
        "the horse idle loop: small breathing and head motion over 2.0 s, the picked texture stays constant, the Ranger stays beside it";

    internal sealed record Outcome(int ExitCode, IReadOnlyList<(string FileName, string Check)> Captures);

    private sealed record Actor(
        ImportedModel Imported,
        Model Model,
        ModelAnimation Animation,
        string ClipPath,
        Matrix4x4 World,
        AxisAlignedBoundingBox Bounds,
        float FootDepth);

    private sealed record SquadPick(int Index, Shogun2ComposedSoldier Composed, double ComposeMs, AnimationVariant Variant);

    private sealed record SquadMeasurement(List<SquadPick> Picks, double WallMs, long HeapDeltaBytes, long AllocatedBytes);

    /// <summary>Capture options plus the pose they produce, so projections match the rendered frame.</summary>
    private sealed record FramedCamera(
        StandaloneCaptureOptions Options,
        Vector3 Position,
        Vector3 Forward,
        Vector3 Right,
        Vector3 Up,
        float Tangent);

    private readonly record struct ScreenRect(double MinX, double MinY, double MaxX, double MaxY);

    private sealed record RangerPlacement(
        string Name,
        Matrix4x4 World,
        FramedCamera Camera,
        double[] MinGapByTime,
        double MinGap,
        bool InFrame);

    private sealed class Tally
    {
        public int MissingTargets;
        public int MissingTextures;
        public int RigidParts;
        public int Absent;
        public int DeterminismMismatches;
        public int LayoutFailures;
        public int BindingFailures;
        public int TintFailures;
        public int TintedParts;
        public int MaskBlendZeroParts;
        public readonly List<double> SquadComposeMs = [];
        public readonly List<(string FileName, string Check)> Captures = [];
    }
}

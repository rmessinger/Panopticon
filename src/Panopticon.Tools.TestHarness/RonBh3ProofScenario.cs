using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.Ron;
using Panopticon.Content.Importing.W3d;
using Panopticon.Content.Loaders;
using Panopticon.Data;
using Panopticon.Graphics;
using Panopticon.IO;
using Panopticon.Mathematics;
using Veldrid;

namespace Panopticon.Tools.TestHarness;

/// <summary>
/// Headless C14b proof: mounts the operator-supplied Rise of Nations install through
/// DiskFileSystem (RON_PATH), resolves the installed XML units HOPLITE-DEFAULT-AGE0,
/// MEDIUMTANK-DEFAULT-AGE0, and HORSEARCHER-DEFAULT-AGE0 through RonUnitCatalog, imports each
/// through RonModelImporter.ImportUnit (the XML texture virtual path and the XML scale on the
/// root bind), materializes through ImportedModelMaterializer with textures resolved through
/// the same file system, and captures each textured bind pose plus one scale lineup beside a
/// native Generals Ranger. No per-subject scaling anywhere: the lineup compares raw source
/// magnitudes because no RoN unit-to-metre conversion is established (deep dive section 3).
/// No animation and no team colour. No RoN asset is copied or committed.
/// </summary>
public static class RonBh3ProofScenario
{
    private const int CaptureSize = 1024;

    private const int LineupSize = 1024;

    /// <summary>Review follow-up views render at double resolution for small-detail reads.</summary>
    private const int AngleCaptureSize = 1024;

    /// <summary>Pairwise Ranger comparisons render at double resolution for legibility.</summary>
    private const int PairCaptureSize = 1024;

    /// <summary>
    /// Level side-view comparisons render wide and tall enough for direct pixel-height reads.
    /// </summary>
    private const int SideComparisonWidth = 1600;

    private const int SideComparisonHeight = 800;

    /// <summary>
    /// Level side camera: narrow HORIZONTAL field of view at a long fit distance. Panopticon's
    /// Camera.FieldOfView is horizontal (vertical = horizontal / aspect); the long distance
    /// reduces perspective error but the projection stays perspective.
    /// </summary>
    private const float SideFieldOfViewRadians = 0.15f;

    private const float SideFitMargin = 1.15f;

    /// <summary>
    /// #1259 follow-up: level side-view comparisons. Each subject is presented at a fixed
    /// side-profile yaw (presentation only, never scale), grounded at the actual world Z = 0
    /// and placed at the same camera depth, and one camera (elevation 0, narrow field, long
    /// distance) is fitted once for the pair. The projection stays perspective; the long
    /// distance reduces perspective error but is not orthographic.
    /// </summary>
    public static readonly (string UnitKey, string FileName, float UnitYawDegrees)[] SideComparisonPlan =
    [
        ("HOPLITE-DEFAULT-AGE0", "side-hoplite-ranger", 90f),
        ("MEDIUMTANK-DEFAULT-AGE0", "side-mediumtank-ranger", 90f),
        ("HORSEARCHER-DEFAULT-AGE0", "side-horsearcher-ranger", 90f),
    ];

    private const string DefaultOutputDirectoryName = "ron-bh3-proof";

    public const string InstallEnvironmentVariable = "RON_PATH";

    /// <summary>
    /// Presentation-only yaw: the converted facing is itself proof evidence, so the captures
    /// turn a three-quarter view without altering converted data, scale, or relative sizes.
    /// </summary>
    public const float CaptureYawRadians = -MathF.PI / 3f;

    private const string RangerModelName = "AIRNGR_SKN";

    // Generals infantry is assumed to depict a 1.8 m human; its mesh-header span through
    // W3dLengths is the Shogun2/AoE3 proof calibration. It never scales a RoN subject.
    private const float RangerVisibleHeightUnits = 14.61f;
    private const float ReferenceHumanHeightMeters = 1.8f;

    internal const int ExitSetupError = 1;

    internal const int ExitCheckFailed = 5;

    public static readonly (string UnitKey, string FileName, string Check)[] CapturePlan =
    [
        ("HOPLITE-DEFAULT-AGE0",
            "hoplite",
            "Hoplite solo closeup (no Ranger; XML scale 1.15 under the importer's 0.103404 " +
            "calibration): recognizable textured biped standing upright in the bind pose with " +
            "closed joints and no detached or collapsed limbs; hoplite.tga mapped coherently with " +
            "identifiable features checkable against the atlas and UV-overlap evidence. Exercises " +
            "bone-local vertices with identity inverse bind (deep dive section 2.4, unknown 8), " +
            "the root bind orientation (pitch 0: source and engine are both Z-up, corrected from " +
            "the reference converter's -90 degrees), and the winding and quaternion constants " +
            "(unknowns 6 and 7)"),
        ("MEDIUMTANK-DEFAULT-AGE0",
            "mediumtank",
            "Medium tank solo closeup (no Ranger; XML scale 0.9 under the importer's 0.103404 " +
            "calibration): complete hull with treads and turret, upright, Euro_MTank.tga mapped " +
            "coherently; a skeleton-less unit whose 4 vertex-bearing bones must still place every " +
            "vertex"),
        ("HORSEARCHER-DEFAULT-AGE0",
            "horsearcher",
            "Horse archer solo closeup (no Ranger; XML scale 1.0 under the importer's 0.103404 " +
            "calibration): horse and rider with bow, upright, horsearcher.tga mapped coherently; " +
            "the largest proof model at 41 bones and 319 vertices"),
    ];

    /// <summary>
    /// Review follow-up plan: the first vision pass read the hoplite but could not separate the
    /// medium tank's barrel or the horse archer's legs, weapon, and texture. Each entry renders
    /// the unit alone at one fixed presentation yaw about Z at 1024 px. Yaw never changes
    /// geometry, XML scale, texture, or material; the camera fits the measured rendered bounds.
    /// </summary>
    public static readonly (string UnitKey, string FileName, float YawDegrees, string Check)[] AngleCapturePlan =
    [
        ("MEDIUMTANK-DEFAULT-AGE0", "mediumtank-yaw000", 0f,
            "Medium tank alone at fixed yaw 0 degrees: hull profile with the gun barrel readable " +
            "against the background; 1024 px, presentation-only rotation"),
        ("MEDIUMTANK-DEFAULT-AGE0", "mediumtank-yaw090", 90f,
            "Medium tank alone at fixed yaw 90 degrees: opposite hull quarter; barrel, turret, " +
            "and track run separated; 1024 px, presentation-only rotation"),
        ("MEDIUMTANK-DEFAULT-AGE0", "mediumtank-yaw180", 180f,
            "Medium tank alone at fixed yaw 180 degrees: hull from the reverse of yaw 0; rear " +
            "detail and texture continuity; 1024 px, presentation-only rotation"),
        ("MEDIUMTANK-DEFAULT-AGE0", "mediumtank-yaw270", 270f,
            "Medium tank alone at fixed yaw 270 degrees: fourth quarter; front glacis and barrel " +
            "root; 1024 px, presentation-only rotation"),
        ("HORSEARCHER-DEFAULT-AGE0", "horsearcher-yaw000", 0f,
            "Horse archer alone at fixed yaw 0 degrees: all four legs, rider, and weapon readable " +
            "against the background; 1024 px, presentation-only rotation"),
        ("HORSEARCHER-DEFAULT-AGE0", "horsearcher-yaw090", 90f,
            "Horse archer alone at fixed yaw 90 degrees: opposite quarter; leg separation and " +
            "texture mapping across the caparison; 1024 px, presentation-only rotation"),
        ("HORSEARCHER-DEFAULT-AGE0", "horsearcher-yaw180", 180f,
            "Horse archer alone at fixed yaw 180 degrees: reverse of yaw 0; rider back, tail, and " +
            "far-side legs; 1024 px, presentation-only rotation"),
        ("HORSEARCHER-DEFAULT-AGE0", "horsearcher-yaw270", 270f,
            "Horse archer alone at fixed yaw 270 degrees: fourth quarter; bow arm and near-side " +
            "legs; 1024 px, presentation-only rotation"),
    ];

    /// <summary>
    /// Alpha experiment variants, diagnostic-only and explicitly labeled as such (operator
    /// authorized a localized geometry+alpha experiment; not shipping behavior): baseline is
    /// the shipped provisional Opaque, the mask variant clones the import with Mask mode and a
    /// 1/1024 cutoff, a near-zero sampled-alpha mask: the discard test runs on FILTERED sampled
    /// alpha, so bilinear/trilinear interpolation near texels can dip below the threshold even
    /// where no source texel does. Source texels with alpha 64..127 are individually far above
    /// the 1/1024 threshold in isolation, which is not a blanket guarantee under filtering.
    /// The double-sided variant clones the import with DoubleSided Opaque. The importer,
    /// materializer policy, shared renderer, and shaders are untouched; the clone is a local
    /// capture seam on the imported data only.
    /// </summary>
    public const float ExperimentZeroOnlyAlphaCutoff = 1f / 1024f;

    private static readonly Mathematics.ColorRgbaF NeckBlueBackground = new(0.2f, 0.4f, 0.9f, 1f);
    private static readonly Mathematics.ColorRgbaF NeckWhiteBackground = new(0.95f, 0.95f, 0.95f, 1f);

    /// <summary>
    /// Blue-neck-gap evidence: neck/shoulder closeups of the hoplite and horse archer on two
    /// clearly contrasting backgrounds (no Ranger, no alpha policy change, no animation). If a
    /// gap's color follows the background it is open geometry; if it stays constant it is
    /// texture RGB. Cause attribution stays with the alpha investigation.
    /// </summary>
    public static readonly (string UnitKey, string FileName, string BackgroundLabel, Mathematics.ColorRgbaF Background)[] NeckCloseupPlan =
    [
        ("HOPLITE-DEFAULT-AGE0", "neck-hoplite-blue", "blue", NeckBlueBackground),
        ("HOPLITE-DEFAULT-AGE0", "neck-hoplite-white", "white", NeckWhiteBackground),
        ("HORSEARCHER-DEFAULT-AGE0", "neck-horsearcher-blue", "blue", NeckBlueBackground),
        ("HORSEARCHER-DEFAULT-AGE0", "neck-horsearcher-white", "white", NeckWhiteBackground),
    ];

    private const int NeckCloseupSize = 768;

    public static int Run(GameInstallation installation, TestHarnessConfig config, ITestHarnessReporter reporter)
    {
        var ronRoot = Environment.GetEnvironmentVariable(InstallEnvironmentVariable);
        if (string.IsNullOrEmpty(ronRoot))
        {
            reporter.Error($"Missing {InstallEnvironmentVariable} pointing at a Rise of Nations install (source models).");
            return ExitSetupError;
        }

        if (!Directory.Exists(ronRoot))
        {
            reporter.Error($"Rise of Nations install directory '{ronRoot}' does not exist.");
            return ExitSetupError;
        }

        // Unique versioned prefix per run: an existing capture or guide fails the run instead
        // of being overwritten.
        var prefix = $"ron-c14b-{DateTime.Now:yyyyMMddTHHmmss}";
        var outputDirectory = Path.Combine("artifacts", "proofs", DefaultOutputDirectoryName);
        Directory.CreateDirectory(outputDirectory);

        using var game = new Game(
            installation,
            config.Renderer,
            new Configuration { NoAudio = true },
            null);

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

        var ranger = game.AssetStore.Models.GetByName(RangerModelName);
        if (ranger is null)
        {
            reporter.Error($"Generals Ranger model '{RangerModelName}' not found in the asset store; the scale lineup needs it.");
            return ExitSetupError;
        }

        ReportRangerScale(reporter);

        var captures = new List<(string FileName, string Check)>();
        var textureEvidence = new List<(string FileName, string Check)>();
        var lineupSubjects = new List<(Model Model, string Label)>();
        var materialized = new Dictionary<string, Model>();
        var importedUnits = new Dictionary<string, ImportedModel>();
        var failures = 0;
        foreach (var (unitKey, fileName, check) in CapturePlan)
        {
            var (model, importedUnit) = CaptureUnit(game, ronFileSystem, catalog, loadContext, reporter, outputDirectory, prefix, unitKey, fileName, textureEvidence);
            if (model is null || importedUnit is null)
            {
                failures++;
                continue;
            }

            materialized[unitKey] = model;
            importedUnits[unitKey] = importedUnit;
            lineupSubjects.Add((model, unitKey));
            captures.Add(($"{prefix}-{fileName}.png", check));
        }

        var lineupPath = Path.Combine(outputDirectory, $"{prefix}-lineup.png");
        if (CaptureLineup(game, lineupSubjects, ranger, loadContext, reporter, lineupPath, LineupSize))
        {
            captures.Add(($"{prefix}-lineup.png",
                "one lineup of every captured RoN unit beside the Generals Ranger: every subject " +
                "at its importer-calibrated bind scale (no per-subject scaling) on the shared " +
                "projected ground line"));
        }
        else
        {
            failures++;
        }

        // #1259 Ranger comparison: pairwise common-ground frames. Each pair shares one camera
        // projection (fitted once to the union bounds) and renders both subjects at their own
        // importer-calibrated bind scales (0.103404 x XML; no per-subject scaling) on
        // the same projected ground line; recorded ratios are measured engine-unit heights,
        // never a conversion, and do not claim scale validation.
        var rangerMeasured = false;
        AxisAlignedBoundingBox rangerBounds = default;
        try
        {
            rangerBounds = StandaloneModelCapture.ComputeGeometryBounds(game, ranger, out _);
            rangerMeasured = true;
        }
        catch (Exception exception)
        {
            reporter.Error($"Ranger geometry bounds failed: {exception.GetType().Name}: {exception.Message}");
            failures++;
        }

        if (rangerMeasured)
        {
            var rangerHeight = rangerBounds.Max.Z - rangerBounds.Min.Z;
            reporter.Info(
                $"Ranger '{RangerModelName}' measured rendered height " +
                $"{rangerHeight.ToString("0.###", CultureInfo.InvariantCulture)} engine units at its native asset scale " +
                "(vertical extent of rendered geometry; W3dLengths maps the 14.61 legacy-unit mesh span to this " +
                "value, and the importer's RonToEngineScale 0.103404 calibration is matched to this landmark).");

            foreach (var (unitKey, fileName, _) in CapturePlan)
            {
                if (!materialized.TryGetValue(unitKey, out var unitModel))
                {
                    reporter.Info($"[{unitKey}] Ranger pair skipped: unit not captured this run.");
                    continue;
                }

                float unitHeight;
                try
                {
                    var unitBounds = StandaloneModelCapture.ComputeGeometryBounds(game, unitModel, out _);
                    unitHeight = unitBounds.Max.Z - unitBounds.Min.Z;
                }
                catch (Exception exception)
                {
                    reporter.Error($"Geometry bounds of '{unitKey}' failed: {exception.GetType().Name}: {exception.Message}");
                    failures++;
                    continue;
                }

                var ratio = unitHeight / rangerHeight;
                reporter.Info(
                    $"[{unitKey}] rendered height {unitHeight.ToString("0.###", CultureInfo.InvariantCulture)} / " +
                    $"Ranger {rangerHeight.ToString("0.###", CultureInfo.InvariantCulture)} = " +
                    $"{ratio.ToString("0.###", CultureInfo.InvariantCulture)} (vertical rendered extents in exact " +
                    $"engine units under the importer's RonToEngineScale " +
                    $"{RonModelImporter.RonToEngineScale.ToString("0.######", CultureInfo.InvariantCulture)} calibration " +
                    "x each unit's XML scale; provisional calibration matched to Generals stature, not a metre conversion).");

                var pairPath = Path.Combine(outputDirectory, $"{prefix}-pair-{fileName}-ranger.png");
                var pairCheck =
                    $"pairwise common-ground scale comparison, {unitKey} beside the Ranger under one shared " +
                    "camera projection, each at its importer-calibrated bind scale (no per-subject scaling) on the projected ground line; measured rendered heights " +
                    $"{unitHeight.ToString("0.###", CultureInfo.InvariantCulture)} / " +
                    $"{rangerHeight.ToString("0.###", CultureInfo.InvariantCulture)} = " +
                    $"{ratio.ToString("0.###", CultureInfo.InvariantCulture)} engine units (CPU-measured ratio under " +
                    "the importer's provisional 0.103404 calibration; no physical-metre claim; not a scale-validation claim)";
                if (CaptureLineup(game, [(unitModel, unitKey)], ranger, loadContext, reporter, pairPath, PairCaptureSize))
                {
                    captures.Add(($"{prefix}-pair-{fileName}-ranger.png", pairCheck));
                }
                else
                {
                    failures++;
                }
            }
        }

        // #1259 follow-up: level side-view comparisons. Level camera (elevation 0) puts the
        // actual ground plane on one pixel row, so feet and tracks sit on the drawn ground line
        // instead of behind an elevated-perspective crossing; the same-depth placement and one
        // shared fit make pixel heights directly comparable.
        foreach (var (unitKey, fileName, unitYawDegrees) in SideComparisonPlan)
        {
            if (!materialized.TryGetValue(unitKey, out var unitModel))
            {
                reporter.Info($"[{unitKey}] side comparison skipped: unit not captured this run.");
                continue;
            }

            var sidePath = Path.Combine(outputDirectory, $"{prefix}-{fileName}.png");
            if (CaptureSideComparison(game, unitModel, unitKey, ranger, loadContext, reporter, sidePath, unitYawDegrees, out var sideCheck))
            {
                captures.Add(($"{prefix}-{fileName}.png", sideCheck));
            }
            else
            {
                failures++;
            }
        }

        // Review follow-up: fixed-yaw single-subject views for the units the first vision pass
        // could not read, reusing the already-materialized models unchanged.
        foreach (var (unitKey, fileName, yawDegrees, check) in AngleCapturePlan)
        {
            if (!materialized.TryGetValue(unitKey, out var model))
            {
                reporter.Info($"[{unitKey}] angle view '{fileName}' skipped: unit not captured this run.");
                continue;
            }

            var outputPath = Path.Combine(outputDirectory, $"{prefix}-{fileName}.png");
            var world = Matrix4x4.CreateRotationZ(yawDegrees * MathF.PI / 180f);
            AxisAlignedBoundingBox renderedBounds;
            try
            {
                // Measured rendered bounds, like the main captures: the authored box unions
                // bone-local positions and underestimates the skinned extent, which clips.
                renderedBounds = StandaloneModelCapture.ComputeGeometryBounds(game, model, out _);
            }
            catch (Exception exception)
            {
                reporter.Error($"Geometry bounds of '{unitKey}' failed: {exception.GetType().Name}: {exception.Message}");
                failures++;
                continue;
            }

            var options = new StandaloneCaptureOptions(
                Background: new Mathematics.ColorRgbaF(0.2f, 0.4f, 0.9f, 1f),
                CameraFitBounds: AxisAlignedBoundingBox.Transform(renderedBounds, world));
            if (CaptureGuarded(
                    game,
                    model,
                    loadContext,
                    reporter,
                    outputPath,
                    new Size(AngleCaptureSize, AngleCaptureSize),
                    world,
                    options,
                    $"ron-bh3-proof-warmup-{prefix}-{fileName}.png"))
            {
                captures.Add(($"{prefix}-{fileName}.png", check));
            }
            else
            {
                failures++;
            }
        }

        // Blue-neck-gap evidence: neck/shoulder closeups on two contrasting backgrounds; the
        // background-follows test separates open geometry from constant texture RGB.
        foreach (var (unitKey, fileName, backgroundLabel, background) in NeckCloseupPlan)
        {
            if (!materialized.TryGetValue(unitKey, out var unitModel))
            {
                reporter.Info($"[{unitKey}] neck closeup '{fileName}' skipped: unit not captured this run.");
                continue;
            }

            var neckPath = Path.Combine(outputDirectory, $"{prefix}-{fileName}.png");
            if (CaptureNeckCloseup(game, unitModel, unitKey, loadContext, reporter, neckPath, background, backgroundLabel))
            {
                captures.Add(($"{prefix}-{fileName}.png",
                    $"neck/shoulder solo closeup (no Ranger) on the {backgroundLabel} background; compare with " +
                    $"the other {unitKey} closeup: if the neck gap color follows the background the area is open " +
                    "geometry, if it stays constant it is texture RGB; no alpha policy is changed here"));
            }
            else
            {
                failures++;
            }
        }

        // Alpha experiment (diagnostic-only, operator-authorized): identical framing per view
        // across three labeled variants - shipped Opaque baseline, near-zero sampled-alpha Mask
        // cutoff clone (1/1024; the discard test reads filtered sampled alpha, so source texels
        // with alpha 64..127 are individually above the threshold but interpolation near them
        // can still sample below it - no blanket guarantee), and DoubleSided Opaque clone.
        // Clones exist only inside this capture; the importer, materializer policy, shared
        // renderer, and shaders are untouched.
        foreach (var (unitKey, fileName, _) in CapturePlan)
        {
            if (!materialized.TryGetValue(unitKey, out var baselineModel)
                || !importedUnits.TryGetValue(unitKey, out var importedUnit))
            {
                reporter.Info($"[{unitKey}] alpha experiment skipped: unit not captured this run.");
                continue;
            }

            var variants = new List<(string Label, Model Model)> { ("baseline", baselineModel) };
            try
            {
                var maskImport = CloneWithAlphaExperiment(importedUnit, ImportedAlphaMode.Mask, ExperimentZeroOnlyAlphaCutoff, null);
                variants.Add(("mask", ImportedModelMaterializer.MaterializeModel(maskImport, loadContext)));
            }
            catch (Exception exception)
            {
                reporter.Error($"[{unitKey}] near-zero sampled-alpha mask experiment materialization failed (variant blocker): {exception.GetType().Name}: {exception.Message}");
                failures++;
            }

            try
            {
                var doubleSidedImport = CloneWithAlphaExperiment(importedUnit, null, null, true);
                variants.Add(("doublesided", ImportedModelMaterializer.MaterializeModel(doubleSidedImport, loadContext)));
            }
            catch (Exception exception)
            {
                reporter.Error($"[{unitKey}] double-sided experiment materialization failed (variant blocker): {exception.GetType().Name}: {exception.Message}");
                failures++;
            }

            var experimentWorld = Matrix4x4.CreateRotationZ(CaptureYawRadians);
            var views = new List<(string View, Size Size, Func<Model, StandaloneCaptureOptions?> Options)>
            {
                ($"solo-{fileName}", new Size(CaptureSize, CaptureSize), model => SoloViewOptions(game, model, experimentWorld)),
            };
            if (unitKey == "HOPLITE-DEFAULT-AGE0")
            {
                _ = ShieldEdgeViewOptions(game, baselineModel, out var anchorInfo, out var anchorKnown);
                reporter.Info($"[{unitKey}] shield-edge view anchor: {anchorInfo}{(anchorKnown ? string.Empty : " (unknown anchor, view not captured)")}");
                if (anchorKnown)
                {
                    views.Add(($"shieldedge-{fileName}", new Size(NeckCloseupSize, NeckCloseupSize), model => ShieldEdgeViewOptions(game, model, out _, out _)));
                }
                else
                {
                    failures++;
                }
            }

            if (unitKey is "HOPLITE-DEFAULT-AGE0" or "HORSEARCHER-DEFAULT-AGE0")
            {
                views.Add(($"neck-{fileName}-blue", new Size(NeckCloseupSize, NeckCloseupSize), model => { var options = NeckViewOptions(game, model, NeckBlueBackground, out _); return options; }));
                views.Add(($"neck-{fileName}-white", new Size(NeckCloseupSize, NeckCloseupSize), model => { var options = NeckViewOptions(game, model, NeckWhiteBackground, out _); return options; }));
            }

            foreach (var (variantLabel, variantModel) in variants)
            {
                foreach (var (view, size, makeOptions) in views)
                {
                    var outputPath = Path.Combine(outputDirectory, $"{prefix}-alphaexp-{variantLabel}-{view}.png");
                    if (CaptureAlphaExperimentView(game, variantModel, loadContext, reporter, outputPath, size, experimentWorld, makeOptions))
                    {
                        captures.Add(($"{prefix}-alphaexp-{variantLabel}-{view}.png",
                            $"alpha experiment, diagnostic-only and NOT shipping behavior: variant {variantLabel}, view {view}; " +
                            "framing identical across variants; baseline = shipped provisional Opaque, mask = cloned import " +
                            "with Mask cutoff " +
                            $"{ExperimentZeroOnlyAlphaCutoff.ToString("0.######", CultureInfo.InvariantCulture)} " +
                            "(a near-zero sampled-alpha mask: the discard test reads filtered sampled alpha; source texels " +
                            "with alpha 64..127 are individually above the threshold, but interpolation near them can " +
                            "sample below it, so no blanket guarantee under filtering), doublesided = cloned import with " +
                            "DoubleSided Opaque; no alpha policy is changed"));
                    }
                    else
                    {
                        failures++;
                    }
                }
            }
        }

        var guidePath = Path.Combine(outputDirectory, $"{prefix}-validation-guide.md");
        if (File.Exists(guidePath))
        {
            reporter.Error($"Refusing to overwrite existing guide '{guidePath}'.");
            failures++;
        }
        else
        {
            WriteValidationGuide(guidePath, prefix, captures, textureEvidence, lineupSubjects.Count);
            reporter.Info($"Validation guide: {Path.GetFullPath(guidePath)}");
        }

        reporter.Info($"Failed units or captures: {failures}.");
        return failures > 0 ? ExitCheckFailed : 0;
    }

    private static (Model? Model, ImportedModel? Imported) CaptureUnit(
        Game game,
        FileSystem ronFileSystem,
        RonUnitCatalog catalog,
        AssetLoadContext loadContext,
        ITestHarnessReporter reporter,
        string outputDirectory,
        string prefix,
        string unitKey,
        string fileName,
        List<(string FileName, string Check)> textureEvidence)
    {
        RonUnitResolveResult resolveResult;
        try
        {
            resolveResult = catalog.ResolveUnit(unitKey);
        }
        catch (InvalidDataException exception)
        {
            reporter.Error($"Unit '{unitKey}' is not in the Rise of Nations catalog: {exception.Message}");
            return (null, null);
        }

        foreach (var diagnostic in resolveResult.Diagnostics.Entries)
        {
            reporter.Info(
                $"[{unitKey}] resolve {diagnostic.Status} {diagnostic.Reason} {diagnostic.Path}" +
                (diagnostic.Slot is null ? string.Empty : $" slot {diagnostic.Slot}"));
        }

        var binding = resolveResult.Binding;
        if (binding is null || binding.ResolvedModelPath is null)
        {
            reporter.Error($"Unit '{unitKey}' has no usable model binding (asset_missing or malformed XML row).");
            return (null, null);
        }

        var diagnostics = new ExternalImportDiagnostics();
        var importer = new RonModelImporter(diagnostics);
        ImportedModel? imported;
        try
        {
            imported = importer.ImportUnit(binding, new AssetImportContext(ronFileSystem, language: null));
        }
        catch (Exception exception) when (exception is NotSupportedException or IOException or InvalidOperationException or ArgumentException)
        {
            reporter.Error($"Import of '{unitKey}' failed: {exception.Message}");
            return (null, null);
        }

        if (imported is null)
        {
            reporter.Error($"Rise of Nations import returned null for '{unitKey}' ('{binding.ResolvedModelPath}').");
            return (null, null);
        }

        foreach (var diagnostic in diagnostics.Entries)
        {
            reporter.Info($"[{unitKey}] import {diagnostic.Status} {diagnostic.Reason} {diagnostic.Path}");
        }

        var textureMissing = diagnostics.Entries.Any(entry => entry.Reason == RonModelImporter.TextureMissingReason);
        if (textureMissing || !HasBaseColorTexture(imported))
        {
            reporter.Error($"Unit '{unitKey}' imported untextured (texture_missing or no bound base color); the proof requires textured captures.");
            return (null, null);
        }

        var meshes = imported.SubObjects.Select(subObject => subObject.RenderObject).OfType<ImportedMesh>().ToList();
        var sourceBounds = meshes
            .Select(mesh => mesh.BoundingBox)
            .Aggregate((current, next) => AxisAlignedBoundingBox.CreateMerged(current, next));
        reporter.Info(
            $"[{unitKey}] imported: {meshes.Sum(mesh => mesh.Vertices.Count)} vertices, " +
            $"{meshes.Sum(mesh => mesh.Indices.Count) / 3} triangles, {imported.Skeleton.Bones.Count} bones; " +
            $"XML scale {binding.Scale.ToString(CultureInfo.InvariantCulture)} with the importer's " +
            $"RonToEngineScale {RonModelImporter.RonToEngineScale.ToString("0.######", CultureInfo.InvariantCulture)} " +
            "on the root bind scale and translation; BH3 texture coordinates converted (u, 1 - v) at import; " +
            $"source bounds {Describe(sourceBounds)} (raw BH3 units); " +
            $"texture '{binding.ResolvedTexturePath ?? binding.TexturePath}'.");

        if (!ExportTextureEvidence(ronFileSystem, imported, binding, unitKey, outputDirectory, prefix, fileName, reporter, textureEvidence))
        {
            return (null, null);
        }

        Model model;
        try
        {
            model = ImportedModelMaterializer.MaterializeModel(imported, loadContext);
        }
        catch (Exception exception)
        {
            reporter.Error($"Materialization of '{unitKey}' failed: {exception.GetType().Name}: {exception.Message}");
            return (null, null);
        }

        AxisAlignedBoundingBox renderedBounds;
        try
        {
            renderedBounds = StandaloneModelCapture.ComputeGeometryBounds(game, model, out _);
        }
        catch (Exception exception)
        {
            reporter.Error($"Geometry bounds of '{unitKey}' failed: {exception.GetType().Name}: {exception.Message}");
            return (null, null);
        }

        reporter.Info(
            $"[{unitKey}] rendered bind-pose bounds {Describe(renderedBounds)} (root bind: " +
            $"RonToEngineScale {RonModelImporter.RonToEngineScale.ToString("0.######", CultureInfo.InvariantCulture)} " +
            "calibration x XML scale on scale and translation).");

        // Fit on the measured rendered bounds: the imported authored box unions bone-local
        // positions from different frames and underestimates the skinned extent, which clips.
        var world = Matrix4x4.CreateRotationZ(CaptureYawRadians);
        var options = new StandaloneCaptureOptions(
            Background: new Mathematics.ColorRgbaF(0.2f, 0.4f, 0.9f, 1f),
            CameraFitBounds: AxisAlignedBoundingBox.Transform(renderedBounds, world));
        var outputPath = Path.Combine(outputDirectory, $"{prefix}-{fileName}.png");
        var captured = CaptureGuarded(
            game,
            model,
            loadContext,
            reporter,
            outputPath,
            new Size(CaptureSize, CaptureSize),
            world,
            options,
            $"ron-bh3-proof-warmup-{prefix}-{fileName}.png");
        return captured ? (model, imported) : (null, null);
    }

    private static bool CaptureLineup(
        Game game,
        List<(Model Model, string Label)> subjects,
        Model ranger,
        AssetLoadContext loadContext,
        ITestHarnessReporter reporter,
        string outputPath,
        int captureSize)
    {
        if (subjects.Count == 0)
        {
            reporter.Error("No RoN unit captured; the lineup has nothing to place.");
            return false;
        }

        var yaw = Matrix4x4.CreateRotationZ(CaptureYawRadians);
        var placed = new List<(Model Model, string Label, Matrix4x4 World, AxisAlignedBoundingBox TransformedBounds)>();
        var extent = 0f;
        foreach (var (model, label) in subjects.Append((ranger, RangerModelName)))
        {
            if (!TryMeasureRotatedBounds(game, model, yaw, reporter, label, out var rotated))
            {
                return false;
            }

            placed.Add((model, label, default, default));
            extent = MathF.Max(extent, MathF.Max(
                rotated.Max.X - rotated.Min.X,
                rotated.Max.Y - rotated.Min.Y));
        }

        var gap = extent * 0.3f;
        var cursor = 0f;
        var captureSubjects = new List<(Model Model, Matrix4x4 WorldMatrix, Action<ModelInstance>? ConfigureInstance)>();
        AxisAlignedBoundingBox? fitBounds = null;
        for (var i = 0; i < placed.Count; i++)
        {
            var (model, label, _, _) = placed[i];
            if (!TryGroundSubject(game, model, yaw, reporter, label, cursor + extent / 2f, out var world, out var transformed))
            {
                return false;
            }

            placed[i] = (model, label, world, transformed);
            fitBounds = fitBounds is null ? transformed : AxisAlignedBoundingBox.CreateMerged(fitBounds.Value, transformed);
            captureSubjects.Add((model, world, null));
            cursor += transformed.Max.X - transformed.Min.X + gap;
        }

        reporter.Info(
            $"Common-ground frame: every subject at its own calibrated bind scale (no per-subject scaling), gap {gap.ToString("0.0#", CultureInfo.InvariantCulture)}, " +
            $"order {string.Join(", ", placed.Select(entry => entry.Label))}.");

        var options = new StandaloneCaptureOptions(
            Background: new Mathematics.ColorRgbaF(0.2f, 0.4f, 0.9f, 1f),
            CameraFitBounds: fitBounds!.Value,
            GroundComparison: true);

        // Same warm-up discipline as the unit captures: the multi-subject frame reuses each
        // subject's pipeline, so one discarded frame absorbs any remaining first-execution state.
        try
        {
            StandaloneModelCapture.Capture(
                game,
                captureSubjects,
                loadContext,
                Path.Combine(Path.GetTempPath(), $"ron-bh3-proof-warmup-{Path.GetFileName(outputPath)}"),
                new Size(captureSize, captureSize),
                options: options);
            StandaloneModelCapture.Capture(
                game,
                captureSubjects,
                loadContext,
                outputPath,
                new Size(captureSize, captureSize),
                options: options);
        }
        catch (Exception exception)
        {
            reporter.Error($"Lineup capture failed: {exception.GetType().Name}: {exception.Message}");
            return false;
        }

        var written = File.Exists(outputPath) && new FileInfo(outputPath).Length > 0;
        if (!written)
        {
            reporter.Error($"Lineup capture '{outputPath}' was not written.");
            return false;
        }

        reporter.Info($"Captured {outputPath}");
        return true;
    }

    /// <summary>
    /// Computes one subject's yaw-rotated geometry bounds from rendered vertices, not authored
    /// culling bounds, so grounding and camera fit follow what actually renders.
    /// </summary>
    private static bool TryMeasureRotatedBounds(
        Game game,
        Model model,
        Matrix4x4 yaw,
        ITestHarnessReporter reporter,
        string label,
        out AxisAlignedBoundingBox rotated)
    {
        AxisAlignedBoundingBox bounds;
        try
        {
            bounds = StandaloneModelCapture.ComputeGeometryBounds(game, model, out _);
        }
        catch (Exception exception)
        {
            reporter.Error($"Geometry bounds of '{label}' failed: {exception.GetType().Name}: {exception.Message}");
            rotated = default;
            return false;
        }

        rotated = AxisAlignedBoundingBox.Transform(bounds, yaw);
        return true;
    }

    /// <summary>
    /// Places one subject at its bind-carried scale (GroundTransform scale 1; the 0.103404 x XML
    /// calibration lives on the root bind): rotate in place by the presentation yaw, then ground
    /// rotated geometry bounds at world Z = 0 with the bounds center at centerX. No per-subject
    /// scaling is applied anywhere.
    /// </summary>
    private static bool TryGroundSubject(
        Game game,
        Model model,
        Matrix4x4 yaw,
        ITestHarnessReporter reporter,
        string label,
        float centerX,
        out Matrix4x4 world,
        out AxisAlignedBoundingBox transformed)
    {
        world = default;
        transformed = default;
        AxisAlignedBoundingBox bounds;
        try
        {
            bounds = StandaloneModelCapture.ComputeGeometryBounds(game, model, out _);
        }
        catch (Exception exception)
        {
            reporter.Error($"Geometry bounds of '{label}' failed: {exception.GetType().Name}: {exception.Message}");
            return false;
        }

        var rotated = AxisAlignedBoundingBox.Transform(bounds, yaw);
        world = yaw * StandaloneModelCapture.GroundTransform(rotated, 1f, centerX);
        transformed = AxisAlignedBoundingBox.Transform(bounds, world);
        return true;
    }

    /// <summary>
    /// Captures one level side-view comparison: both subjects at their own importer-calibrated
    /// bind scales (no per-subject scaling), presented at fixed side-profile yaws, grounded at
    /// the actual world Z = 0, centered on the same camera depth (Y = 0), and framed by exactly
    /// one camera with elevation 0, a narrow horizontal field of view, and a long fit distance.
    /// Perspective is retained and reported; it is not orthographic.
    /// </summary>
    private static bool CaptureSideComparison(
        Game game,
        Model unitModel,
        string unitKey,
        Model ranger,
        AssetLoadContext loadContext,
        ITestHarnessReporter reporter,
        string outputPath,
        float unitYawDegrees,
        out string check)
    {
        check = string.Empty;
        if (File.Exists(outputPath))
        {
            reporter.Error($"Refusing to overwrite existing capture '{outputPath}'.");
            return false;
        }

        const float rangerYawDegrees = 0f;
        AxisAlignedBoundingBox unitBounds;
        AxisAlignedBoundingBox rangerGeometryBounds;
        try
        {
            unitBounds = StandaloneModelCapture.ComputeGeometryBounds(game, unitModel, out _);
            rangerGeometryBounds = StandaloneModelCapture.ComputeGeometryBounds(game, ranger, out _);
        }
        catch (Exception exception)
        {
            reporter.Error($"Geometry bounds for the side comparison of '{unitKey}' failed: {exception.GetType().Name}: {exception.Message}");
            return false;
        }

        var unitYaw = Matrix4x4.CreateRotationZ(unitYawDegrees * MathF.PI / 180f);
        var rangerYaw = Matrix4x4.CreateRotationZ(rangerYawDegrees * MathF.PI / 180f);
        var rotatedUnit = AxisAlignedBoundingBox.Transform(unitBounds, unitYaw);
        var rotatedRanger = AxisAlignedBoundingBox.Transform(rangerGeometryBounds, rangerYaw);
        var gap = 0.25f * MathF.Max(
            rotatedUnit.Max.Z - rotatedUnit.Min.Z,
            rotatedRanger.Max.Z - rotatedRanger.Min.Z);
        var unitWorld = unitYaw * StandaloneModelCapture.GroundTransform(rotatedUnit, 1f, -(rotatedUnit.Max.X - rotatedUnit.Min.X + gap) / 2f);
        var rangerWorld = rangerYaw * StandaloneModelCapture.GroundTransform(rotatedRanger, 1f, (rotatedRanger.Max.X - rotatedRanger.Min.X + gap) / 2f);
        var unitPlaced = AxisAlignedBoundingBox.Transform(unitBounds, unitWorld);
        var rangerPlaced = AxisAlignedBoundingBox.Transform(rangerGeometryBounds, rangerWorld);
        var union = AxisAlignedBoundingBox.CreateMerged(unitPlaced, rangerPlaced);

        // One fit for the pair: distance from both the horizontal extent (direct, the field is
        // horizontal) and the vertical extent (scaled by the aspect, vertical = horizontal /
        // aspect), so the narrow field frames both subjects with margin.
        var halfHeight = (union.Max.Z - union.Min.Z) / 2f;
        var halfWidth = (union.Max.X - union.Min.X) / 2f;
        var aspect = SideComparisonWidth / (float)SideComparisonHeight;
        var tanHalfFieldOfView = MathF.Tan(SideFieldOfViewRadians / 2f);
        var distance = SideFitMargin * MathF.Max(
            halfWidth / tanHalfFieldOfView,
            halfHeight * aspect / tanHalfFieldOfView);
        var camera = new StandaloneCaptureCamera(
            OrbitRadians: MathF.PI / 2f,
            ElevationRadians: 0f,
            Distance: distance,
            FieldOfViewRadians: SideFieldOfViewRadians);

        reporter.Info(
            $"[{unitKey}] side comparison camera: orbit +90 degrees (camera on +Y looking -Y), " +
            $"elevation 0 (level), distance {distance.ToString("0.###", CultureInfo.InvariantCulture)} engine units, " +
            $"horizontal FOV {SideFieldOfViewRadians.ToString("0.###", CultureInfo.InvariantCulture)} rad " +
            $"({(SideFieldOfViewRadians * 180f / MathF.PI).ToString("0.#", CultureInfo.InvariantCulture)} degrees; " +
            $"Panopticon Camera.FieldOfView is horizontal, vertical = horizontal / aspect {aspect.ToString("0.#", CultureInfo.InvariantCulture)}), " +
            $"viewport {SideComparisonWidth}x{SideComparisonHeight}, perspective (not orthographic); " +
            $"unit yaw {unitYawDegrees.ToString("0", CultureInfo.InvariantCulture)} degrees, Ranger yaw 0 degrees; " +
            $"unit slot center X {(unitWorld.Translation.X).ToString("0.###", CultureInfo.InvariantCulture)}, " +
            $"Ranger slot center X {(rangerWorld.Translation.X).ToString("0.###", CultureInfo.InvariantCulture)}, " +
            $"both grounded at world Z = 0 and centered on camera depth Y = 0; " +
            $"union bounds {Describe(union)}.");

        var unitHeight = unitBounds.Max.Z - unitBounds.Min.Z;
        var rangerHeight = rangerGeometryBounds.Max.Z - rangerGeometryBounds.Min.Z;
        var ratio = unitHeight / rangerHeight;
        check =
            "level side-view common-ground comparison under one shared camera (elevation 0, orbit +90 " +
            "degrees, narrow 0.15 rad horizontal FOV, long fit distance in the log; perspective, not " +
            "orthographic): " +
            $"{unitKey} beside the Ranger, each at its importer-calibrated bind scale (no per-subject " +
            "scaling) on the actual world ground Z = 0 at the same " +
            $"camera depth, unit at side-profile yaw {unitYawDegrees.ToString("0", CultureInfo.InvariantCulture)} degrees, " +
            "Ranger at yaw 0; pixel heights are directly comparable; measured heights " +
            $"{unitHeight.ToString("0.###", CultureInfo.InvariantCulture)} / " +
            $"{rangerHeight.ToString("0.###", CultureInfo.InvariantCulture)} = " +
            $"{ratio.ToString("0.###", CultureInfo.InvariantCulture)} engine units (CPU-measured ratio under the " +
            "importer's provisional calibration; the image shows, not verifies, the ratio; no physical-metre claim)";

        try
        {
            StandaloneModelCapture.Capture(
                game,
                new List<(Model, Matrix4x4, Action<ModelInstance>?)>
                {
                    (unitModel, unitWorld, null),
                    (ranger, rangerWorld, null),
                },
                loadContext,
                outputPath,
                new Size(SideComparisonWidth, SideComparisonHeight),
                options: new StandaloneCaptureOptions(
                    Background: new Mathematics.ColorRgbaF(0.2f, 0.4f, 0.9f, 1f),
                    Camera: camera,
                    CameraFitBounds: union,
                    GroundComparison: true));
        }
        catch (Exception exception)
        {
            reporter.Error($"Side comparison capture '{outputPath}' failed: {exception.GetType().Name}: {exception.Message}");
            return false;
        }

        var written = File.Exists(outputPath) && new FileInfo(outputPath).Length > 0;
        if (!written)
        {
            reporter.Error($"Side comparison capture '{outputPath}' was not written.");
            return false;
        }

        reporter.Info($"Captured {outputPath}");
        return true;
    }

    private static bool CaptureGuarded(
        Game game,
        Model model,
        AssetLoadContext loadContext,
        ITestHarnessReporter reporter,
        string outputPath,
        Size size,
        Matrix4x4 world,
        StandaloneCaptureOptions options,
        string warmupFileName)
    {
        if (File.Exists(outputPath))
        {
            reporter.Error($"Refusing to overwrite existing capture '{outputPath}'.");
            return false;
        }

        try
        {
            StandaloneModelCapture.Capture(
                game,
                model,
                loadContext,
                Path.Combine(Path.GetTempPath(), warmupFileName),
                size,
                worldMatrix: world,
                options: options);
            StandaloneModelCapture.Capture(
                game,
                model,
                loadContext,
                outputPath,
                size,
                worldMatrix: world,
                options: options);
        }
        catch (Exception exception)
        {
            reporter.Error($"Capture '{outputPath}' failed: {exception.GetType().Name}: {exception.Message}");
            return false;
        }

        var written = File.Exists(outputPath) && new FileInfo(outputPath).Length > 0;
        if (!written)
        {
            reporter.Error($"Capture '{outputPath}' was not written.");
            return false;
        }

        reporter.Info($"Captured {outputPath}");
        return true;
    }

    private static bool HasBaseColorTexture(ImportedModel model)
    {
        return model.SubObjects.Any(subObject => subObject.RenderObject is ImportedMesh mesh
            && mesh.Materials.Any(material => material.PbrMetallicRoughness?.BaseColorTexture is not null));
    }

    /// <summary>
    /// Operator-requested texture-placement evidence for the resolved XML texture: the decoded
    /// source atlas (same TgaFile decode route as the renderer, orientation recorded), the
    /// imported-UV triangle overlay (what the renderer samples after the (u, 1 - v) conversion),
    /// the raw stored BH3 UV overlay, and color-keyed landmark markers whose triangle indices,
    /// UVs, and atlas pixels are logged and written into the guide. Read-only on the install;
    /// nothing is written back to game files.
    /// </summary>
    private static bool ExportTextureEvidence(
        FileSystem ronFileSystem,
        ImportedModel imported,
        RonUnitBinding binding,
        string unitKey,
        string outputDirectory,
        string prefix,
        string fileName,
        ITestHarnessReporter reporter,
        List<(string FileName, string Check)> textureEvidence)
    {
        var texturePath = binding.ResolvedTexturePath ?? binding.TexturePath;
        var entry = ronFileSystem.GetFile(texturePath);
        if (entry is null)
        {
            reporter.Error($"[{unitKey}] texture evidence source '{texturePath}' is missing.");
            return false;
        }

        Panopticon.Data.Tga.TgaFile tgaFile;
        try
        {
            using var stream = entry.Open();
            tgaFile = Panopticon.Data.Tga.TgaFile.FromStream(stream);
        }
        catch (Exception exception)
        {
            reporter.Error($"[{unitKey}] texture decode of '{texturePath}' failed: {exception.GetType().Name}: {exception.Message}");
            return false;
        }

        var width = tgaFile.Header.Width;
        var height = tgaFile.Header.Height;
        var pixels = Panopticon.Data.Tga.TgaFile.ConvertPixelsToRgba8(tgaFile);
        var transparentTexels = 0;
        for (var i = 3; i < pixels.Length; i += 4)
        {
            if (pixels[i] < 255)
            {
                transparentTexels++;
            }
        }

        var scale = Math.Max(1, 1024 / Math.Max(width, height));
        var atlasWidth = width * scale;
        var atlasHeight = height * scale;

        var uvTriangles = new List<(System.Numerics.Vector2 A, System.Numerics.Vector2 B, System.Numerics.Vector2 C, int Bone)>();
        foreach (var subObject in imported.SubObjects)
        {
            if (subObject.RenderObject is not ImportedMesh mesh)
            {
                continue;
            }

            foreach (var part in mesh.MeshParts)
            {
                var uvs = part.TextureCoordinates0;
                if (uvs is null)
                {
                    continue;
                }

                var partIndices = mesh.Indices;
                for (var i = part.StartIndex; i + 2 < part.StartIndex + part.IndexCount; i += 3)
                {
                    var bone = (int)mesh.Vertices[(int)partIndices[(int)i]].BoneIndex0;
                    uvTriangles.Add((uvs[(int)partIndices[(int)i]], uvs[(int)partIndices[(int)(i + 1)]], uvs[(int)partIndices[(int)(i + 2)]], bone));
                }
            }
        }

        if (uvTriangles.Count == 0)
        {
            reporter.Error($"[{unitKey}] no texture coordinates on the imported mesh; UV overlay impossible.");
            return false;
        }

        // Actual raw reader output (operator direction): read the resolved BH3 with Bh3File.Read
        // and take the stored texture coordinates and indices directly. The importer reverses
        // winding on output, so imported triangle t corners correspond to raw indices
        // (3t, 3t + 2, 3t + 1); the per-vertex conversion equality is verified, not assumed.
        var modelPath = binding.ResolvedModelPath ?? binding.ModelPath;
        var modelEntry = ronFileSystem.GetFile(modelPath);
        if (modelEntry is null)
        {
            reporter.Error($"[{unitKey}] raw UV source '{modelPath}' is missing.");
            return false;
        }

        Panopticon.FileFormats.BigHugeGames.Bh3File bh3File;
        try
        {
            using var modelStream = modelEntry.Open();
            using var bufferedModel = new MemoryStream();
            modelStream.CopyTo(bufferedModel);
            bufferedModel.Position = 0;
            bh3File = Panopticon.FileFormats.BigHugeGames.Bh3File.Read(bufferedModel, modelPath);
        }
        catch (Exception exception)
        {
            reporter.Error($"[{unitKey}] raw BH3 read of '{modelPath}' failed: {exception.GetType().Name}: {exception.Message}");
            return false;
        }

        var rawUvs = bh3File.Mesh.TextureCoordinates;
        var rawIndices = bh3File.Mesh.Indices;
        var importedVertexCount = imported.SubObjects
            .Sum(subObject => subObject.RenderObject is ImportedMesh mesh ? mesh.Vertices.Count : 0);
        if (rawUvs.Length != importedVertexCount || rawIndices.Length != imported.SubObjects
                .Sum(subObject => subObject.RenderObject is ImportedMesh mesh ? mesh.Indices.Count : 0))
        {
            reporter.Error(
                $"[{unitKey}] raw BH3 and imported mesh disagree on counts: raw {rawUvs.Length} UVs / " +
                $"{rawIndices.Length} indices vs imported {importedVertexCount} vertices.");
            return false;
        }

        const float uvEqualityEpsilon = 1e-4f;
        string? conversionMismatch = null;
        foreach (var subObject in imported.SubObjects)
        {
            if (subObject.RenderObject is not ImportedMesh equalityMesh)
            {
                continue;
            }

            foreach (var part in equalityMesh.MeshParts)
            {
                var importedUvs = part.TextureCoordinates0;
                if (importedUvs is null)
                {
                    continue;
                }

                for (var j = 0; j < importedUvs.Count; j++)
                {
                    if (MathF.Abs(importedUvs[j].X - rawUvs.Span[j].X) > uvEqualityEpsilon
                        || MathF.Abs(importedUvs[j].Y - (1f - rawUvs.Span[j].Y)) > uvEqualityEpsilon)
                    {
                        conversionMismatch =
                            $"vertex {j}: imported ({importedUvs[j].X.ToString("0.######", CultureInfo.InvariantCulture)}, " +
                            $"{importedUvs[j].Y.ToString("0.######", CultureInfo.InvariantCulture)}) vs expected " +
                            $"({rawUvs.Span[j].X.ToString("0.######", CultureInfo.InvariantCulture)}, " +
                            $"{(1f - rawUvs.Span[j].Y).ToString("0.######", CultureInfo.InvariantCulture)}) from raw";
                        break;
                    }
                }
            }
        }

        if (conversionMismatch is not null)
        {
            reporter.Error($"[{unitKey}] imported UVs do not equal (u, 1 - raw) per vertex: {conversionMismatch}; the conversion claim fails.");
            return false;
        }

        reporter.Info(
            $"[{unitKey}] raw UV verification: Bh3File.Read on '{modelPath}' gives {rawUvs.Length} stored UVs; " +
            $"every imported UV equals (u, 1 - raw) within {uvEqualityEpsilon.ToString("0.######", CultureInfo.InvariantCulture)} " +
            $"(all {importedVertexCount} vertices checked).");

        var rawUvsOutsideUnitSquare = 0;
        for (var j = 0; j < rawUvs.Length; j++)
        {
            if (rawUvs.Span[j].X is < 0f or > 1f || rawUvs.Span[j].Y is < 0f or > 1f)
            {
                rawUvsOutsideUnitSquare++;
            }
        }

        var rawTriangles = new List<(System.Numerics.Vector2 A, System.Numerics.Vector2 B, System.Numerics.Vector2 C, int Bone)>();
        foreach (var subObject in imported.SubObjects)
        {
            if (subObject.RenderObject is not ImportedMesh mesh)
            {
                continue;
            }

            foreach (var part in mesh.MeshParts)
            {
                var uvs = part.TextureCoordinates0;
                if (uvs is null)
                {
                    continue;
                }

                var partIndices = mesh.Indices;
                for (var i = part.StartIndex; i + 2 < part.StartIndex + part.IndexCount; i += 3)
                {
                    var bone = (int)mesh.Vertices[(int)partIndices[(int)i]].BoneIndex0;

                    // Winding-reversal correspondence: imported corner order (0, 1, 2) maps to
                    // raw corner positions rawIndices[i], rawIndices[i + 2], rawIndices[i + 1].
                    // uvTriangles itself was collected once above; this loop adds raw only.
                    rawTriangles.Add((
                        rawUvs.Span[rawIndices.Span[(int)i]],
                        rawUvs.Span[rawIndices.Span[(int)(i + 2)]],
                        rawUvs.Span[rawIndices.Span[(int)(i + 1)]],
                        bone));
                }
            }
        }


        using var atlas = new SixLabors.ImageSharp.Image<SixLabors.ImageSharp.PixelFormats.Rgba32>(atlasWidth, atlasHeight);
        for (var y = 0; y < atlasHeight; y++)
        {
            var sourceY = Math.Min(height - 1, y / scale);
            for (var x = 0; x < atlasWidth; x++)
            {
                var sourceX = Math.Min(width - 1, x / scale);
                var sourceIndex = ((sourceY * width) + sourceX) * 4;
                // Alpha forced opaque: the provisional Opaque render shows stored RGB for
                // transparent texels, so a transparent PNG here would misrepresent the atlas.
                atlas[x, y] = new SixLabors.ImageSharp.PixelFormats.Rgba32(
                    pixels[sourceIndex],
                    pixels[sourceIndex + 1],
                    pixels[sourceIndex + 2],
                    255);
            }
        }

        // UV layers, each computed from its own source: shader-sampled from the imported UV and
        // the PbrMetallicRoughness.frag SelectUV semantics (u, 1 - importedV); raw straight from
        // Bh3File.Read; imported straight from the mesh. Nothing is derived by complementing
        // another layer.
        static System.Numerics.Vector2 SampledUv(System.Numerics.Vector2 importedUv) =>
            new(importedUv.X, 1f - importedUv.Y);
        static float WrapCoordinate(float value) => value - MathF.Floor(value);

        var sampledWireframe = new SixLabors.ImageSharp.PixelFormats.Rgba32(250, 250, 250, 255);
        var importedWireframe = new SixLabors.ImageSharp.PixelFormats.Rgba32(255, 170, 0, 255);
        var regionOutline = new SixLabors.ImageSharp.PixelFormats.Rgba32(0, 220, 255, 255);
        var rawWireframe = new SixLabors.ImageSharp.PixelFormats.Rgba32(0, 200, 0, 255);
        using var overlay = atlas.Clone();
        using var overlayImported = atlas.Clone();
        using var overlayRaw = atlas.Clone();
        var sampledTriangles = new List<(System.Numerics.Vector2 SampledA, System.Numerics.Vector2 SampledB, System.Numerics.Vector2 SampledC)>();
        foreach (var (a, b, c, _) in uvTriangles)
        {
            var sa = SampledUv(a);
            var sb = SampledUv(b);
            var sc = SampledUv(c);
            sampledTriangles.Add((sa, sb, sc));
            DrawUvLine(overlay, sa, sb, atlasWidth, atlasHeight, sampledWireframe);
            DrawUvLine(overlay, sb, sc, atlasWidth, atlasHeight, sampledWireframe);
            DrawUvLine(overlay, sc, sa, atlasWidth, atlasHeight, sampledWireframe);
            DrawUvLine(overlayImported, a, b, atlasWidth, atlasHeight, importedWireframe);
            DrawUvLine(overlayImported, b, c, atlasWidth, atlasHeight, importedWireframe);
            DrawUvLine(overlayImported, c, a, atlasWidth, atlasHeight, importedWireframe);
        }

        // Actual raw reader output at repeat-addressed atlas pixels. With the conversion equality
        // verified above, raw coordinates numerically equal the shader-sampled positions for this
        // corpus; the green overlay is drawn from Bh3File.Read output anyway, not derived.
        foreach (var (a, b, c, _) in rawTriangles)
        {
            DrawUvLine(overlayRaw, a, b, atlasWidth, atlasHeight, rawWireframe);
            DrawUvLine(overlayRaw, b, c, atlasWidth, atlasHeight, rawWireframe);
            DrawUvLine(overlayRaw, c, a, atlasWidth, atlasHeight, rawWireframe);
        }

        // Deterministic landmark picks: five evenly spaced triangle indices. Markers are
        // color-keyed (no text rendering dependency); the legend carries the exact triangle
        // index, imported UV, shader-sampled UV, computed stored BH3 UV, and atlas pixel.
        var markerColors = new[]
        {
            (Name: "red", Color: new SixLabors.ImageSharp.PixelFormats.Rgba32(255, 0, 0, 255)),
            (Name: "green", Color: new SixLabors.ImageSharp.PixelFormats.Rgba32(0, 255, 0, 255)),
            (Name: "blue", Color: new SixLabors.ImageSharp.PixelFormats.Rgba32(0, 132, 255, 255)),
            (Name: "yellow", Color: new SixLabors.ImageSharp.PixelFormats.Rgba32(255, 255, 0, 255)),
            (Name: "magenta", Color: new SixLabors.ImageSharp.PixelFormats.Rgba32(255, 0, 255, 255)),
        };
        var landmarkLegend = new List<string>();
        var seenIndices = new HashSet<int>();
        for (var marker = 0; marker < markerColors.Length; marker++)
        {
            var triangleIndex = Math.Min(uvTriangles.Count - 1, marker * uvTriangles.Count / markerColors.Length);
            if (!seenIndices.Add(triangleIndex))
            {
                continue;
            }

            var (name, color) = markerColors[marker];
            var (importedA, importedB, importedC, _) = uvTriangles[triangleIndex];
            var (rawA, rawB, rawC, _) = rawTriangles[triangleIndex];
            var importedCentroid = new System.Numerics.Vector2(
                (importedA.X + importedB.X + importedC.X) / 3f,
                (importedA.Y + importedB.Y + importedC.Y) / 3f);
            var rawCentroid = new System.Numerics.Vector2(
                (rawA.X + rawB.X + rawC.X) / 3f,
                (rawA.Y + rawB.Y + rawC.Y) / 3f);
            var sampledCentroid = SampledUv(importedCentroid);
            var px = Math.Clamp((int)MathF.Round(WrapCoordinate(sampledCentroid.X) * (atlasWidth - 1)), 0, atlasWidth - 1);
            var py = Math.Clamp((int)MathF.Round(WrapCoordinate(sampledCentroid.Y) * (atlasHeight - 1)), 0, atlasHeight - 1);
            DrawMarker(overlay, px, py, color);
            landmarkLegend.Add(
                $"marker {name}: triangle {triangleIndex}, raw uv ({rawCentroid.X.ToString("0.####", CultureInfo.InvariantCulture)}, " +
                $"{rawCentroid.Y.ToString("0.####", CultureInfo.InvariantCulture)}), imported uv " +
                $"({importedCentroid.X.ToString("0.####", CultureInfo.InvariantCulture)}, {importedCentroid.Y.ToString("0.####", CultureInfo.InvariantCulture)}), " +
                $"shader-sampled uv ({sampledCentroid.X.ToString("0.####", CultureInfo.InvariantCulture)}, {sampledCentroid.Y.ToString("0.####", CultureInfo.InvariantCulture)}), " +
                $"atlas pixel ({px}, {py})");
        }

        // Feature regions: rectangles hand-read from the decoded atlas (the operator asked for
        // identifiable features such as the shield emblem, road wheel, and caparison). For each
        // region the triangles whose shader-sampled centroid falls inside are listed with their
        // bone names; the link verdict comes only from whether the bone names match the label.
        // No verdict beyond that is claimed.
        var featureRegions = FeatureRegionsFor(fileName);
        var regionLegend = new List<string>();
        foreach (var (label, minX, minY, maxX, maxY) in featureRegions)
        {
            DrawRectangleOutline(atlas, minX, minY, maxX, maxY, regionOutline);
            DrawRectangleOutline(overlay, minX, minY, maxX, maxY, regionOutline);
            var matchedTriangles = new List<int>();
            var boneNames = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            for (var t = 0; t < uvTriangles.Count; t++)
            {
                var (a, b, c, bone) = uvTriangles[t];
                var sampled = SampledUv(new System.Numerics.Vector2((a.X + b.X + c.X) / 3f, (a.Y + b.Y + c.Y) / 3f));
                var sx = (int)MathF.Round(sampled.X * (atlasWidth - 1));
                var sy = (int)MathF.Round(sampled.Y * (atlasHeight - 1));
                if (sx < minX || sx > maxX || sy < minY || sy > maxY)
                {
                    continue;
                }

                matchedTriangles.Add(t);
                boneNames.Add(BoneName(imported, bone));
            }

            if (matchedTriangles.Count == 0)
            {
                regionLegend.Add(
                    $"region '{label}' px rect ({minX},{minY})-({maxX},{maxY}): no triangles sample inside; feature link unknown");
                continue;
            }

            var keywords = label.ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var matchingBones = boneNames.Where(boneName => keywords.Any(
                    keyword => keyword.Length >= 4 && boneName.Contains(keyword, StringComparison.OrdinalIgnoreCase)))
                .ToList();
            var verdict = matchingBones.Count > 0
                ? $"bone-name match ({string.Join(", ", matchingBones)})"
                : $"unknown link (bone names {string.Join(", ", boneNames)} do not contain the label words)";
            var firstTriangles = string.Join(",", matchedTriangles.Take(6)) + (matchedTriangles.Count > 6 ? "..." : string.Empty);
            regionLegend.Add(
                $"region '{label}' px rect ({minX},{minY})-({maxX},{maxY}): {matchedTriangles.Count} triangles " +
                $"sample inside (first: {firstTriangles}); bones: {string.Join(", ", boneNames)}; link: {verdict}");
        }

        // Neck/shoulder diagnostic support: bones whose names mention head, neck, or helmet get
        // a distinct pink wireframe on the sampled overlay and their sampled-UV bounding box is
        // logged. Name-based selection only; if nothing matches, that is reported as unresolved.
        var neckBoneNames = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        var neckTriangles = new List<int>();
        var neckUvMin = new System.Numerics.Vector2(float.MaxValue, float.MaxValue);
        var neckUvMax = new System.Numerics.Vector2(float.MinValue, float.MinValue);
        for (var t = 0; t < uvTriangles.Count; t++)
        {
            var boneName = BoneName(imported, uvTriangles[t].Bone);
            if (!(boneName.Contains("head", StringComparison.OrdinalIgnoreCase)
                || boneName.Contains("neck", StringComparison.OrdinalIgnoreCase)
                || boneName.Contains("helm", StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            neckBoneNames.Add(boneName);
            neckTriangles.Add(t);
            var (a, b, c, _) = uvTriangles[t];
            foreach (var corner in new[] { a, b, c })
            {
                neckUvMin = new System.Numerics.Vector2(
                    MathF.Min(neckUvMin.X, corner.X), MathF.Min(neckUvMin.Y, corner.Y));
                neckUvMax = new System.Numerics.Vector2(
                    MathF.Max(neckUvMax.X, corner.X), MathF.Max(neckUvMax.Y, corner.Y));
            }
        }

        var neckWireframe = new SixLabors.ImageSharp.PixelFormats.Rgba32(255, 0, 170, 255);
        foreach (var t in neckTriangles)
        {
            var (sa, sb, sc) = sampledTriangles[t];
            DrawUvLine(overlay, sa, sb, atlasWidth, atlasHeight, neckWireframe);
            DrawUvLine(overlay, sb, sc, atlasWidth, atlasHeight, neckWireframe);
            DrawUvLine(overlay, sc, sa, atlasWidth, atlasHeight, neckWireframe);
        }

        if (neckTriangles.Count > 0)
        {
            reporter.Info(
                $"[{unitKey}] neck diagnostic: {neckTriangles.Count} triangles on bones " +
                $"{string.Join(", ", neckBoneNames)}; sampled-UV bbox " +
                $"u [{neckUvMin.X.ToString("0.####", CultureInfo.InvariantCulture)}, {neckUvMax.X.ToString("0.####", CultureInfo.InvariantCulture)}], " +
                $"v [{neckUvMin.Y.ToString("0.####", CultureInfo.InvariantCulture)}, {neckUvMax.Y.ToString("0.####", CultureInfo.InvariantCulture)}]; " +
                "those triangles draw pink on the sampled overlay; cause of the blue neck gaps is not concluded here");
        }
        else
        {
            reporter.Info(
                $"[{unitKey}] neck diagnostic: no bone named head/neck/helm, so the neck region cannot be " +
                "isolated from names; cause of the blue neck gaps is unresolved in this evidence");
        }

        var atlasPath = Path.Combine(outputDirectory, $"{prefix}-atlas-{fileName}.png");
        var overlayPath = Path.Combine(outputDirectory, $"{prefix}-uv-overlay-{fileName}.png");
        var overlayImportedPath = Path.Combine(outputDirectory, $"{prefix}-uv-overlay-imported-{fileName}.png");
        var overlayRawPath = Path.Combine(outputDirectory, $"{prefix}-uv-overlay-raw-{fileName}.png");
        foreach (var path in new[] { atlasPath, overlayPath, overlayImportedPath, overlayRawPath })
        {
            if (File.Exists(path))
            {
                reporter.Error($"Refusing to overwrite existing texture evidence '{path}'.");
                return false;
            }
        }

        using (var output = File.Create(atlasPath))
        {
            atlas.Save(output, new SixLabors.ImageSharp.Formats.Png.PngEncoder());
        }

        using (var output = File.Create(overlayPath))
        {
            overlay.Save(output, new SixLabors.ImageSharp.Formats.Png.PngEncoder());
        }

        using (var output = File.Create(overlayImportedPath))
        {
            overlayImported.Save(output, new SixLabors.ImageSharp.Formats.Png.PngEncoder());
        }

        using (var output = File.Create(overlayRawPath))
        {
            overlayRaw.Save(output, new SixLabors.ImageSharp.Formats.Png.PngEncoder());
        }

        foreach (var path in new[] { atlasPath, overlayPath, overlayImportedPath, overlayRawPath })
        {
            if (!File.Exists(path) || new FileInfo(path).Length == 0)
            {
                reporter.Error($"Texture evidence '{path}' was not written.");
                return false;
            }

            reporter.Info($"Captured {path}");
        }

        reporter.Info(
            $"[{unitKey}] texture evidence source '{texturePath}' under RON_PATH ({width}x{height} TGA, " +
            $"{tgaFile.Header.ImagePixelSize} bpp, resolved by disk casing), decoded with Panopticon.Data.Tga.TgaFile " +
            "FromStream + ConvertPixelsToRgba8 default orientation (bottom-up source rows inverted once, RGBA8), " +
            $"{transparentTexels} of {width * height} texels carry alpha < 255 and the atlas forces alpha opaque so " +
            "the stored RGB shows exactly as the provisional Opaque render shows it (no alpha blending away); " +
            $"atlas upscaled x{scale} nearest-neighbor to {atlasWidth}x{atlasHeight}; {rawUvsOutsideUnitSquare} raw " +
            "UVs fall outside [0, 1] and all overlay pixel mapping wraps by Repeat addressing (fractional part). " +
            "Overlays: white = shader-sampled UV computed as (u, 1 - importedV) per PbrMetallicRoughness.frag " +
            "SelectUV with decoded row 0 uploaded at v = 0 (the renderer sample position); orange = imported mesh " +
            "UVs before the shader flip; green = actual Bh3File.Read output at the winding-reversal corner mapping. " +
            "Sampler addressing Repeat/Repeat with linear filtering (ImportedSampler defaults).");
        foreach (var line in landmarkLegend)
        {
            reporter.Info($"[{unitKey}] atlas {line}");
        }

        foreach (var line in regionLegend)
        {
            reporter.Info($"[{unitKey}] atlas {line}");
        }

        textureEvidence.Add(($"{prefix}-atlas-{fileName}.png",
            $"decoded source atlas of the resolved XML texture '{texturePath}' ({width}x{height} TGA, " +
            $"{tgaFile.Header.ImagePixelSize} bpp, bottom-up source rows inverted once by the decoder, alpha forced " +
            $"opaque so stored RGB shows as in the provisional Opaque render; {transparentTexels} texels carry " +
            $"alpha < 255; x{scale} nearest-neighbor upscale to {atlasWidth}x{atlasHeight}); cyan rectangles are " +
            "hand-read feature regions; color-keyed landmarks (marker pixel = shader-sampled uv): " +
            string.Join("; ", landmarkLegend) + ". Feature regions: " + string.Join("; ", regionLegend)));
        textureEvidence.Add(($"{prefix}-uv-overlay-{fileName}.png",
            "white wireframe of every triangle at its shader-sampled UV, computed as (u, 1 - importedV) per " +
            "PbrMetallicRoughness.frag SelectUV (row 0 uploaded at v = 0); pink highlights head/neck/helm-named " +
            "bone triangles where present; cyan feature-region rectangles; same color-keyed landmarks"));
        textureEvidence.Add(($"{prefix}-uv-overlay-imported-{fileName}.png",
            "orange wireframe of the imported mesh UVs (post (u, 1 - v) import conversion, before the shader " +
            "flip) over the atlas: NOT the renderer sample position, kept to show the flip delta"));
        textureEvidence.Add(($"{prefix}-uv-overlay-raw-{fileName}.png",
            $"green wireframe of the actual Bh3File.Read output ('{modelPath}', {rawUvs.Length} stored UVs, " +
            "winding-reversal corner mapping raw[i], raw[i + 2], raw[i + 1]) at repeat-addressed atlas pixels; " +
            $"per-vertex conversion equality verified (all {importedVertexCount} imported UVs equal (u, 1 - raw) " +
            $"within {uvEqualityEpsilon.ToString("0.######", CultureInfo.InvariantCulture)}), so green coincides " +
            "with the white sampled overlay numerically while being drawn from independent reader data"));

        return true;
    }

    /// <summary>
    /// Rebuilds an imported model with cloned materials carrying the experiment's alpha
    /// settings. Null arguments keep the original payload value, so the double-sided variant
    /// changes only culling while the mask variant changes only alpha mode plus cutoff.
    /// </summary>
    private static ImportedModel CloneWithAlphaExperiment(
        ImportedModel imported,
        ImportedAlphaMode? alphaMode,
        float? alphaCutoff,
        bool? doubleSided)
    {
        var subObjects = new List<ImportedSubObject>();
        foreach (var subObject in imported.SubObjects)
        {
            if (subObject.RenderObject is ImportedMesh mesh)
            {
                var materials = mesh.Materials
                    .Select(material => PatchMaterial(material, alphaMode, alphaCutoff, doubleSided))
                    .ToList();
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

    private static ImportedMaterial PatchMaterial(
        ImportedMaterial material,
        ImportedAlphaMode? alphaMode,
        float? alphaCutoff,
        bool? doubleSided)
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
            alphaMode: alphaMode ?? payload.AlphaMode,
            alphaCutoff: alphaCutoff ?? payload.AlphaCutoff,
            doubleSided: doubleSided ?? payload.DoubleSided);
        return ImportedMaterial.CreatePbrMetallicRoughness(patched, material.Properties);
    }

    private static StandaloneCaptureOptions SoloViewOptions(Game game, Model model, Matrix4x4 world)
    {
        return new StandaloneCaptureOptions(
            Background: NeckBlueBackground,
            CameraFitBounds: AxisAlignedBoundingBox.Transform(
                StandaloneModelCapture.ComputeGeometryBounds(game, model, out _), world));
    }

    /// <summary>
    /// Shield-edge closeup aimed at the anchor bone that carries the shield triangles
    /// (Bip01 L Hand, from the atlas region analysis); null anchor means the view is unknown.
    /// </summary>
    private static StandaloneCaptureOptions? ShieldEdgeViewOptions(
        Game game,
        Model model,
        out string anchorInfo,
        out bool anchorKnown)
    {
        const string shieldAnchorBone = "Bip01 L Hand";
        var anchor = FindBoneWorldPosition(model, shieldAnchorBone);
        if (anchor is null)
        {
            anchorInfo = $"bone '{shieldAnchorBone}' not found";
            anchorKnown = false;
            return null;
        }

        var bounds = StandaloneModelCapture.ComputeGeometryBounds(game, model, out _);
        var height = bounds.Max.Z - bounds.Min.Z;
        var halfExtent = height * 0.4f;
        var fit = new AxisAlignedBoundingBox(
            anchor.Value - new Vector3(halfExtent, halfExtent, halfExtent),
            anchor.Value + new Vector3(halfExtent, halfExtent, halfExtent));
        anchorInfo = $"bone '{shieldAnchorBone}' at ({anchor.Value.X.ToString("0.###", CultureInfo.InvariantCulture)}, " +
            $"{anchor.Value.Y.ToString("0.###", CultureInfo.InvariantCulture)}, {anchor.Value.Z.ToString("0.###", CultureInfo.InvariantCulture)}), " +
            $"fit box +/-{halfExtent.ToString("0.###", CultureInfo.InvariantCulture)}";
        anchorKnown = true;
        return new StandaloneCaptureOptions(Background: NeckBlueBackground, CameraFitBounds: fit);
    }

    private static System.Numerics.Vector3? FindBoneWorldPosition(Model model, string boneName)
    {
        var bones = model.BoneHierarchy.Bones;
        var worlds = new System.Numerics.Matrix4x4[bones.Length];
        for (var i = 0; i < bones.Length; i++)
        {
            worlds[i] = bones[i].Transform.Matrix * (bones[i].Parent is { } parent ? worlds[parent.Index] : System.Numerics.Matrix4x4.Identity);
        }

        for (var i = 0; i < bones.Length; i++)
        {
            if (bones[i].Name == boneName)
            {
                return worlds[i].Translation;
            }
        }

        return null;
    }

    private static StandaloneCaptureOptions NeckViewOptions(Game game, Model model, Mathematics.ColorRgbaF background, out string framingInfo)
    {
        var bounds = StandaloneModelCapture.ComputeGeometryBounds(game, model, out _);
        var height = bounds.Max.Z - bounds.Min.Z;
        var neckTarget = new Vector3(
            (bounds.Min.X + bounds.Max.X) / 2f,
            (bounds.Min.Y + bounds.Max.Y) / 2f,
            bounds.Min.Z + height * 0.8f);
        var fitHalfExtent = height * 0.22f;
        var fitBounds = new AxisAlignedBoundingBox(
            neckTarget - new Vector3(fitHalfExtent, fitHalfExtent, fitHalfExtent),
            neckTarget + new Vector3(fitHalfExtent, fitHalfExtent, fitHalfExtent));
        var distance = height * 0.7f;
        framingInfo =
            $"camera target {neckTarget.X.ToString("0.###", CultureInfo.InvariantCulture)}, " +
            $"{neckTarget.Y.ToString("0.###", CultureInfo.InvariantCulture)}, {neckTarget.Z.ToString("0.###", CultureInfo.InvariantCulture)} " +
            $"(80 percent of the {height.ToString("0.###", CultureInfo.InvariantCulture)}-unit rendered height), orbit +90 degrees, " +
            $"elevation 0.45 rad, distance {distance.ToString("0.###", CultureInfo.InvariantCulture)}, FOV 0.5 rad, {NeckCloseupSize}x{NeckCloseupSize}";
        return new StandaloneCaptureOptions(
            Background: background,
            Camera: new StandaloneCaptureCamera(
                OrbitRadians: MathF.PI / 2f,
                ElevationRadians: 0.45f,
                Distance: distance,
                FieldOfViewRadians: 0.5f),
            CameraFitBounds: fitBounds);
    }

    private static bool CaptureAlphaExperimentView(
        Game game,
        Model model,
        AssetLoadContext loadContext,
        ITestHarnessReporter reporter,
        string outputPath,
        Size size,
        Matrix4x4 world,
        Func<Model, StandaloneCaptureOptions?> makeOptions)
    {
        if (File.Exists(outputPath))
        {
            reporter.Error($"Refusing to overwrite existing capture '{outputPath}'.");
            return false;
        }

        StandaloneCaptureOptions? options;
        try
        {
            options = makeOptions(model);
        }
        catch (Exception exception)
        {
            reporter.Error($"Alpha experiment framing for '{outputPath}' failed: {exception.GetType().Name}: {exception.Message}");
            return false;
        }

        if (options is null)
        {
            reporter.Error($"Alpha experiment view '{outputPath}' is unavailable (unknown anchor); not captured.");
            return false;
        }

        try
        {
            StandaloneModelCapture.Capture(
                game,
                model,
                loadContext,
                outputPath,
                size,
                worldMatrix: world,
                options: options);
        }
        catch (Exception exception)
        {
            reporter.Error($"Alpha experiment capture '{outputPath}' failed: {exception.GetType().Name}: {exception.Message}");
            return false;
        }

        var written = File.Exists(outputPath) && new FileInfo(outputPath).Length > 0;
        if (!written)
        {
            reporter.Error($"Alpha experiment capture '{outputPath}' was not written.");
            return false;
        }

        reporter.Info($"Captured {outputPath}");
        return true;
    }

    /// <summary>
    /// One neck/shoulder closeup: explicit camera targeted at 80 percent of the rendered height
    /// (the neck band), model at its bind pose on the given background. Framing is diagnostic.
    /// </summary>
    private static bool CaptureNeckCloseup(
        Game game,
        Model model,
        string unitKey,
        AssetLoadContext loadContext,
        ITestHarnessReporter reporter,
        string outputPath,
        Mathematics.ColorRgbaF background,
        string backgroundLabel)
    {
        if (File.Exists(outputPath))
        {
            reporter.Error($"Refusing to overwrite existing capture '{outputPath}'.");
            return false;
        }

        StandaloneCaptureOptions options;
        string framingInfo;
        try
        {
            options = NeckViewOptions(game, model, background, out framingInfo);
        }
        catch (Exception exception)
        {
            reporter.Error($"Geometry bounds of '{unitKey}' failed: {exception.GetType().Name}: {exception.Message}");
            return false;
        }

        reporter.Info($"[{unitKey}] neck closeup ({backgroundLabel} background): {framingInfo}.");

        try
        {
            StandaloneModelCapture.Capture(
                game,
                model,
                loadContext,
                outputPath,
                new Size(NeckCloseupSize, NeckCloseupSize),
                worldMatrix: Matrix4x4.CreateRotationZ(CaptureYawRadians),
                options: options);
        }
        catch (Exception exception)
        {
            reporter.Error($"Neck closeup capture '{outputPath}' failed: {exception.GetType().Name}: {exception.Message}");
            return false;
        }

        var written = File.Exists(outputPath) && new FileInfo(outputPath).Length > 0;
        if (!written)
        {
            reporter.Error($"Neck closeup capture '{outputPath}' was not written.");
            return false;
        }

        reporter.Info($"Captured {outputPath}");
        return true;
    }

    /// <summary>
    /// Feature regions hand-read from each decoded 1024-px atlas. Atlas pixel rectangles only;
    /// the semantic link is decided per region by whether the sampling triangles' bone names
    /// contain the label words (see the legend verdict).
    /// </summary>
    private static (string Label, int MinX, int MinY, int MaxX, int MaxY)[] FeatureRegionsFor(string fileName)
    {
        return fileName switch
        {
            "hoplite" => [("shield emblem", 725, 725, 1015, 1005)],
            "mediumtank" => [("gun barrel strip", 505, 410, 1015, 480), ("road wheel", 575, 5, 690, 85)],
            "horsearcher" => [("caparison scale pattern", 10, 80, 650, 330)],
            _ => [],
        };
    }

    private static string BoneName(ImportedModel imported, int boneIndex)
    {
        var bones = imported.Skeleton.Bones;
        return boneIndex >= 0 && boneIndex < bones.Count ? bones[boneIndex].Name : $"bone {boneIndex}";
    }

    private static void DrawRectangleOutline(
        SixLabors.ImageSharp.Image<SixLabors.ImageSharp.PixelFormats.Rgba32> image,
        int minX,
        int minY,
        int maxX,
        int maxY,
        SixLabors.ImageSharp.PixelFormats.Rgba32 color)
    {
        minX = Math.Clamp(minX, 0, image.Width - 1);
        minY = Math.Clamp(minY, 0, image.Height - 1);
        maxX = Math.Clamp(maxX, 0, image.Width - 1);
        maxY = Math.Clamp(maxY, 0, image.Height - 1);
        for (var x = minX; x <= maxX; x++)
        {
            image[x, minY] = color;
            image[x, maxY] = color;
        }

        for (var y = minY; y <= maxY; y++)
        {
            image[minX, y] = color;
            image[maxX, y] = color;
        }
    }

    /// <summary>Repeat addressing: the fractional part is where a wrapped sample lands.</summary>
    private static float WrapCoordinate(float value) => value - MathF.Floor(value);

    /// <summary>
    /// Bresenham line at repeat-addressed atlas pixels: UV coordinates wrap (fractional part)
    /// instead of clamping, so out-of-range values draw where Repeat addressing would tile them.
    /// </summary>
    private static void DrawUvLine(
        SixLabors.ImageSharp.Image<SixLabors.ImageSharp.PixelFormats.Rgba32> image,
        System.Numerics.Vector2 from,
        System.Numerics.Vector2 to,
        int atlasWidth,
        int atlasHeight,
        SixLabors.ImageSharp.PixelFormats.Rgba32 color)
    {
        var x0 = (int)MathF.Round(WrapCoordinate(from.X) * (atlasWidth - 1));
        var y0 = (int)MathF.Round(WrapCoordinate(from.Y) * (atlasHeight - 1));
        var x1 = (int)MathF.Round(WrapCoordinate(to.X) * (atlasWidth - 1));
        var y1 = (int)MathF.Round(WrapCoordinate(to.Y) * (atlasHeight - 1));
        var dx = Math.Abs(x1 - x0);
        var dy = Math.Abs(y1 - y0);
        var stepX = x0 < x1 ? 1 : -1;
        var stepY = y0 < y1 ? 1 : -1;
        var error = dx - dy;
        while (true)
        {
            image[x0, y0] = color;
            if (x0 == x1 && y0 == y1)
            {
                return;
            }

            var doubled = 2 * error;
            if (doubled > -dy)
            {
                error -= dy;
                x0 += stepX;
            }

            if (doubled < dx)
            {
                error += dx;
                y0 += stepY;
            }
        }
    }

    private static void DrawMarker(
        SixLabors.ImageSharp.Image<SixLabors.ImageSharp.PixelFormats.Rgba32> image,
        int centerX,
        int centerY,
        SixLabors.ImageSharp.PixelFormats.Rgba32 color)
    {
        for (var y = centerY - 3; y <= centerY + 3; y++)
        {
            for (var x = centerX - 3; x <= centerX + 3; x++)
            {
                if (x < 0 || y < 0 || x >= image.Width || y >= image.Height)
                {
                    continue;
                }

                var outline = Math.Abs(x - centerX) == 3 || Math.Abs(y - centerY) == 3;
                image[x, y] = outline
                    ? new SixLabors.ImageSharp.PixelFormats.Rgba32(255, 255, 255, 255)
                    : color;
            }
        }
    }


    private static void ReportRangerScale(ITestHarnessReporter reporter)
    {
        var rangerHeightMeters = W3dLengths.ToMeters(RangerVisibleHeightUnits);
        var unitsPerMeter = rangerHeightMeters / ReferenceHumanHeightMeters;
        reporter.Info(
            $"Ranger engine height {rangerHeightMeters.ToString("0.00##", CultureInfo.InvariantCulture)} m " +
            $"({RangerVisibleHeightUnits.ToString("0.0#", CultureInfo.InvariantCulture)} legacy units through W3dLengths; " +
            $"{unitsPerMeter.ToString("0.00##", CultureInfo.InvariantCulture)} engine units per metre). " +
            "The Ranger renders at its native scale as the comparison reference; every RoN unit renders " +
            "at its importer-calibrated bind scale (RonToEngineScale 0.103404 x XML scale) with no " +
            "per-subject scaling; the calibration is provisional, matched to Generals stature, and no " +
            "physical-metre claim is made.");
    }

    private static string Describe(in AxisAlignedBoundingBox bounds)
    {
        return "min (" +
            $"{bounds.Min.X.ToString("0.###", CultureInfo.InvariantCulture)}, " +
            $"{bounds.Min.Y.ToString("0.###", CultureInfo.InvariantCulture)}, " +
            $"{bounds.Min.Z.ToString("0.###", CultureInfo.InvariantCulture)}), size (" +
            $"{(bounds.Max.X - bounds.Min.X).ToString("0.###", CultureInfo.InvariantCulture)}, " +
            $"{(bounds.Max.Y - bounds.Min.Y).ToString("0.###", CultureInfo.InvariantCulture)}, " +
            $"{(bounds.Max.Z - bounds.Min.Z).ToString("0.###", CultureInfo.InvariantCulture)})";
    }

    private static void WriteValidationGuide(
        string guidePath,
        string prefix,
        List<(string FileName, string Check)> captures,
        List<(string FileName, string Check)> textureEvidence,
        int lineupSubjectCount)
    {
        using var writer = new StreamWriter(guidePath);
        writer.WriteLine($"# RoN BH3 proof ({prefix}) - validation guide");
        writer.WriteLine();
        writer.WriteLine("Every capture comes from DiskFileSystem(RON_PATH) -> RonUnitCatalog.ResolveUnit ->");
        writer.WriteLine("RonModelImporter.ImportUnit (XML texture virtual path; root bind carries the provisional");
        writer.WriteLine("empirical RonToEngineScale 0.103404 calibration x the XML scale on both bind scale and");
        writer.WriteLine("bind translation; BH3 texture coordinates converted (u, 1 - v) at import) ->");
        writer.WriteLine("ImportedModelMaterializer (textures resolved through the same file system) ->");
        writer.WriteLine("StandaloneModelCapture. No animation, no team colour, provisional Opaque alpha policy:");
        writer.WriteLine("alpha-0 texels show their stored RGB, a known artifact of the provisional policy");
        writer.WriteLine("(deep dive section 2.6). Captures turn a uniform presentation-only yaw of -60 degrees");
        writer.WriteLine("about Z; it never alters scale or relative sizes.");
        writer.WriteLine();
        writer.WriteLine("Scale rules: no per-subject scaling anywhere and no rendering-scale tricks: every subject");
        writer.WriteLine("renders at its importer-calibrated bind scale (0.103404 x XML scale). The 0.103404 factor");
        writer.WriteLine("is an empirical multiplier calibrated to the native Generals Ranger's ground-to-head");
        writer.WriteLine("landmark (one landmark pair, crown-height pairs within about 4.3 percent), not a proven");
        writer.WriteLine("metre conversion: no physical-metre claim is made and scale is not validated here. The");
        writer.WriteLine("Generals Ranger renders at its own native scale as the comparison reference. Per-model");
        writer.WriteLine("individual views frame each unit alone and are the authoritative look evidence; the");
        writer.WriteLine("Ranger never repeats alongside each model.");
        writer.WriteLine();
        writer.WriteLine("Lineup subjects captured: {0} of 3 RoN units plus the Ranger.", lineupSubjectCount);
        writer.WriteLine();
        writer.WriteLine("Review follow-up views (mediumtank-yaw*, horsearcher-yaw*): the unit alone at fixed");
        writer.WriteLine("yaws of 0, 90, 180, and 270 degrees about Z at 1024 px, camera fitted to the measured");
        writer.WriteLine("rendered bounds. Yaw is presentation-only: geometry, XML scale, texture, and material");
        writer.WriteLine("are unchanged, so relative sizes across views of one unit stay truthful. These views");
        writer.WriteLine("exist so small detail (gun barrel, legs, weapon, texture mapping) can be read; the");
        writer.WriteLine("first vision pass could not separate them at the standard 512 px three-quarter yaw.");
        writer.WriteLine();
        writer.WriteLine("Ranger comparison (*-pair-*-ranger.png and *-side-*-ranger.png): common-ground frames");
        writer.WriteLine("under one shared camera projection (the side views level at elevation 0); both subjects");
        writer.WriteLine("at their own scales with no per-subject scaling. The capture notes record each pair's");
        writer.WriteLine("measured vertical rendered heights in exact engine units and their ratio (unit height /");
        writer.WriteLine("Ranger height), both under the importer's 0.103404 calibration x the unit's XML scale.");
        writer.WriteLine("These ratios are engine-rendered magnitudes under a provisional, operator-supplied");
        writer.WriteLine("calibration matched to Generals stature; they make no physical-metre claim and do not");
        writer.WriteLine("validate real-world scale. The Ranger never appears in individual views.");
        writer.WriteLine();
        writer.WriteLine("Level side comparisons (*-side-*-ranger.png): one shared level camera per pair");
        writer.WriteLine("(elevation 0, orbit +90 degrees, narrow horizontal FOV, long fit distance, 1600x800);");
        writer.WriteLine("each subject stands at the actual world Z = 0, centered on the camera depth, presented");
        writer.WriteLine("at a fixed side-profile yaw (unit yaw in the log, Ranger yaw 0). The projection is");
        writer.WriteLine("perspective; the long distance reduces perspective error but is not orthographic.");
        writer.WriteLine("Pixel heights in these frames are directly comparable; the ratios remain the");
        writer.WriteLine("CPU-measured engine-unit heights, which the images show but do not verify.");
        writer.WriteLine();
        writer.WriteLine("## Texture placement evidence");
        writer.WriteLine();
        writer.WriteLine("Per resolved XML texture: a decoded source atlas (same TgaFile decode route as the");
        writer.WriteLine("renderer, bottom-up source rows inverted once, RGBA8, alpha forced opaque so the stored");
        writer.WriteLine("RGB shows exactly as the provisional Opaque render shows it, nearest-neighbor upscale),");
        writer.WriteLine("a white shader-sampled UV triangle overlay computed as (u, 1 - importedV) from");
        writer.WriteLine("PbrMetallicRoughness.frag SelectUV (decoded row 0 uploaded at v = 0; this is the renderer");
        writer.WriteLine("sample position), an orange imported-UV overlay (the mesh coordinates before the shader");
        writer.WriteLine("flip; not the renderer sample), and a green actual-raw overlay read straight from");
        writer.WriteLine("Bh3File.Read on the resolved BH3 at the winding-reversal corner mapping (raw[i],");
        writer.WriteLine("raw[i + 2], raw[i + 1]) - never derived by complementing another layer. The per-vertex");
        writer.WriteLine("conversion equality (imported == (u, 1 - raw)) is verified with a hard failure on any");
        writer.WriteLine("mismatch, so the green overlay coinciding with white is verified, not assumed. Sampler");
        writer.WriteLine("addressing is Repeat/Repeat with linear filtering (ImportedSampler defaults); every");
        writer.WriteLine("overlay pixel mapping wraps UVs by fractional part, honestly tiling out-of-range values.");
        writer.WriteLine("Color-keyed landmark markers sit at their shader-sampled atlas pixels and their legend");
        writer.WriteLine("records raw, imported, and sampled UVs separately per triangle. Cyan rectangles are");
        writer.WriteLine("hand-read atlas content regions; for each, the triangles whose sampled centroid falls");
        writer.WriteLine("inside are listed with their bone names and a verdict of bone-name match or unknown -");
        writer.WriteLine("centroid membership alone is not a semantic feature match. Pink highlights");
        writer.WriteLine("head/neck/helm-named bone triangles for the neck-gap diagnostic; where no such bone");
        writer.WriteLine("exists that is reported as unresolved. Neck/shoulder");
        writer.WriteLine("closeups (*-neck-*.png) shoot the same band on blue and white backgrounds: a gap whose");
        writer.WriteLine("color follows the background is open geometry, a constant-colored gap is texture RGB;");
        writer.WriteLine("cause attribution belongs to the separate alpha investigation, not this evidence.");
        writer.WriteLine();
        writer.WriteLine("## Alpha experiment (diagnostic-only, not shipping behavior)");
        writer.WriteLine();
        writer.WriteLine("Files *-alphaexp-<variant>-<view>.png capture three labeled variants with identical");
        writer.WriteLine("framing per view (solo, hoplite shield edge aimed at the Bip01 L Hand anchor bone, and");
        writer.WriteLine("neck shots on blue and white). Variants: baseline = shipped provisional Opaque; mask =");
        writer.WriteLine("a cloned import with Mask mode and cutoff 1/1024, a near-zero sampled-alpha mask: the");
        writer.WriteLine("discard test runs on FILTERED sampled alpha, so bilinear/trilinear interpolation near");
        writer.WriteLine("texels can dip below the threshold even where no source texel does; source texels with");
        writer.WriteLine("alpha 64..127 are individually above the 1/1024 threshold in isolation, which is not a");
        writer.WriteLine("blanket guarantee under filtering; doublesided = a cloned import with DoubleSided");
        writer.WriteLine("Opaque (ImportedCullMode.None). The");
        writer.WriteLine("clones are local capture seams built from the imported data only; the RoN importer,");
        writer.WriteLine("material policy, shared renderer, and shaders are unchanged, and no alpha policy is");
        writer.WriteLine("decided here.");
        writer.WriteLine();
        foreach (var (fileName, check) in textureEvidence)
        {
            writer.WriteLine($"- `{fileName}`: {check}");
        }

        writer.WriteLine();
        foreach (var (fileName, check) in captures)
        {
            writer.WriteLine($"- `{fileName}`: {check}");
        }
    }
}

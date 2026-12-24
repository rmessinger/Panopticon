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
    private const int CaptureSize = 512;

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
            "Hoplite (XML scale 1.15): recognizable textured biped standing upright in the bind " +
            "pose with closed joints and no detached or collapsed limbs; hoplite.tga mapped " +
            "coherently. Exercises bone-local vertices with identity inverse bind (deep dive " +
            "section 2.4, unknown 8), the root bind orientation (pitch 0: source and engine are " +
            "both Z-up, corrected from the reference converter's -90 degrees), and the winding " +
            "and quaternion constants (unknowns 6 and 7)"),
        ("MEDIUMTANK-DEFAULT-AGE0",
            "mediumtank",
            "Medium tank (XML scale 0.9): complete hull with treads and turret, upright, " +
            "Euro_MTank.tga mapped coherently; a skeleton-less unit whose 4 vertex-bearing bones " +
            "must still place every vertex"),
        ("HORSEARCHER-DEFAULT-AGE0",
            "horsearcher",
            "Horse archer (XML scale 1.0): horse and rider with bow, upright, horsearcher.tga " +
            "mapped coherently; the largest proof model at 41 bones and 319 vertices"),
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
        var lineupSubjects = new List<(Model Model, string Label)>();
        var materialized = new Dictionary<string, Model>();
        var failures = 0;
        foreach (var (unitKey, fileName, check) in CapturePlan)
        {
            var model = CaptureUnit(game, ronFileSystem, catalog, loadContext, reporter, outputDirectory, prefix, unitKey, fileName);
            if (model is null)
            {
                failures++;
                continue;
            }

            materialized[unitKey] = model;
            lineupSubjects.Add((model, unitKey));
            captures.Add(($"{prefix}-{fileName}.png", check));
        }

        var lineupPath = Path.Combine(outputDirectory, $"{prefix}-lineup.png");
        if (CaptureLineup(game, lineupSubjects, ranger, loadContext, reporter, lineupPath, LineupSize))
        {
            captures.Add(($"{prefix}-lineup.png",
                "one lineup of every captured RoN unit beside the Generals Ranger: every subject " +
                "at its own source/XML scale with no per-subject scaling, standing on the shared " +
                "projected ground line"));
        }
        else
        {
            failures++;
        }

        // #1259 Ranger comparison: pairwise common-ground frames. Each pair shares one camera
        // projection (fitted once to the union bounds) and renders both subjects at scale 1 on
        // the same projected ground line; recorded ratios are raw measured engine-unit heights,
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
                $"{rangerHeight.ToString("0.###", CultureInfo.InvariantCulture)} engine units at scale 1 " +
                "(vertical extent of rendered geometry; the 14.61 legacy-unit / 1.8 m human calibration is context only).");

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
                    "engine units after each unit's XML scale; raw ratio, no RoN unit conversion exists).");

                var pairPath = Path.Combine(outputDirectory, $"{prefix}-pair-{fileName}-ranger.png");
                var pairCheck =
                    $"pairwise common-ground scale comparison, {unitKey} beside the Ranger under one shared " +
                    "camera projection, both at scale 1 on the projected ground line; measured rendered heights " +
                    $"{unitHeight.ToString("0.###", CultureInfo.InvariantCulture)} / " +
                    $"{rangerHeight.ToString("0.###", CultureInfo.InvariantCulture)} = " +
                    $"{ratio.ToString("0.###", CultureInfo.InvariantCulture)} engine units (raw ratio; no RoN " +
                    "unit-to-metre conversion; not a scale-validation claim)";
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

        var guidePath = Path.Combine(outputDirectory, $"{prefix}-validation-guide.md");
        if (File.Exists(guidePath))
        {
            reporter.Error($"Refusing to overwrite existing guide '{guidePath}'.");
            failures++;
        }
        else
        {
            WriteValidationGuide(guidePath, prefix, captures, lineupSubjects.Count);
            reporter.Info($"Validation guide: {Path.GetFullPath(guidePath)}");
        }

        reporter.Info($"Failed units or captures: {failures}.");
        return failures > 0 ? ExitCheckFailed : 0;
    }

    private static Model? CaptureUnit(
        Game game,
        FileSystem ronFileSystem,
        RonUnitCatalog catalog,
        AssetLoadContext loadContext,
        ITestHarnessReporter reporter,
        string outputDirectory,
        string prefix,
        string unitKey,
        string fileName)
    {
        RonUnitResolveResult resolveResult;
        try
        {
            resolveResult = catalog.ResolveUnit(unitKey);
        }
        catch (InvalidDataException exception)
        {
            reporter.Error($"Unit '{unitKey}' is not in the Rise of Nations catalog: {exception.Message}");
            return null;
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
            return null;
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
            return null;
        }

        if (imported is null)
        {
            reporter.Error($"Rise of Nations import returned null for '{unitKey}' ('{binding.ResolvedModelPath}').");
            return null;
        }

        foreach (var diagnostic in diagnostics.Entries)
        {
            reporter.Info($"[{unitKey}] import {diagnostic.Status} {diagnostic.Reason} {diagnostic.Path}");
        }

        var textureMissing = diagnostics.Entries.Any(entry => entry.Reason == RonModelImporter.TextureMissingReason);
        if (textureMissing || !HasBaseColorTexture(imported))
        {
            reporter.Error($"Unit '{unitKey}' imported untextured (texture_missing or no bound base color); the proof requires textured captures.");
            return null;
        }

        var meshes = imported.SubObjects.Select(subObject => subObject.RenderObject).OfType<ImportedMesh>().ToList();
        var sourceBounds = meshes
            .Select(mesh => mesh.BoundingBox)
            .Aggregate((current, next) => AxisAlignedBoundingBox.CreateMerged(current, next));
        reporter.Info(
            $"[{unitKey}] imported: {meshes.Sum(mesh => mesh.Vertices.Count)} vertices, " +
            $"{meshes.Sum(mesh => mesh.Indices.Count) / 3} triangles, {imported.Skeleton.Bones.Count} bones; " +
            $"XML scale {binding.Scale.ToString(CultureInfo.InvariantCulture)}; " +
            $"source bounds {Describe(sourceBounds)} (raw BH3 units, before the XML scale); " +
            $"texture '{binding.ResolvedTexturePath ?? binding.TexturePath}'.");

        Model model;
        try
        {
            model = ImportedModelMaterializer.MaterializeModel(imported, loadContext);
        }
        catch (Exception exception)
        {
            reporter.Error($"Materialization of '{unitKey}' failed: {exception.GetType().Name}: {exception.Message}");
            return null;
        }

        AxisAlignedBoundingBox renderedBounds;
        try
        {
            renderedBounds = StandaloneModelCapture.ComputeGeometryBounds(game, model, out _);
        }
        catch (Exception exception)
        {
            reporter.Error($"Geometry bounds of '{unitKey}' failed: {exception.GetType().Name}: {exception.Message}");
            return null;
        }

        reporter.Info(
            $"[{unitKey}] rendered bind-pose bounds {Describe(renderedBounds)} (XML scale applied on the root bind).");

        // Fit on the measured rendered bounds: the imported authored box unions bone-local
        // positions from different frames and underestimates the skinned extent, which clips.
        var world = Matrix4x4.CreateRotationZ(CaptureYawRadians);
        var options = new StandaloneCaptureOptions(
            Background: new Mathematics.ColorRgbaF(0.2f, 0.4f, 0.9f, 1f),
            CameraFitBounds: AxisAlignedBoundingBox.Transform(renderedBounds, world));
        var outputPath = Path.Combine(outputDirectory, $"{prefix}-{fileName}.png");
        return CaptureGuarded(
            game,
            model,
            loadContext,
            reporter,
            outputPath,
            new Size(CaptureSize, CaptureSize),
            world,
            options,
            $"ron-bh3-proof-warmup-{prefix}-{fileName}.png")
            ? model
            : null;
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
            $"Common-ground frame: every subject at scale 1, gap {gap.ToString("0.0#", CultureInfo.InvariantCulture)}, " +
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
    /// Places one subject at scale 1: rotate in place by the presentation yaw, then ground the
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
    /// Captures one level side-view comparison: both subjects at scale 1, presented at fixed
    /// side-profile yaws, grounded at the actual world Z = 0, centered on the same camera depth
    /// (Y = 0), and framed by exactly one camera with elevation 0, a narrow 8 degree vertical
    /// field of view, and a long fit distance. Perspective is retained and reported; it is not
    /// orthographic.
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
            $"{unitKey} beside the Ranger, both at scale 1 on the actual world ground Z = 0 at the same " +
            $"camera depth, unit at side-profile yaw {unitYawDegrees.ToString("0", CultureInfo.InvariantCulture)} degrees, " +
            "Ranger at yaw 0; pixel heights are directly comparable; measured heights " +
            $"{unitHeight.ToString("0.###", CultureInfo.InvariantCulture)} / " +
            $"{rangerHeight.ToString("0.###", CultureInfo.InvariantCulture)} = " +
            $"{ratio.ToString("0.###", CultureInfo.InvariantCulture)} engine units (CPU-measured ratio; the image " +
            "shows, not verifies, the ratio; no RoN unit conversion exists)";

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

    private static void ReportRangerScale(ITestHarnessReporter reporter)
    {
        var rangerHeightMeters = W3dLengths.ToMeters(RangerVisibleHeightUnits);
        var unitsPerMeter = rangerHeightMeters / ReferenceHumanHeightMeters;
        reporter.Info(
            $"Ranger engine height {rangerHeightMeters.ToString("0.00##", CultureInfo.InvariantCulture)} m " +
            $"({RangerVisibleHeightUnits.ToString("0.0#", CultureInfo.InvariantCulture)} legacy units through W3dLengths; " +
            $"{unitsPerMeter.ToString("0.00##", CultureInfo.InvariantCulture)} engine units per metre). " +
            "The lineup renders the Ranger and every RoN unit at their own source scale with no " +
            "per-subject scaling; no RoN unit-to-metre conversion is established, so the lineup " +
            "compares raw source magnitudes only.");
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
        int lineupSubjectCount)
    {
        using var writer = new StreamWriter(guidePath);
        writer.WriteLine($"# RoN BH3 proof ({prefix}) - validation guide");
        writer.WriteLine();
        writer.WriteLine("Every capture comes from DiskFileSystem(RON_PATH) -> RonUnitCatalog.ResolveUnit ->");
        writer.WriteLine("RonModelImporter.ImportUnit (XML texture virtual path, XML scale on the root bind) ->");
        writer.WriteLine("ImportedModelMaterializer (textures resolved through the same file system) ->");
        writer.WriteLine("StandaloneModelCapture. No animation, no team colour, provisional Opaque alpha policy:");
        writer.WriteLine("alpha-0 texels show their stored RGB, a known artifact of the provisional policy");
        writer.WriteLine("(deep dive section 2.6). Captures turn a uniform presentation-only yaw of -60 degrees");
        writer.WriteLine("about Z; it never alters scale or relative sizes.");
        writer.WriteLine();
        writer.WriteLine("Scale rules: no per-subject scaling anywhere. The lineup renders every subject at its");
        writer.WriteLine("own source/XML scale on the shared projected ground line. The Generals Ranger is the");
        writer.WriteLine("scale reference only: 14.61 legacy units = 4.45 engine units through W3dLengths");
        writer.WriteLine("(assumes a 1.8 m human). No RoN unit-to-metre conversion is established, so the");
        writer.WriteLine("lineup compares raw source magnitudes; it does not assert RoN-to-Generals scale.");
        writer.WriteLine("Per-model individual views frame each unit alone and are the authoritative look");
        writer.WriteLine("evidence; the Ranger never repeats alongside each model.");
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
        writer.WriteLine("Ranger comparison (*-pair-*-ranger.png): pairwise common-ground frames under one shared");
        writer.WriteLine("camera projection; both subjects at scale 1 with no per-subject scaling or unit conversion.");
        writer.WriteLine("The capture notes record each pair's measured vertical rendered heights in exact engine");
        writer.WriteLine("units and their raw ratio (unit height / Ranger height, both after the unit's XML scale).");
        writer.WriteLine("No RoN unit-to-metre conversion is established, so these ratios describe");
        writer.WriteLine("engine-rendered magnitudes only and do not validate real-world scale; the operator");
        writer.WriteLine("decides any conversion question. The Ranger never appears in individual views.");
        writer.WriteLine();
        writer.WriteLine("Level side comparisons (*-side-*-ranger.png): one shared level camera per pair");
        writer.WriteLine("(elevation 0, orbit +90 degrees, narrow horizontal FOV, long fit distance, 1600x800);");
        writer.WriteLine("each subject stands at the actual world Z = 0, centered on the camera depth, presented");
        writer.WriteLine("at a fixed side-profile yaw (unit yaw in the log, Ranger yaw 0). The projection is");
        writer.WriteLine("perspective; the long distance reduces perspective error but is not orthographic.");
        writer.WriteLine("Pixel heights in these frames are directly comparable; the ratios remain the");
        writer.WriteLine("CPU-measured engine-unit heights, which the images show but do not verify.");
        writer.WriteLine();
        foreach (var (fileName, check) in captures)
        {
            writer.WriteLine($"- `{fileName}`: {check}");
        }
    }
}

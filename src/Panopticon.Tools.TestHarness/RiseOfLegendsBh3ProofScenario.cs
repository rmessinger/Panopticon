using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.RiseOfLegends;
using Panopticon.Content.Loaders;
using Panopticon.Data;
using Panopticon.Graphics;
using Panopticon.IO;
using Panopticon.Mathematics;
using Veldrid;

namespace Panopticon.Tools.TestHarness;

/// <summary>
/// Headless C11b proof: mounts the operator-supplied Rise of Legends install through
/// WarBuilderBigFileSystem (RISE_OF_LEGENDS_PATH), resolves ASSASSIN, ZEKE, and JAGUARKNIGHT
/// through RiseOfLegendsUnitCatalog, imports each textured through RiseOfLegendsModelImporter.ImportUnit
/// (team color baked into the embedded diffuse; normal map bound per its DDS header and tangents
/// pre-generated at import), materializes through ImportedModelMaterializer with a composite file
/// system, and captures the textured bind poses: four fixed yaws per unit, an assassin upper-body
/// closeup series, ZEKE and JAGUARKNIGHT team-color pairs (default red versus blue), plus one
/// level front-view row of all units beside a native Generals Ranger and one level side comparison
/// per unit. No per-subject scaling anywhere; the Ranger appears only in the scale comparisons.
/// Every subject is yawed to its front (the corpus faces +X at identity) so the level camera on
/// +Y sees each front with T-pose arms spread across the screen. No RoL asset is written except
/// the rendered captures.
/// </summary>
public static class RiseOfLegendsBh3ProofScenario
{
    private const int CaptureSize = 1024;
    private const int LineupWidth = 2400;
    private const int LineupHeight = 900;
    private const int SideComparisonWidth = 1600;
    private const int SideComparisonHeight = 800;
    private const float SideFieldOfViewRadians = 0.15f;
    private const float SideFitMargin = 1.15f;

    /// <summary>Vertical share of the rendered bounds the head closeup frames.</summary>
    private const float HeadBandFraction = 0.35f;
    private const string DefaultOutputDirectoryName = "rol-bh3-proof";
    public const string InstallEnvironmentVariable = "RISE_OF_LEGENDS_PATH";
    private const string RangerModelName = "AIRNGR_SKN";

    /// <summary>Presentation-only three-quarter yaw shared by the closeups, team pairs, and lineup.</summary>
    public const float CaptureYawDegrees = -60f;

    /// <summary>
    /// Front-facing yaw for the level frames: the corpus (RoL units and the Ranger) faces +X at
    /// identity, and +90 degrees about Z turns the front toward the level camera on +Y.
    /// </summary>
    public const float FrontYawDegrees = 90f;
    internal const int ExitSetupError = 1;
    internal const int ExitCheckFailed = 5;

    public static readonly (string UnitKey, string FileName)[] Units =
    [
        ("ASSASSIN", "assassin"),
        ("ZEKE", "zeke"),
        ("JAGUARKNIGHT", "jaguarknight"),
    ];

    public static readonly float[] YawDegrees = [0f, 90f, 180f, 270f];

    /// <summary>Blue team color for the ZEKE/JAGUARKNIGHT team-color evidence.</summary>
    public static readonly Vector3 TeamBlueColor = new(0.05f, 0.15f, 0.9f);

    private static readonly Mathematics.ColorRgbaF Background = new(0.2f, 0.4f, 0.9f, 1f);

    public static int Run(GameInstallation installation, TestHarnessConfig config, ITestHarnessReporter reporter)
    {
        var rolRoot = Environment.GetEnvironmentVariable(InstallEnvironmentVariable);
        if (string.IsNullOrEmpty(rolRoot))
        {
            reporter.Error($"Missing {InstallEnvironmentVariable} pointing at a Rise of Legends install (source models).");
            return ExitSetupError;
        }

        if (!Directory.Exists(rolRoot))
        {
            reporter.Error($"Rise of Legends install directory '{rolRoot}' does not exist.");
            return ExitSetupError;
        }

        // Unique versioned prefix per run: an existing capture or guide fails the run instead of
        // being overwritten.
        var prefix = $"rol-c11b-{DateTime.Now:yyyyMMddTHHmmss}";
        var outputDirectory = Path.Combine("artifacts", "proofs", DefaultOutputDirectoryName);
        Directory.CreateDirectory(outputDirectory);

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
            reporter.Error($"Generals Ranger model '{RangerModelName}' not found in the asset store; the scale comparisons need it.");
            return ExitSetupError;
        }

        var captures = new List<(string FileName, string Check)>();
        var materialized = new List<(string UnitKey, string FileName, Model Model)>();
        var boundsByUnit = new Dictionary<string, AxisAlignedBoundingBox>();
        var failures = 0;
        foreach (var (unitKey, fileName) in Units)
        {
            var (model, bounds) = ImportAndMaterialize(game, rolFileSystem, catalog, loadContext, reporter, unitKey);
            if (model is null)
            {
                failures++;
                continue;
            }

            boundsByUnit[unitKey] = bounds;
            materialized.Add((unitKey, fileName, model));
            foreach (var yawDegrees in YawDegrees)
            {
                // Solo closeup without the Ranger, camera fitted to the measured rendered bounds.
                var name = $"{prefix}-{fileName}-yaw{yawDegrees:000}.png";
                failures += CaptureFitted(game, model, loadContext, reporter, outputDirectory, name, new Size(CaptureSize, CaptureSize),
                    Yaw(yawDegrees), AxisAlignedBoundingBox.Transform(bounds, Yaw(yawDegrees)), captures,
                    $"{unitKey} alone at fixed yaw {yawDegrees:000} degrees about Z (presentation only), camera fitted to the measured " +
                    "rendered bounds; textured bind pose, no Ranger");
            }

            if (unitKey == "ASSASSIN")
            {
                // Upper-body closeups: fit box around the top band of the bounds, one per yaw, so
                // the face UVs can be read from whichever view shows the front.
                var bandHeight = (bounds.Max.Z - bounds.Min.Z) * HeadBandFraction;
                var headBox = new AxisAlignedBoundingBox(new Vector3(bounds.Min.X, bounds.Min.Y, bounds.Max.Z - bandHeight), bounds.Max);
                foreach (var yawDegrees in YawDegrees)
                {
                    var name = $"{prefix}-assassin-head-yaw{yawDegrees:000}.png";
                    failures += CaptureFitted(game, model, loadContext, reporter, outputDirectory, name, new Size(CaptureSize, CaptureSize),
                        Yaw(yawDegrees), AxisAlignedBoundingBox.Transform(headBox, Yaw(yawDegrees)), captures,
                        $"assassin upper-body/head closeup at yaw {yawDegrees:000} degrees, camera fitted to the top {HeadBandFraction:0.00} " +
                        "of the measured rendered bounds; read the face UV mapping from the front view");
                }
            }
        }

        // Team-color evidence: ZEKE and JAGUARKNIGHT again with the blue team color at the shared
        // three-quarter yaw; no Ranger, no per-subject scaling.
        foreach (var (unitKey, fileName, model) in materialized)
        {
            if (unitKey is not ("ZEKE" or "JAGUARKNIGHT"))
            {
                continue;
            }

            var blueModel = TeamBlueModel(rolFileSystem, catalog, loadContext, reporter, unitKey, ref failures);
            var world = Yaw(CaptureYawDegrees);
            var variants = new List<(string Label, Model Model)> { ("red", model) };
            if (blueModel is not null)
            {
                variants.Add(("blue", blueModel));
            }

            foreach (var (label, teamModel) in variants)
            {
                var name = $"{prefix}-{fileName}-team-{label}.png";
                var teamBounds = MeasuredBounds(game, teamModel, reporter, $"{unitKey} team {label}");
                if (teamBounds is null)
                {
                    failures++;
                    continue;
                }

                failures += CaptureFitted(game, teamModel, loadContext, reporter, outputDirectory, name, new Size(CaptureSize, CaptureSize),
                    world, AxisAlignedBoundingBox.Transform(teamBounds.Value, world), captures,
                    $"{unitKey} alone at the shared three-quarter yaw {CaptureYawDegrees:0} degrees with the " +
                    (label == "red" ? "default" : $"blue ({TeamBlueColor.X}, {TeamBlueColor.Y}, {TeamBlueColor.Z})") +
                    " team color baked into the embedded diffuse; compare the red and blue masks; no Ranger");
            }
        }

        failures += CaptureRangerComparisons(game, ranger, materialized, boundsByUnit, loadContext, reporter, outputDirectory, prefix, captures);

        var guidePath = Path.Combine(outputDirectory, $"{prefix}-validation-guide.md");
        if (File.Exists(guidePath))
        {
            reporter.Error($"Refusing to overwrite existing guide '{guidePath}'.");
            failures++;
        }
        else
        {
            WriteValidationGuide(guidePath, prefix, captures, materialized.Count);
            reporter.Info($"Validation guide: {Path.GetFullPath(guidePath)}");
        }

        reporter.Info($"Failed units or captures: {failures}.");
        return failures > 0 ? ExitCheckFailed : 0;
    }

    /// <summary>
    /// The only captures where the Ranger appears: one level front-view row of every captured unit
    /// beside it, then one level side comparison per unit. Both are grounded shared-camera rows
    /// spaced by measured on-screen widths, so subjects cannot overlap.
    /// </summary>
    private static int CaptureRangerComparisons(
        Game game, Model ranger, List<(string UnitKey, string FileName, Model Model)> materialized,
        Dictionary<string, AxisAlignedBoundingBox> boundsByUnit, AssetLoadContext loadContext,
        ITestHarnessReporter reporter, string outputDirectory, string prefix, List<(string FileName, string Check)> captures)
    {
        var rangerBounds = MeasuredBounds(game, ranger, reporter, RangerModelName);
        if (rangerBounds is null)
        {
            return 1;
        }

        var rangerHeight = rangerBounds.Value.Max.Z - rangerBounds.Value.Min.Z;
        reporter.Info(
            $"Ranger '{RangerModelName}' measured rendered bounds {Describe(rangerBounds.Value)} (height " +
            $"{rangerHeight:0.###} engine units at its native asset scale).");
        var failures = 0;
        foreach (var (unitKey, fileName, model) in materialized)
        {
            var bounds = boundsByUnit[unitKey];
            var height = bounds.Max.Z - bounds.Min.Z;
            reporter.Info(
                $"[{unitKey}] rendered height {height:0.###} / Ranger {rangerHeight:0.###} = {height / rangerHeight:0.###} (horizontal " +
                $"extents {bounds.Max.X - bounds.Min.X:0.###} / {rangerBounds.Value.Max.X - rangerBounds.Value.Min.X:0.###} engine units; " +
                "rendered extents at the importer calibration x XML scale, no per-subject scaling).");
        }

        if (materialized.Count > 0)
        {
            // One level front-view row of everything: Ranger first, then the units in plan order.
            var row = new List<(Model Model, string Label)> { (ranger, RangerModelName) };
            row.AddRange(materialized.Select(entry => (entry.Model, entry.UnitKey)));
            var lineupPath = Path.Combine(outputDirectory, $"{prefix}-lineup.png");
            var lineupCheck =
                "one level front-view row (elevation 0, shared camera, perspective): Ranger, Assassin, Zeke, and Jaguar Knight " +
                "each at its bind-carried importer scale (no per-subject scaling), all yawed to their fronts, grounded at world " +
                "Z = 0 on the projected ground line, spaced by measured on-screen widths plus a gap so no subject overlaps";
            if (CaptureLevelRow(game, row, loadContext, reporter, lineupPath, LineupWidth, LineupHeight, lineupCheck))
            {
                captures.Add(($"{prefix}-lineup.png", lineupCheck));
            }
            else
            {
                failures++;
            }
        }

        foreach (var (unitKey, fileName, model) in materialized)
        {
            var sidePath = Path.Combine(outputDirectory, $"{prefix}-side-{fileName}-ranger.png");
            var sideCheck =
                "level front-view common-ground comparison under one shared camera (elevation 0, orbit +90 degrees, narrow field, " +
                "long fit distance in the log): " +
                $"{unitKey} beside the Ranger at their bind-carried importer scales (no per-subject scaling), each yawed to its " +
                "front so T-pose arms spread across the screen, grounded at the actual world ground Z = 0 at the same camera " +
                "depth, spaced by measured on-screen widths; pixel heights are directly comparable; measured heights " +
                $"{boundsByUnit[unitKey].Max.Z - boundsByUnit[unitKey].Min.Z:0.###} / {rangerHeight:0.###} = " +
                $"{(boundsByUnit[unitKey].Max.Z - boundsByUnit[unitKey].Min.Z) / rangerHeight:0.###} engine units (CPU-measured " +
                "ratio; the image shows, not verifies, the ratio)";
            if (CaptureLevelRow(game, [(model, unitKey), (ranger, RangerModelName)], loadContext, reporter, sidePath,
                    SideComparisonWidth, SideComparisonHeight, sideCheck))
            {
                captures.Add(($"{prefix}-side-{fileName}-ranger.png", sideCheck));
            }
            else
            {
                failures++;
            }
        }

        return failures;
    }

    private static (Model? Model, AxisAlignedBoundingBox Bounds) ImportAndMaterialize(
        Game game, FileSystem rolFileSystem, RiseOfLegendsUnitCatalog catalog, AssetLoadContext loadContext,
        ITestHarnessReporter reporter, string unitKey)
    {
        RiseOfLegendsUnitResolveResult resolveResult;
        try
        {
            resolveResult = catalog.ResolveUnit(unitKey);
        }
        catch (InvalidDataException exception)
        {
            reporter.Error($"Unit '{unitKey}' is not in the Rise of Legends catalog: {exception.Message}");
            return (null, default);
        }

        void Report(ExternalImportDiagnostics source, string stage)
        {
            foreach (var diagnostic in source.Entries)
            {
                reporter.Info(
                    $"[{unitKey}] {stage} {diagnostic.Status} {diagnostic.Reason} {diagnostic.Path}" +
                    (diagnostic.Slot is null ? string.Empty : $" slot {diagnostic.Slot}"));
            }
        }

        Report(resolveResult.Diagnostics, "resolve");
        var binding = resolveResult.Binding;
        if (binding is null)
        {
            reporter.Error($"Unit '{unitKey}' has no usable model binding (asset_missing or malformed XML row).");
            return (null, default);
        }

        var diagnostics = new ExternalImportDiagnostics();
        ImportedModel? imported;
        try
        {
            imported = new RiseOfLegendsModelImporter(diagnostics).ImportUnit(binding, new AssetImportContext(rolFileSystem, language: null));
        }
        catch (Exception exception) when (exception is NotSupportedException or IOException or InvalidOperationException or ArgumentException)
        {
            reporter.Error($"Import of '{unitKey}' failed: {exception.Message}");
            return (null, default);
        }

        if (imported is null)
        {
            reporter.Error($"Rise of Legends import returned null for '{unitKey}' ('{binding.ModelPath}').");
            return (null, default);
        }

        Report(diagnostics, "import");
        var meshes = imported.SubObjects.Select(subObject => subObject.RenderObject).OfType<ImportedMesh>().ToList();
        if (!meshes.Any(mesh => mesh.Materials.Any(material => material.PbrMetallicRoughness?.BaseColorTexture is not null)))
        {
            reporter.Error($"Unit '{unitKey}' imported without a base color; the proof requires textured captures.");
            return (null, default);
        }

        var sourceBounds = meshes.Select(mesh => mesh.BoundingBox)
            .Aggregate((current, next) => AxisAlignedBoundingBox.CreateMerged(current, next));
        reporter.Info(
            $"[{unitKey}] imported: {meshes.Sum(mesh => mesh.Vertices.Count)} vertices, {meshes.Sum(mesh => mesh.Indices.Count) / 3} triangles, " +
            $"{imported.Skeleton.Bones.Count} bones; XML scale {binding.Scale:0.######} with the importer's LegendsToEngineScale " +
            $"{RiseOfLegendsModelImporter.LegendsToEngineScale:0.######} on the root bind scale and translation; source bounds " +
            $"{Describe(sourceBounds)} (raw BH3 units).");
        Model model;
        try
        {
            model = ImportedModelMaterializer.MaterializeModel(imported, loadContext);
        }
        catch (Exception exception)
        {
            reporter.Error($"Materialization of '{unitKey}' failed: {exception.GetType().Name}: {exception.Message}");
            return (null, default);
        }

        var renderedBounds = MeasuredBounds(game, model, reporter, unitKey);
        if (renderedBounds is null)
        {
            return (null, default);
        }

        reporter.Info($"[{unitKey}] rendered bind-pose bounds {Describe(renderedBounds.Value)}.");
        return (model, renderedBounds.Value);
    }

    /// <summary>Re-imports one unit with the blue team color baked into the embedded diffuse.</summary>
    private static Model? TeamBlueModel(
        FileSystem rolFileSystem, RiseOfLegendsUnitCatalog catalog, AssetLoadContext loadContext, ITestHarnessReporter reporter,
        string unitKey, ref int failures)
    {
        try
        {
            var binding = catalog.ResolveUnit(unitKey).Binding;
            if (binding is null)
            {
                return null;
            }

            var imported = new RiseOfLegendsModelImporter(new ExternalImportDiagnostics(), TeamBlueColor)
                .ImportUnit(binding, new AssetImportContext(rolFileSystem, language: null));
            var textured = imported?.SubObjects
                .Select(subObject => subObject.RenderObject)
                .OfType<ImportedMesh>()
                .Any(mesh => mesh.Materials.Any(m => m.PbrMetallicRoughness?.BaseColorTexture is not null));
            if (imported is null || textured != true)
            {
                reporter.Error($"[{unitKey}] blue team import produced no textured model.");
                failures++;
                return null;
            }

            return ImportedModelMaterializer.MaterializeModel(imported, loadContext);
        }
        catch (Exception exception)
        {
            reporter.Error($"[{unitKey}] blue team import failed: {exception.GetType().Name}: {exception.Message}");
            failures++;
            return null;
        }
    }

    /// <summary>Measured rendered geometry bounds, or null with an error after a failure.</summary>
    private static AxisAlignedBoundingBox? MeasuredBounds(Game game, Model model, ITestHarnessReporter reporter, string label)
    {
        try
        {
            return StandaloneModelCapture.ComputeGeometryBounds(game, model, out _);
        }
        catch (Exception exception)
        {
            reporter.Error($"Geometry bounds of '{label}' failed: {exception.GetType().Name}: {exception.Message}");
            return null;
        }
    }

    /// <summary>
    /// One shared level-camera row: every subject presented at its front yaw, grounded at world
    /// Z = 0, centered on the camera depth (Y = 0), and spaced along X by the measured on-screen
    /// widths plus a gap, under exactly one camera (elevation 0, orbit +90 degrees, narrow
    /// horizontal FOV, long fit distance; perspective, not orthographic). Spacing uses measured
    /// rendered extents, so subjects cannot overlap.
    /// </summary>
    private static bool CaptureLevelRow(
        Game game, List<(Model Model, string Label)> subjects, AssetLoadContext loadContext, ITestHarnessReporter reporter,
        string outputPath, int width, int height, string check)
    {
        if (File.Exists(outputPath))
        {
            reporter.Error($"Refusing to overwrite existing capture '{outputPath}'.");
            return false;
        }

        var yaw = Yaw(FrontYawDegrees);
        var gap = 0f;
        var measured = new List<(Model Model, string Label, AxisAlignedBoundingBox Bounds, AxisAlignedBoundingBox Rotated)>();
        foreach (var (model, label) in subjects)
        {
            var bounds = MeasuredBounds(game, model, reporter, label);
            if (bounds is null)
            {
                return false;
            }

            var rotated = AxisAlignedBoundingBox.Transform(bounds.Value, yaw);
            measured.Add((model, label, bounds.Value, rotated));
            gap = MathF.Max(gap, 0.25f * (rotated.Max.Z - rotated.Min.Z));
        }

        // Screen-right is -X for the +Y camera, so place the first subject at the largest X to make
        // the frame read left to right in row order.
        var totalExtent = measured.Sum(entry => entry.Rotated.Max.X - entry.Rotated.Min.X) + (gap * (measured.Count - 1));
        var cursor = totalExtent;
        var captureSubjects = new List<(Model Model, Matrix4x4 WorldMatrix, Action<ModelInstance>? ConfigureInstance)>();
        AxisAlignedBoundingBox? fitBounds = null;
        foreach (var (model, label, bounds, rotated) in measured)
        {
            var extent = rotated.Max.X - rotated.Min.X;
            var world = yaw * StandaloneModelCapture.GroundTransform(rotated, 1f, cursor - extent / 2f);
            var transformed = AxisAlignedBoundingBox.Transform(bounds, world);
            fitBounds = fitBounds is null ? transformed : AxisAlignedBoundingBox.CreateMerged(fitBounds.Value, transformed);
            captureSubjects.Add((model, world, null));
            cursor -= extent + gap;
        }

        // One fit for the whole row; Panopticon Camera.FieldOfView is horizontal (vertical = horizontal / aspect).
        var aspect = width / (float)height;
        var tanHalfFieldOfView = MathF.Tan(SideFieldOfViewRadians / 2f);
        var distance = SideFitMargin * MathF.Max(
            (fitBounds!.Value.Max.X - fitBounds.Value.Min.X) / 2f / tanHalfFieldOfView,
            (fitBounds.Value.Max.Z - fitBounds.Value.Min.Z) / 2f * aspect / tanHalfFieldOfView);
        var camera = new StandaloneCaptureCamera(MathF.PI / 2f, 0f, distance, SideFieldOfViewRadians);
        reporter.Info(
            $"Level row '{Path.GetFileName(outputPath)}': order {string.Join(", ", measured.Select(entry => entry.Label))}, " +
            $"all yaw {FrontYawDegrees:0} degrees (front to the +Y camera), gap {gap:0.0#}, camera elevation 0, orbit +90 degrees, " +
            $"distance {distance:0.###} engine units, horizontal FOV {SideFieldOfViewRadians * 180f / MathF.PI:0.#} degrees, " +
            $"viewport {width}x{height}; union bounds {Describe(fitBounds.Value)}.");
        var options = new StandaloneCaptureOptions(Background: Background, Camera: camera, CameraFitBounds: fitBounds.Value, GroundComparison: true);
        try
        {
            StandaloneModelCapture.Capture(game, captureSubjects, loadContext, outputPath, new Size(width, height), options: options);
        }
        catch (Exception exception)
        {
            reporter.Error($"Level row capture '{outputPath}' failed: {exception.GetType().Name}: {exception.Message}");
            return false;
        }

        if (!File.Exists(outputPath) || new FileInfo(outputPath).Length == 0)
        {
            reporter.Error($"Level row capture '{outputPath}' was not written.");
            return false;
        }

        reporter.Info($"Captured {outputPath}");
        return true;
    }

    /// <summary>Warm-up capture then the real one; refuses to overwrite an existing file.</summary>
    private static int CaptureFitted(
        Game game, Model model, AssetLoadContext loadContext, ITestHarnessReporter reporter, string outputDirectory, string name,
        Size size, Matrix4x4 world, AxisAlignedBoundingBox fitBounds, List<(string FileName, string Check)> captures, string check)
    {
        var outputPath = Path.Combine(outputDirectory, name);
        if (File.Exists(outputPath))
        {
            reporter.Error($"Refusing to overwrite existing capture '{outputPath}'.");
            return 1;
        }

        var options = new StandaloneCaptureOptions(Background: Background, CameraFitBounds: fitBounds);
        try
        {
            StandaloneModelCapture.Capture(game, model, loadContext, Path.Combine(Path.GetTempPath(), name), size, worldMatrix: world, options: options);
            StandaloneModelCapture.Capture(game, model, loadContext, outputPath, size, worldMatrix: world, options: options);
        }
        catch (Exception exception)
        {
            reporter.Error($"Capture '{outputPath}' failed: {exception.GetType().Name}: {exception.Message}");
            return 1;
        }

        if (!File.Exists(outputPath) || new FileInfo(outputPath).Length == 0)
        {
            reporter.Error($"Capture '{outputPath}' was not written.");
            return 1;
        }

        reporter.Info($"Captured {outputPath}");
        captures.Add((name, check));
        return 0;
    }

    private static Matrix4x4 Yaw(float degrees) => Matrix4x4.CreateRotationZ(degrees * MathF.PI / 180f);

    private static string Describe(in AxisAlignedBoundingBox bounds)
    {
        return $"min ({bounds.Min.X:0.###}, {bounds.Min.Y:0.###}, {bounds.Min.Z:0.###}), size " +
            $"({bounds.Max.X - bounds.Min.X:0.###}, {bounds.Max.Y - bounds.Min.Y:0.###}, {bounds.Max.Z - bounds.Min.Z:0.###})";
    }

    private static void WriteValidationGuide(
        string guidePath, string prefix, List<(string FileName, string Check)> captures, int lineupSubjectCount)
    {
        using var writer = new StreamWriter(guidePath);
        writer.WriteLine($"# Rise of Legends BH3 proof ({prefix}) - validation guide");
        writer.WriteLine();
        writer.WriteLine("Every capture comes from WarBuilderBigFileSystem(RISE_OF_LEGENDS_PATH) -> RiseOfLegendsUnitCatalog.ResolveUnit ->");
        writer.WriteLine("RiseOfLegendsModelImporter.ImportUnit (team color baked into the embedded diffuse per the game's");
        writer.WriteLine("unitdot3teamcolor shader; normal map bound per its DDS header with tangents pre-generated at import; root");
        writer.WriteLine("bind carries LegendsToEngineScale x the XML scale) -> ImportedModelMaterializer (composite file system) ->");
        writer.WriteLine("StandaloneModelCapture. Bind pose, no animation. Yaws are presentation-only. Scale rules: no per-subject");
        writer.WriteLine("scaling anywhere; the provisional LegendsToEngineScale x XML scale lives on the root bind. The level frames");
        writer.WriteLine("yaw every subject (Ranger included) to its front so arms spread across the screen; the level row is spaced");
        writer.WriteLine("by measured on-screen widths so nothing overlaps. Log ratios are CPU-measured engine-unit extents, not a");
        writer.WriteLine("metre conversion.");
        writer.WriteLine();
        writer.WriteLine("Lineup subjects captured: {0} of 3 RoL units plus the Ranger.", lineupSubjectCount);
        writer.WriteLine();
        foreach (var (fileName, check) in captures)
        {
            writer.WriteLine($"- `{fileName}`: {check}");
        }
    }
}

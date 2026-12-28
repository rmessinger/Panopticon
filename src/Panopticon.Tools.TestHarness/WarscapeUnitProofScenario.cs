using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.Warscape;
using Panopticon.Content.Loaders;
using Panopticon.Data;
using Panopticon.Graphics;
using Panopticon.IO;
using Panopticon.Mathematics;
using Panopticon.Settings;
using Veldrid;

namespace Panopticon.Tools.TestHarness;

/// <summary>
/// Bind-pose, textured proof of the EMPIRE weighted soldier and horse. Runs inside the EMPIRE topic of
/// <see cref="WarscapeStaticProofScenario"/>. Each topic runs in a fresh <see cref="Game"/>. The meshes keep one part
/// per body slot (the first in file order); the other variants are dropped from the proof only.
/// </summary>
internal static class WarscapeUnitProofScenario
{
    internal const string SoldierUnit = "euro_line_infantry";
    internal const string HorsePath = "unitmodels/horse/horse_a_base_lod1.variant_weighted_mesh";
    internal const string RangerModelName = "AIRNGR_SKN";

    private const int CaptureSide = 1024;
    private const float CloseFov = 0.45f;
    private const float LongLensFov = 0.05f;
    private const float FramingDistanceFactor = 2.2f;
    private const float PairFramingMargin = 1.25f;
    private const float PairGapFactor = 0.25f;
    private const float OriginFeetToleranceMetres = 0.05f;
    private const float QuarterTurn = MathF.PI / 2f;
    private const int SilhouetteTolerance = 8;
    private const byte GroundGray = 230;

    /// <summary>Runs every unit topic. Returns the number of failed checks.</summary>
    internal static int Run(
        GameInstallation installation,
        TestHarnessConfig config,
        ITestHarnessReporter reporter,
        string dataDirectory,
        string outputDirectory,
        string stamp,
        float metreCalibration)
    {
        var run = new UnitProofRun(installation, config, reporter, dataDirectory, outputDirectory, stamp, metreCalibration);
        int failures = 0;
        failures += RunInfantry(run);
        failures += RunScalePair(run);
        failures += RunHorse(run);
        return failures;
    }

    private static int RunInfantry(UnitProofRun run)
    {
        using var session = new Session(run);
        ITestHarnessReporter reporter = run.Reporter;
        ImportedModel source = new WarscapeUnitModelLoader(session.Files, WarscapeTitle.Empire, session.Diagnostics)
            .LoadSoldier(SoldierUnit);
        Built soldier = Build(session, source, "infantry", SoldierSlot, reporter);
        int failures = CheckTextures(soldier, "infantry", session, reporter);

        // Single-subject views ground the feet on the ground line, centred on the origin.
        Matrix4x4 world = StandaloneModelCapture.GroundTransform(soldier.Bounds, run.MetreCalibration, 0f);
        AxisAlignedBoundingBox fit = AxisAlignedBoundingBox.Transform(soldier.Bounds, world);
        failures += CaptureSingle(session, run, soldier, world, fit, "infantry-front", 0f, 0f, CloseFov) ? 0 : 1;
        failures += CaptureSingle(session, run, soldier, world, fit, "infantry-side", QuarterTurn, 0f, CloseFov) ? 0 : 1;

        // Handedness: the cross-belt runs over one shoulder to the opposite hip. The source check compares the Y sign of
        // its highest and lowest vertices (engine space, +Y = character left) with the render from the front.
        if (!soldier.SlotPositions.TryGetValue("crossbelt", out Vector3[]? belt))
        {
            run.Reporter.Error("infantry close-up: no crossbelt part was kept.");
            return failures + 1;
        }

        AxisAlignedBoundingBox beltBounds = AxisAlignedBoundingBox.CreateFromPoints(belt);
        float zHigh = Quantile(belt.Select(p => p.Z).ToArray(), 0.8f);
        float zLow = Quantile(belt.Select(p => p.Z).ToArray(), 0.2f);
        float yHigh = belt.Where(p => p.Z >= zHigh).Average(p => p.Y);
        float yLow = belt.Where(p => p.Z <= zLow).Average(p => p.Y);
        run.Reporter.Info(
            $"infantry handedness (source): cross-belt bounds {Fmt(beltBounds.Min)}..{Fmt(beltBounds.Max)} m; top 20% by Z (Z >= {Fmt(zHigh)}) mean Y {Fmt(yHigh)} m; " +
            $"bottom 20% (Z <= {Fmt(zLow)}) mean Y {Fmt(yLow)} m. Shoulder on the {(yHigh > 0f ? "character left (+Y)" : "character right (-Y)")}, hip on the {(yLow > 0f ? "character left (+Y)" : "character right (-Y)")}.");

        // Front orbit: the whole diagonal is visible, and screen right is character left (+Y).
        AxisAlignedBoundingBox beltFit = AxisAlignedBoundingBox.Transform(beltBounds, world);
        failures += CaptureSingle(session, run, soldier, world, beltFit, "infantry-closeup-crossbelt", 0f, 0.05f, CloseFov) ? 0 : 1;
        return failures;
    }

    private static float Quantile(float[] values, float fraction)
    {
        Array.Sort(values);
        return values[(int)MathF.Floor(fraction * (values.Length - 1))];
    }

    private static int RunScalePair(UnitProofRun run)
    {
        using var session = new Session(run);
        ITestHarnessReporter reporter = run.Reporter;
        Model? ranger = session.Game.AssetStore.Models.GetByName(RangerModelName);
        if (ranger is null)
        {
            reporter.Error($"scale pair: Generals Ranger model '{RangerModelName}' not found.");
            return 1;
        }

        ImportedModel source = new WarscapeUnitModelLoader(session.Files, WarscapeTitle.Empire, session.Diagnostics)
            .LoadSoldier(SoldierUnit);
        Built soldier = Build(session, source, "scale", SoldierSlot, reporter);
        int failures = CheckTextures(soldier, "scale", session, reporter);

        AxisAlignedBoundingBox rangerBounds = StandaloneModelCapture.ComputeGeometryBounds(session.Game, ranger, out _);
        float rangerHeight = rangerBounds.Max.Z - rangerBounds.Min.Z;

        // Placement is by model origin (model-space 0,0,0) only: no Z shift from bounds. Both origins sit on the ground
        // line Z 0 at X 0, so both are the same distance from the camera and differ only laterally. The soldier origin is
        // at Y 0; the Ranger stands on the -Y side (screen left from the orbit-0 camera), one gap clear of the soldier's
        // -Y extent.
        Matrix4x4 soldierWorld = Matrix4x4.CreateScale(run.MetreCalibration);
        AxisAlignedBoundingBox soldierWorldBounds = AxisAlignedBoundingBox.Transform(soldier.Bounds, soldierWorld);
        float gap = rangerHeight * PairGapFactor;
        float rangerShift = soldierWorldBounds.Min.Y - gap - rangerBounds.Max.Y;
        Matrix4x4 rangerWorld = Matrix4x4.CreateTranslation(0f, rangerShift, 0f);
        AxisAlignedBoundingBox rangerWorldBounds = AxisAlignedBoundingBox.Transform(rangerBounds, rangerWorld);

        // Each lowest vertex relative to its origin, in source metres. A gap beyond the tolerance means the origin is not
        // at the feet, and the proof stops rather than placing a model in the ground or in the air.
        reporter.Info(
            $"scale pair: soldier model origin {Fmt(Vector3.Zero)} m; lowest vertex Z {Fmt(soldier.Bounds.Min.Z)} m relative to origin (source), " +
            $"world {Fmt(soldierWorldBounds.Min.Z)} m.");
        reporter.Info(
            $"scale pair: Ranger '{RangerModelName}' model origin {Fmt(Vector3.Zero)} m; lowest vertex Z {Fmt(rangerBounds.Min.Z)} m relative to origin (scale 1), " +
            $"world {Fmt(rangerWorldBounds.Min.Z)} m; lateral shift {Fmt(rangerShift)} m.");
        if (MathF.Abs(soldier.Bounds.Min.Z) > OriginFeetToleranceMetres || MathF.Abs(rangerBounds.Min.Z) > OriginFeetToleranceMetres)
        {
            reporter.Error($"scale pair: a model origin is not at its feet (tolerance {Fmt(OriginFeetToleranceMetres)} m); stopped.");
            return failures + 1;
        }

        AxisAlignedBoundingBox fit = AxisAlignedBoundingBox.CreateMerged(soldierWorldBounds, rangerWorldBounds);
        float span = MathF.Max(fit.Max.Z - fit.Min.Z, fit.Max.Y - fit.Min.Y) * PairFramingMargin / 2f;
        float distance = span / MathF.Tan(LongLensFov / 2f);

        reporter.Info($"scale pair: Ranger '{RangerModelName}' height {Fmt(rangerHeight)} m at scale 1.");
        reporter.Info($"scale pair: soldier world height {Fmt(soldierWorldBounds.Max.Z - soldierWorldBounds.Min.Z)} m (source {Fmt(soldier.Bounds.Max.Z - soldier.Bounds.Min.Z)} m x metre calibration {run.MetreCalibration:0.0000}, inferred); Ranger world height {Fmt(rangerHeight)} m; long lens {LongLensFov:0.00} rad, distance {Fmt(distance)} m.");

        var camera = new StandaloneCaptureCamera(0f, 0f, distance, LongLensFov);
        var points = new List<Vector3>();
        points.AddRange(soldier.Positions.Select(p => Vector3.Transform(p, soldierWorld)));
        points.AddRange(Corners(rangerBounds).Select(p => Vector3.Transform(p, rangerWorld)));
        ThreeKingdomsSquadProof.NearPlaneCheck near = ThreeKingdomsSquadProof.ComputeNearPlane(fit, camera, points, run.MetreCalibration);
        reporter.Info(ThreeKingdomsSquadProof.DescribeNearPlane("scale pair", near));
        if (!near.InFront || !near.StepWithinLimit)
        {
            reporter.Error("scale pair: near plane check failed.");
            return failures + 1;
        }

        string path = OutputPath(run, "empire-infantry-scale-beside-generals-ranger");
        if (!Reserve(path, reporter))
        {
            return failures + 1;
        }

        var subjects = new List<(Model Model, Matrix4x4 WorldMatrix, Action<ModelInstance>? ConfigureInstance)>
        {
            (soldier.Model, soldierWorld, null),
            (ranger, rangerWorld, null),
        };
        var options = Options(camera, fit, near.Near, groundComparison: true);
        var size = new Size(CaptureSide, CaptureSide);
        string warmUp = WarmUpPath(path);
        StandaloneModelCapture.Capture(session.Game, subjects, session.Context, warmUp, size, options);
        StandaloneModelCapture.Capture(session.Game, subjects, session.Context, path, size, options);
        File.Delete(warmUp);

        var soldierScreen = soldier.Positions.Select(p => Project(Vector3.Transform(p, soldierWorld), camera, fit)).ToArray();
        var rangerScreen = Corners(rangerBounds).Select(p => Project(Vector3.Transform(p, rangerWorld), camera, fit)).ToArray();
        float groundPredicted = Project(Vector3.Zero, camera, fit).Y;
        reporter.Info($"scale pair: ground line predicted row {groundPredicted:0.0} from projection of the origin.");
        var measured = MeasurePair(path, soldierScreen, rangerScreen, reporter);
        float worldRatio = (soldierWorldBounds.Max.Z - soldierWorldBounds.Min.Z) / rangerHeight;
        reporter.Info(
            $"scale pair: world height ratio soldier/Ranger {worldRatio:0.0000}; measured pixel ratio {(measured.Soldier / (float)measured.Ranger):0.0000} " +
            $"({measured.Soldier} px / {measured.Ranger} px); projected vertex extent soldier {PixelExtent(soldierScreen):0.0} px, Ranger bounds corners {PixelExtent(rangerScreen):0.0} px (upper bound).");
        reporter.Info($"Captured {path}");
        return failures;
    }

    private static int RunHorse(UnitProofRun run)
    {
        using var session = new Session(run);
        ITestHarnessReporter reporter = run.Reporter;
        ImportedModel? source = new WarscapeWeightedModelImporter(session.Diagnostics).ImportModel(HorsePath, session.ImportContext);
        if (source is null)
        {
            reporter.Error($"horse: '{HorsePath}' is not in the packs.");
            return 1;
        }

        Built horse = Build(session, source, "horse", HorseSlot, reporter);
        int failures = CheckTextures(horse, "horse", session, reporter);
        Matrix4x4 world = StandaloneModelCapture.GroundTransform(horse.Bounds, run.MetreCalibration, 0f);
        AxisAlignedBoundingBox fit = AxisAlignedBoundingBox.Transform(horse.Bounds, world);
        failures += CaptureSingle(session, run, horse, world, fit, "horse-side", QuarterTurn, 0f, CloseFov) ? 0 : 1;
        return failures;
    }

    // ---- part selection -------------------------------------------------------------------------------------------

    /// <summary>Body slot of an infantry part, or null to drop it. Slots are fixed before any capture.</summary>
    private static string? SoldierSlot(string part)
    {
        return Slot(part, ("head", "head"), ("hat", "hat"), ("body", "body"), ("arm", "arms"), ("leg", "legs"), ("hand", "hands"), ("crossbelt", "crossbelt"));
    }

    private static string? HorseSlot(string part)
    {
        return Slot(part, ("saddle", "saddle"), ("stirrup", "stirrups"), ("hat", "hat"), ("head", "head"), ("body", "body"));
    }

    private static string? Slot(string part, params (string Keyword, string Slot)[] rules)
    {
        foreach ((string keyword, string slot) in rules)
        {
            if (part.Contains(keyword, StringComparison.OrdinalIgnoreCase))
            {
                return slot;
            }
        }

        return null;
    }

    /// <summary>Keeps the first part of each slot in file order and drops the rest, logging each decision.</summary>
    private static ImportedModel KeepOnePerSlot(ImportedModel source, string label, Func<string, string?> slotOf, ITestHarnessReporter reporter)
    {
        var kept = new List<ImportedSubObject>();
        var taken = new HashSet<string>(StringComparer.Ordinal);
        foreach (ImportedSubObject part in source.SubObjects)
        {
            string? slot = slotOf(part.DisplayName);
            if (slot is null)
            {
                reporter.Info($"{label}: dropped '{part.DisplayName}' (no body slot).");
            }
            else if (taken.Add(slot))
            {
                kept.Add(part);
                reporter.Info($"{label}: kept '{part.DisplayName}' for slot '{slot}'.");
            }
            else
            {
                reporter.Info($"{label}: dropped '{part.DisplayName}' (slot '{slot}' already filled).");
            }
        }

        if (kept.Count == 0)
        {
            throw new InvalidDataException($"{label}: no part matched a body slot; parts were {string.Join(", ", source.SubObjects.Select(part => part.DisplayName))}.");
        }

        return new ImportedModel(source.Name, source.Skeleton, kept, source.SkeletonOrigin, source.EnabledFeatureGates, source.AnimationUnsupportedReason);
    }

    // ---- build and checks -----------------------------------------------------------------------------------------

    private static Built Build(Session session, ImportedModel source, string label, Func<string, string?> slotOf, ITestHarnessReporter reporter)
    {
        ImportedModel kept = KeepOnePerSlot(source, label, slotOf, reporter);
        var meshes = kept.SubObjects.Select(part => part.RenderObject).OfType<ImportedMesh>().ToList();
        var positions = meshes.SelectMany(mesh => mesh.Vertices.Select(vertex => vertex.Position)).ToArray();
        AxisAlignedBoundingBox bounds = AxisAlignedBoundingBox.CreateFromPoints(positions);

        float weightMin = float.MaxValue;
        float weightMax = float.MinValue;
        foreach (ImportedVertex vertex in meshes.SelectMany(mesh => mesh.Vertices))
        {
            float sum = vertex.BoneWeight0 + vertex.BoneWeight1 + vertex.BoneWeight2 + vertex.BoneWeight3;
            weightMin = MathF.Min(weightMin, sum);
            weightMax = MathF.Max(weightMax, sum);
        }

        var slotPositions = new Dictionary<string, Vector3[]>(StringComparer.Ordinal);
        foreach (ImportedSubObject part in kept.SubObjects)
        {
            slotPositions[slotOf(part.DisplayName)!] = ((ImportedMesh)part.RenderObject).Vertices.Select(vertex => vertex.Position).ToArray();
        }

        Model model = ImportedModelMaterializer.MaterializeModel(kept, session.Context);
        // The imported vertices are in model space, so the model origin is (0,0,0).
        Vector3 origin = Vector3.Zero;
        reporter.Info(
            $"{label}: kept {kept.SubObjects.Count} of {source.SubObjects.Count} parts; per-vertex weight sum min {weightMin:0.0000} max {weightMax:0.0000} " +
            $"over {positions.Length} vertices; bounds {Fmt(bounds.Min)}..{Fmt(bounds.Max)} m; model origin {Fmt(origin)} m.");
        return new Built(kept, model, bounds, origin, positions, slotPositions);
    }

    private static int CheckTextures(Built built, string label, Session session, ITestHarnessReporter reporter)
    {
        int failures = 0;
        foreach (ImportedMesh mesh in built.Imported.SubObjects.Select(part => part.RenderObject).OfType<ImportedMesh>())
        {
            foreach (ImportedMaterial material in mesh.Materials)
            {
                if (material.PbrMetallicRoughness?.BaseColorTexture is null)
                {
                    reporter.Error($"{label}: a mesh has no bound diffuse texture.");
                    failures++;
                }
            }
        }

        foreach (ImportedTextureBinding binding in Shogun2ProofScenario.EnumerateBindings(built.Imported))
        {
            if (Shogun2ProofScenario.IsMissing(binding, session.ImportContext))
            {
                reporter.Error($"{label} missing texture: {binding.ImageSource.VirtualPath}");
                failures++;
            }
        }

        return failures;
    }

    // ---- capture --------------------------------------------------------------------------------------------------

    private static bool CaptureSingle(
        Session session,
        UnitProofRun run,
        Built built,
        Matrix4x4 world,
        AxisAlignedBoundingBox fit,
        string slug,
        float orbitRadians,
        float elevationRadians,
        float fov)
    {
        string path = OutputPath(run, slug);
        if (!Reserve(path, run.Reporter))
        {
            return false;
        }

        float diagonal = Vector3.Distance(fit.Min, fit.Max);
        var camera = new StandaloneCaptureCamera(orbitRadians, elevationRadians, diagonal * FramingDistanceFactor, fov);
        var points = built.Positions.Select(p => Vector3.Transform(p, world)).ToList();
        ThreeKingdomsSquadProof.NearPlaneCheck near = ThreeKingdomsSquadProof.ComputeNearPlane(fit, camera, points, run.MetreCalibration);
        run.Reporter.Info(ThreeKingdomsSquadProof.DescribeNearPlane(slug, near));
        if (!near.InFront || !near.StepWithinLimit)
        {
            run.Reporter.Error($"{slug}: near plane check failed.");
            return false;
        }

        var options = Options(camera, fit, near.Near, groundComparison: true);
        var size = new Size(CaptureSide, CaptureSide);
        string warmUp = WarmUpPath(path);
        StandaloneModelCapture.Capture(session.Game, built.Model, session.Context, warmUp, size, worldMatrix: world, options: options);
        StandaloneModelCapture.Capture(session.Game, built.Model, session.Context, path, size, worldMatrix: world, options: options);
        File.Delete(warmUp);

        if (!File.Exists(path) || new FileInfo(path).Length == 0)
        {
            run.Reporter.Error($"Capture was not written: {path}");
            return false;
        }

        run.Reporter.Info($"Captured {path}");
        return true;
    }

    internal static StandaloneCaptureOptions Options(StandaloneCaptureCamera camera, AxisAlignedBoundingBox fit, float near, bool groundComparison)
    {
        return new StandaloneCaptureOptions(
            Camera: camera,
            Lighting: ThreeKingdomsStaticProofScenario.CreateProofLighting(camera.OrbitRadians),
            Background: ThreeKingdomsStaticProofScenario.Background,
            CameraFitBounds: fit,
            GroundComparison: groundComparison,
            NearPlaneDistance: near);
    }

    internal static bool Reserve(string path, ITestHarnessReporter reporter)
    {
        if (File.Exists(path))
        {
            reporter.Error($"Refusing to overwrite existing capture '{path}'.");
            return false;
        }

        return true;
    }

    private static string OutputPath(UnitProofRun run, string slug)
    {
        return Path.Combine(run.OutputDirectory, $"c13b-{run.Stamp}-{slug}.png");
    }

    internal static string WarmUpPath(string path)
    {
        return Path.Combine(Path.GetTempPath(), "c13b-warmup-" + Path.GetFileNameWithoutExtension(path) + ".png");
    }

    // ---- projection and pixel measurement --------------------------------------------------------------------------

    /// <summary>Screen position with the same look-at, vertical field and square viewport the capture uses.</summary>
    internal static Vector2 Project(Vector3 point, StandaloneCaptureCamera camera, AxisAlignedBoundingBox fit)
    {
        Vector3 target = StandaloneModelCapture.FitCamera(fit).Target;
        var offset = new Vector3(
            MathF.Cos(camera.ElevationRadians) * MathF.Cos(camera.OrbitRadians),
            MathF.Cos(camera.ElevationRadians) * MathF.Sin(camera.OrbitRadians),
            MathF.Sin(camera.ElevationRadians));
        Vector3 eye = target + offset * camera.Distance;
        Vector3 forward = Vector3.Normalize(target - eye);
        Vector3 right = Vector3.Normalize(Vector3.Cross(forward, Vector3.UnitZ));
        Vector3 up = Vector3.Cross(right, forward);
        Vector3 delta = point - eye;
        float depth = Vector3.Dot(delta, forward);
        float focal = (CaptureSide / 2f) / MathF.Tan(camera.FieldOfViewRadians / 2f);
        return new Vector2(
            CaptureSide / 2f + Vector3.Dot(delta, right) / depth * focal,
            CaptureSide / 2f - Vector3.Dot(delta, up) / depth * focal);
    }

    internal static float PixelExtent(Vector2[] screen)
    {
        return screen.Max(p => p.Y) - screen.Min(p => p.Y);
    }

    internal static (int Soldier, int Ranger) MeasurePair(string path, Vector2[] soldier, Vector2[] ranger, ITestHarnessReporter reporter)
    {
        using var image = SixLabors.ImageSharp.Image.Load<SixLabors.ImageSharp.PixelFormats.Rgba32>(path);
        int groundRow = FindGroundRow(image);
        reporter.Info($"scale pair: ground line found at row {groundRow} in the image.");
        (int soldierTop, int soldierBottom) = Silhouette(image, soldier, groundRow);
        (int rangerTop, int rangerBottom) = Silhouette(image, ranger, groundRow);
        reporter.Info($"scale pair: soldier silhouette rows {soldierTop}..{soldierBottom}; Ranger silhouette rows {rangerTop}..{rangerBottom}.");
        return (soldierBottom - soldierTop + 1, rangerBottom - rangerTop + 1);
    }

    private static int FindGroundRow(SixLabors.ImageSharp.Image<SixLabors.ImageSharp.PixelFormats.Rgba32> image)
    {
        for (int y = 0; y < image.Height; y++)
        {
            int grey = 0;
            for (int x = 0; x < image.Width; x++)
            {
                if (IsGround(image[x, y]))
                {
                    grey++;
                }
            }

            if (grey > image.Width * 9 / 10)
            {
                return y;
            }
        }

        return -1;
    }

    /// <summary>Rows that hold non-background pixels inside the screen columns the points span.</summary>
    private static (int Top, int Bottom) Silhouette(SixLabors.ImageSharp.Image<SixLabors.ImageSharp.PixelFormats.Rgba32> image, Vector2[] screen, int groundRow)
    {
        int left = Math.Clamp((int)MathF.Floor(screen.Min(p => p.X)) - 2, 0, image.Width - 1);
        int right = Math.Clamp((int)MathF.Ceiling(screen.Max(p => p.X)) + 2, 0, image.Width - 1);
        var background = image[0, 0];
        int top = int.MaxValue;
        int bottom = int.MinValue;
        for (int y = 0; y < image.Height; y++)
        {
            if (y == groundRow)
            {
                continue;
            }

            for (int x = left; x <= right; x++)
            {
                var pixel = image[x, y];
                if (!IsBackground(pixel, background))
                {
                    top = Math.Min(top, y);
                    bottom = Math.Max(bottom, y);
                    break;
                }
            }
        }

        return (top, bottom);
    }

    private static bool IsGround(SixLabors.ImageSharp.PixelFormats.Rgba32 pixel)
    {
        return pixel.R == GroundGray && pixel.G == GroundGray && pixel.B == GroundGray;
    }

    private static bool IsBackground(SixLabors.ImageSharp.PixelFormats.Rgba32 pixel, SixLabors.ImageSharp.PixelFormats.Rgba32 background)
    {
        return IsGround(pixel)
            || (Math.Abs(pixel.R - background.R) <= SilhouetteTolerance
                && Math.Abs(pixel.G - background.G) <= SilhouetteTolerance
                && Math.Abs(pixel.B - background.B) <= SilhouetteTolerance);
    }

    internal static IEnumerable<Vector3> Corners(AxisAlignedBoundingBox bounds)
    {
        for (int i = 0; i < 8; i++)
        {
            yield return new Vector3(
                (i & 1) == 0 ? bounds.Min.X : bounds.Max.X,
                (i & 2) == 0 ? bounds.Min.Y : bounds.Max.Y,
                (i & 4) == 0 ? bounds.Min.Z : bounds.Max.Z);
        }
    }

    internal static string Fmt(Vector3 v) => $"({v.X.ToString("0.000", CultureInfo.InvariantCulture)}, {v.Y.ToString("0.000", CultureInfo.InvariantCulture)}, {v.Z.ToString("0.000", CultureInfo.InvariantCulture)})";

    internal static string Fmt(float v) => v.ToString("0.000", CultureInfo.InvariantCulture);

    /// <summary>Shared run settings for every unit topic.</summary>
    private sealed record UnitProofRun(
        GameInstallation Installation,
        TestHarnessConfig Config,
        ITestHarnessReporter Reporter,
        string DataDirectory,
        string OutputDirectory,
        string Stamp,
        float MetreCalibration);

    /// <summary>One fresh Game with the EMPIRE packs layered over the install.</summary>
    private sealed class Session : IDisposable
    {
        private readonly PackFileSystem _packs;

        public Session(UnitProofRun run)
        {
            Game = new Game(run.Installation, run.Config.Renderer, new Configuration { NoAudio = true }, null);
            _packs = new PackFileSystem(run.DataDirectory);
            AssetLoadContext current = Game.AssetStore.LoadContext;
            Context = new AssetLoadContext(
                new CompositeFileSystem(current.FileSystem, _packs),
                current.Language,
                current.GraphicsDevice,
                current.StandardGraphicsResources,
                current.ShaderResources,
                current.ShaderSetStore,
                current.AssetStore);
            ImportContext = new AssetImportContext(_packs, language: null);
            Diagnostics = new ExternalImportDiagnostics();
        }

        public Game Game { get; }

        public AssetLoadContext Context { get; }

        public AssetImportContext ImportContext { get; }

        public ExternalImportDiagnostics Diagnostics { get; }

        public FileSystem Files => _packs;

        public void Dispose()
        {
            _packs.Dispose();
            Game.Dispose();
        }
    }

    /// <summary>An imported model after part selection, its runtime form, and its bind-pose geometry in metres.</summary>
    private sealed record Built(
        ImportedModel Imported,
        Model Model,
        AxisAlignedBoundingBox Bounds,
        Vector3 Origin,
        Vector3[] Positions,
        IReadOnlyDictionary<string, Vector3[]> SlotPositions);
}

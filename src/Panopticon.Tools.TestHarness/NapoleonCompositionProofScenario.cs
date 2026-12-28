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
/// Opt-in headless proof of the composed NAPOLEON soldier (<c>Inf_Line_French_Fusiliers</c>, faction <c>france</c>, seed 1).
/// Five captures in three topics, each in a fresh <see cref="Game"/>: the soldier from the front and side, a six-soldier
/// squad from the front and on the heads, and one soldier beside the Generals Ranger on a long lens.
/// </summary>
/// <remarks>
/// Composed figures are drawn at <see cref="WarscapeStaticProofScenario.MetreCalibration"/>, the same calibration as the EMPIRE
/// scale pair. Spacing and camera heights are given in source metres and multiplied through by that calibration. The Generals
/// Ranger is drawn at engine scale 1 as in the EMPIRE scale pair. Each figure is placed by its model origin: the world matrix is
/// the scale and a lateral translation only. Nothing is attached to a figure beyond what the composer produces.
/// </remarks>
internal static class NapoleonCompositionProofScenario
{
    internal const string Unit = "Inf_Line_French_Fusiliers";
    internal const string Faction = "france";

    private static readonly float Scale = WarscapeStaticProofScenario.MetreCalibration;

    private const int Seed = 1;
    private const int SquadSize = 6;
    private const int MinimumFigurePixels = 350;
    private const int MinimumDistinctSignatures = 3;
    private const string Prefix = "c13c";
    private const string DataVariable = "NAPOLEON_TOTAL_WAR_PATH";
    private const float CloseFov = 0.45f;
    private const float LongLensFov = 0.05f;
    private const float FramingDistanceFactor = 2.2f;
    private const float PairFramingMargin = 1.25f;
    private const float PairGapFactor = 0.25f;
    private const float OriginFeetToleranceMetres = 0.05f;
    private const int SingleSide = 1024;

    private const int FrontWidth = 3072;
    private const int FrontHeight = 768;
    private const float FrontSpacingMetres = 2.0f;
    private const float FrontVisibleHeightMetres = 4.0f;

    private const int HeadsWidth = 3840;
    private const int HeadsHeight = 768;
    private const float HeadsSpacingMetres = 0.65f;
    private const float HeadsVisibleHeightMetres = 0.8f;
    private const float HeadsCentreHeightMetres = 1.95f;
    private const float HeadsFitBottomMetres = 1.55f;
    private const float HeadsFitTopMetres = 2.35f;
    private const float HeadsCheckBottomMetres = 1.6f;
    private const float HeadsColumnHalfWidthMetres = 0.35f;

    private const float QuarterTurn = MathF.PI / 2f;

    private static string OutputDirectory => Path.Combine("artifacts", "proofs", "c13c");

    /// <summary>Runs every topic. Returns 0 when every check passes, 1 for a setup error, 5 when a check fails.</summary>
    public static int Run(GameInstallation installation, TestHarnessConfig config, ITestHarnessReporter reporter)
    {
        ArgumentNullException.ThrowIfNull(installation);
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(reporter);

        string? root = Environment.GetEnvironmentVariable(DataVariable);
        if (string.IsNullOrWhiteSpace(root))
        {
            reporter.Error($"Set {DataVariable} to the NAPOLEON install root with a data directory.");
            return 1;
        }

        string dataDirectory = Path.Combine(root, "data");
        if (!Directory.Exists(dataDirectory))
        {
            reporter.Error($"{DataVariable}: no data directory at '{dataDirectory}'.");
            return 1;
        }

        Directory.CreateDirectory(OutputDirectory);
        string stamp = DateTime.Now.ToString("yyyyMMdd'T'HHmmss", CultureInfo.InvariantCulture);
        var run = new ProofRun(installation, config, reporter, dataDirectory, OutputDirectory, stamp);
        reporter.Info($"c13c run {stamp}: unit {Unit}, faction {Faction}, seed {Seed}, figure scale {Scale:0.000} (MetreCalibration).");

        int failures = 0;
        failures += FusilierTopic(run);
        failures += SquadTopic(run);
        failures += ScalePairTopic(run);
        reporter.Info($"c13c run {stamp}: {failures} failed check(s).");
        return failures == 0 ? 0 : 5;
    }

    // ---- topics ---------------------------------------------------------------------------------------------------

    private static int FusilierTopic(ProofRun run)
    {
        using var session = new ProofSession(run);
        Figure? figure = ComposeFigure(session, run.Reporter, "fusilier", 0, out int failures);
        if (figure is null)
        {
            return failures + 1;
        }

        Matrix4x4 world = Matrix4x4.CreateScale(Scale);
        AxisAlignedBoundingBox fit = AxisAlignedBoundingBox.Transform(figure.Bounds, world);
        float distance = Vector3.Distance(fit.Min, fit.Max) * FramingDistanceFactor;
        var subjects = new[] { new Subject(figure.Model, world, Transform(figure.Points, world)) };
        failures += Capture(session, run, "fusilier-front", subjects, fit, new StandaloneCaptureCamera(0f, 0f, distance, CloseFov), SingleSide, SingleSide, 0, requireGaps: false, float.MinValue, float.MaxValue) ? 0 : 1;
        failures += Capture(session, run, "fusilier-side", subjects, fit, new StandaloneCaptureCamera(QuarterTurn, 0f, distance, CloseFov), SingleSide, SingleSide, 0, requireGaps: false, float.MinValue, float.MaxValue) ? 0 : 1;
        return failures;
    }

    private static int SquadTopic(ProofRun run)
    {
        using var session = new ProofSession(run);
        var reporter = run.Reporter;
        int failures = 0;
        var figures = new List<Figure>(SquadSize);
        for (var i = 0; i < SquadSize; i++)
        {
            Figure? figure = ComposeFigure(session, reporter, "squad", i, out int composeFailures);
            failures += composeFailures;
            if (figure is null)
            {
                return failures + 1;
            }

            figures.Add(figure);
        }

        var signatures = figures.Select(f => f.Signature).Distinct(StringComparer.Ordinal).Count();
        reporter.Info($"squad: {signatures} distinct pick signature(s) across soldiers 0 to {SquadSize - 1} (need at least {MinimumDistinctSignatures}).");
        if (signatures < MinimumDistinctSignatures)
        {
            reporter.Error($"squad: fewer than {MinimumDistinctSignatures} distinct pick signatures.");
            failures++;
        }

        // Front: 2.0 m spacing, full figures, every figure at least MinimumFigurePixels tall, hands not touching.
        var frontSubjects = SquadSubjects(figures, FrontSpacingMetres);
        AxisAlignedBoundingBox frontFit = Enclosing(frontSubjects.SelectMany(s => s.Points));
        var frontCamera = CameraForHeight(FrontVisibleHeightMetres * Scale, FrontWidth, FrontHeight);
        failures += Capture(session, run, "squad-front", frontSubjects, frontFit, frontCamera, FrontWidth, FrontHeight, MinimumFigurePixels, requireGaps: true, float.MinValue, float.MaxValue) ? 0 : 1;

        // Heads: 0.65 m spacing, framed on hats and faces. Points below HeadsCheckBottomMetres (the arms) are not checked
        // against the frame; the frame bottom sits at HeadsFitBottomMetres, above the T-pose arms.
        var headsSubjects = SquadSubjects(figures, HeadsSpacingMetres);
        var headsFit = AxisAlignedBoundingBox.CreateFromPoints(new[]
        {
            new Vector3(
                headsSubjects.SelectMany(s => s.Points).Min(p => p.X),
                headsSubjects.SelectMany(s => s.Points).Min(p => p.Y),
                HeadsFitBottomMetres * Scale),
            new Vector3(
                headsSubjects.SelectMany(s => s.Points).Max(p => p.X),
                headsSubjects.SelectMany(s => s.Points).Max(p => p.Y),
                HeadsFitTopMetres * Scale),
        });
        var headsCamera = CameraForHeight(HeadsVisibleHeightMetres * Scale, HeadsWidth, HeadsHeight);
        failures += Capture(session, run, "squad-heads", headsSubjects, headsFit, headsCamera, HeadsWidth, HeadsHeight, 0, requireGaps: false, HeadsCheckBottomMetres * Scale, HeadsColumnHalfWidthMetres * Scale) ? 0 : 1;
        return failures;
    }

    private static int ScalePairTopic(ProofRun run)
    {
        using var session = new ProofSession(run);
        var reporter = run.Reporter;
        Model? ranger = session.Game.AssetStore.Models.GetByName(WarscapeUnitProofScenario.RangerModelName);
        if (ranger is null)
        {
            reporter.Error($"scale pair: Generals Ranger model '{WarscapeUnitProofScenario.RangerModelName}' not found.");
            return 1;
        }

        Figure? figure = ComposeFigure(session, reporter, "scale", 0, out int failures);
        if (figure is null)
        {
            return failures + 1;
        }

        AxisAlignedBoundingBox rangerBounds = StandaloneModelCapture.ComputeGeometryBounds(session.Game, ranger, out _);
        float rangerHeight = rangerBounds.Max.Z - rangerBounds.Min.Z;
        reporter.Info(
            $"scale pair: Ranger '{WarscapeUnitProofScenario.RangerModelName}' height {rangerHeight:0.000} engine units at scale 1; " +
            $"lowest vertex Z {rangerBounds.Min.Z:0.000} from its origin.");
        if (MathF.Abs(rangerBounds.Min.Z) > OriginFeetToleranceMetres)
        {
            reporter.Error($"scale pair: Ranger origin is not at its feet (tolerance {OriginFeetToleranceMetres:0.00}).");
            return failures + 1;
        }

        Matrix4x4 soldierWorld = Matrix4x4.CreateScale(Scale);
        AxisAlignedBoundingBox soldierBounds = AxisAlignedBoundingBox.Transform(figure.Bounds, soldierWorld);

        // Ranger on the -Y side, one gap clear of the figure's -Y extent: lateral translation only.
        float gap = rangerHeight * PairGapFactor;
        float rangerShift = soldierBounds.Min.Y - gap - rangerBounds.Max.Y;
        Matrix4x4 rangerWorld = Matrix4x4.CreateTranslation(0f, rangerShift, 0f);
        AxisAlignedBoundingBox rangerWorldBounds = AxisAlignedBoundingBox.Transform(rangerBounds, rangerWorld);
        var rangerPoints = Corners(rangerBounds).Select(p => Vector3.Transform(p, rangerWorld)).ToArray();

        AxisAlignedBoundingBox fit = AxisAlignedBoundingBox.CreateMerged(soldierBounds, rangerWorldBounds);
        float span = MathF.Max(fit.Max.Z - fit.Min.Z, fit.Max.Y - fit.Min.Y) * PairFramingMargin / 2f;
        float distance = span / MathF.Tan(LongLensFov / 2f);
        var camera = new StandaloneCaptureCamera(0f, 0f, distance, LongLensFov);
        var subjects = new[]
        {
            new Subject(figure.Model, soldierWorld, Transform(figure.Points, soldierWorld)),
            new Subject(ranger, rangerWorld, rangerPoints),
        };

        string path = OutputPath(run, "fusilier-scale-beside-generals-ranger");
        if (!WarscapeUnitProofScenario.Reserve(path, reporter))
        {
            return failures + 1;
        }

        ThreeKingdomsSquadProof.NearPlaneCheck near = CheckNearPlane(session, "scale pair", fit, camera, subjects);
        if (!near.InFront || !near.StepWithinLimit)
        {
            reporter.Error("scale pair: near plane check failed.");
            return failures + 1;
        }

        if (!RenderSubjects(session, path, subjects, WarscapeUnitProofScenario.Options(camera, fit, near.Near, groundComparison: true), SingleSide, SingleSide))
        {
            return failures + 1;
        }

        var soldierScreen = subjects[0].Points.Select(p => WarscapeUnitProofScenario.Project(p, camera, fit)).ToArray();
        var rangerScreen = rangerPoints.Select(p => WarscapeUnitProofScenario.Project(p, camera, fit)).ToArray();
        var measured = WarscapeUnitProofScenario.MeasurePair(path, soldierScreen, rangerScreen, reporter);
        float soldierWorldHeight = soldierBounds.Max.Z - soldierBounds.Min.Z;
        float worldRatio = soldierWorldHeight / rangerHeight;
        reporter.Info(
            $"scale pair: soldier world height {soldierWorldHeight:0.000} (source {figure.Bounds.Max.Z - figure.Bounds.Min.Z:0.000} m x {Scale:0.000}); " +
            $"Ranger world height {rangerHeight:0.000} (engine scale 1).");
        reporter.Info(
            $"scale pair: world height ratio soldier/Ranger {worldRatio:0.0000}; measured pixel ratio {(measured.Soldier / (float)measured.Ranger):0.0000} " +
            $"({measured.Soldier} px / {measured.Ranger} px).");
        return failures;
    }

    // ---- composition and checks ------------------------------------------------------------------------------------

    /// <summary>Six soldiers in one row along Y, centred on zero, at the given spacing in source metres, in world units.</summary>
    private static List<Subject> SquadSubjects(IReadOnlyList<Figure> figures, float spacingMetres)
    {
        var subjects = new List<Subject>(figures.Count);
        for (var i = 0; i < figures.Count; i++)
        {
            float lateral = (i - (figures.Count - 1) / 2f) * spacingMetres * Scale;
            Matrix4x4 world = Matrix4x4.CreateScale(Scale) * Matrix4x4.CreateTranslation(0f, lateral, 0f);
            subjects.Add(new Subject(figures[i].Model, world, Transform(figures[i].Points, world)));
        }

        return subjects;
    }

    /// <summary>Composes one soldier, materializes it, and logs its picks. Returns null when composition fails.</summary>
    private static Figure? ComposeFigure(ProofSession session, ITestHarnessReporter reporter, string label, int index, out int failures)
    {
        failures = 0;
        var diagnostics = new ExternalImportDiagnostics();
        try
        {
            var composer = new NapoleonSoldierComposer(session.Packs, diagnostics);
            NapoleonComposedSoldier soldier = composer.Compose(Unit, Faction, index, Seed);
            Model model = ImportedModelMaterializer.MaterializeModel(soldier.Model, session.Context);
            Vector3[] points = soldier.Model.SubObjects
                .Select(part => part.RenderObject)
                .OfType<ImportedMesh>()
                .SelectMany(mesh => mesh.Vertices.Select(vertex => vertex.Position))
                .ToArray();
            var bounds = AxisAlignedBoundingBox.CreateFromPoints(points);

            LogSoldier(label, index, soldier, diagnostics, reporter);
            failures += CheckTextures(session, soldier, label, index, diagnostics, reporter);
            if (MathF.Abs(bounds.Min.Z) > OriginFeetToleranceMetres)
            {
                reporter.Error($"{label} soldier {index}: lowest vertex {bounds.Min.Z:0.000} m from its origin (tolerance {OriginFeetToleranceMetres:0.00} m).");
                failures++;
            }

            reporter.Info($"{label} soldier {index}: source bounds {Fmt(bounds.Min)}..{Fmt(bounds.Max)} m; model origin (0, 0, 0).");
            return new Figure(model, points, bounds, Signature(soldier));
        }
        catch (Exception exception) when (exception is InvalidDataException or NotSupportedException)
        {
            reporter.Error($"{label} soldier {index}: composition failed: {exception.Message}");
            failures++;
            return null;
        }
    }

    private static void LogSoldier(string label, int index, NapoleonComposedSoldier soldier, ExternalImportDiagnostics diagnostics, ITestHarnessReporter reporter)
    {
        foreach (NapoleonPartPick pick in soldier.Picks)
        {
            reporter.Info(
                $"{label} soldier {index}: pick slot '{pick.Slot}' mesh folder '{Folder(pick.MeshPath)}' diffuse '{FileName(pick.DiffusePath)}' tinted {pick.Tinted}.");
        }

        reporter.Info($"{label} soldier {index}: empty slots: {(soldier.EmptySlots.Count == 0 ? "none" : string.Join(", ", soldier.EmptySlots))}.");
        foreach (NapoleonEquipmentRecord equipment in soldier.Equipment)
        {
            reporter.Info($"{label} soldier {index}: equipment '{equipment.Slot}' names: {string.Join(", ", equipment.Names)} (not drawn).");
        }

        foreach (ExternalImportDiagnostic entry in diagnostics.Entries)
        {
            reporter.Info($"{label} soldier {index}: composer diagnostic {entry.Status} '{entry.Reason}' slot '{entry.Slot ?? "-"}'.");
        }
    }

    /// <summary>Counts a failure for a pick with no diffuse path, a mesh without a bound diffuse, a missing bound texture, or an unsupported diffuse.</summary>
    private static int CheckTextures(
        ProofSession session,
        NapoleonComposedSoldier soldier,
        string label,
        int index,
        ExternalImportDiagnostics diagnostics,
        ITestHarnessReporter reporter)
    {
        int failures = 0;
        foreach (NapoleonPartPick pick in soldier.Picks.Where(pick => string.IsNullOrWhiteSpace(pick.DiffusePath)))
        {
            reporter.Error($"{label} soldier {index}: slot '{pick.Slot}' has no diffuse path.");
            failures++;
        }

        foreach (ImportedMesh mesh in soldier.Model.SubObjects.Select(part => part.RenderObject).OfType<ImportedMesh>())
        {
            foreach (ImportedMaterial material in mesh.Materials)
            {
                if (material.PbrMetallicRoughness?.BaseColorTexture is null)
                {
                    reporter.Error($"{label} soldier {index}: a mesh has no bound diffuse texture.");
                    failures++;
                }
            }
        }

        foreach (ImportedTextureBinding binding in Shogun2ProofScenario.EnumerateBindings(soldier.Model))
        {
            if (Shogun2ProofScenario.IsMissing(binding, session.ImportContext))
            {
                reporter.Error($"{label} soldier {index}: missing texture {binding.ImageSource.VirtualPath}.");
                failures++;
            }
        }

        foreach (ExternalImportDiagnostic entry in diagnostics.Entries.Where(entry => entry.Reason.StartsWith("unsupported_dds", StringComparison.Ordinal)))
        {
            reporter.Error($"{label} soldier {index}: diffuse {entry.Reason} at {entry.Slot}.");
            failures++;
        }

        return failures;
    }

    // ---- capture ---------------------------------------------------------------------------------------------------

    /// <summary>
    /// Renders the subjects with the near-plane check. When <paramref name="minFigurePixels"/> is above zero, every subject must be
    /// at least that tall. Every subject must lie inside the frame, using only points at or above <paramref name="checkBottomWorld"/>.
    /// When <paramref name="requireGaps"/> is set, neighbouring subjects must not overlap on screen.
    /// </summary>
    private static bool Capture(
        ProofSession session,
        ProofRun run,
        string slug,
        IReadOnlyList<Subject> subjects,
        AxisAlignedBoundingBox fit,
        StandaloneCaptureCamera camera,
        int width,
        int height,
        int minFigurePixels,
        bool requireGaps,
        float checkBottomWorld,
        float columnHalfWidthWorld)
    {
        var reporter = run.Reporter;
        string path = OutputPath(run, slug);
        if (!WarscapeUnitProofScenario.Reserve(path, reporter))
        {
            return false;
        }

        ThreeKingdomsSquadProof.NearPlaneCheck near = CheckNearPlane(session, slug, fit, camera, subjects);
        if (!near.InFront || !near.StepWithinLimit)
        {
            reporter.Error($"{slug}: near plane check failed (in front: {near.InFront}; depth step within limit: {near.StepWithinLimit}).");
            return false;
        }

        if (!CheckFrame(slug, subjects, fit, camera, width, height, minFigurePixels, requireGaps, checkBottomWorld, columnHalfWidthWorld, reporter))
        {
            return false;
        }

        return RenderSubjects(session, path, subjects, WarscapeUnitProofScenario.Options(camera, fit, near.Near, groundComparison: true), width, height);
    }

    private static bool RenderSubjects(ProofSession session, string path, IReadOnlyList<Subject> subjects, StandaloneCaptureOptions options, int width, int height)
    {
        var captureSubjects = subjects.Select(s => (s.Model, s.World, (Action<ModelInstance>?)null)).ToList();
        string warmUp = WarscapeUnitProofScenario.WarmUpPath(path);
        var size = new Size(width, height);
        StandaloneModelCapture.Capture(session.Game, captureSubjects, session.Context, warmUp, size, options);
        StandaloneModelCapture.Capture(session.Game, captureSubjects, session.Context, path, size, options);
        File.Delete(warmUp);

        if (!File.Exists(path) || new FileInfo(path).Length == 0)
        {
            session.Reporter.Error($"Capture was not written: {path}");
            return false;
        }

        session.Reporter.Info($"Captured {path}");
        return true;
    }

    private static ThreeKingdomsSquadProof.NearPlaneCheck CheckNearPlane(
        ProofSession session,
        string slug,
        AxisAlignedBoundingBox fit,
        StandaloneCaptureCamera camera,
        IReadOnlyList<Subject> subjects)
    {
        var points = subjects.SelectMany(s => s.Points).ToList();
        ThreeKingdomsSquadProof.NearPlaneCheck near = ThreeKingdomsSquadProof.ComputeNearPlane(fit, camera, points, Scale);
        session.Reporter.Info(ThreeKingdomsSquadProof.DescribeNearPlane(slug, near));
        return near;
    }

    /// <summary>
    /// Projects every subject through the capture camera. Fails a subject shorter than <paramref name="minimum"/> pixels, a subject cut
    /// by the frame (judged on points at or above <paramref name="bottomWorld"/> within <paramref name="columnHalfWidthWorld"/> of the
    /// subject's lateral origin), and, when requested, neighbours that overlap on screen.
    /// </summary>
    private static bool CheckFrame(
        string slug,
        IReadOnlyList<Subject> subjects,
        AxisAlignedBoundingBox fit,
        StandaloneCaptureCamera camera,
        int width,
        int height,
        int minimum,
        bool requireGaps,
        float bottomWorld,
        float columnHalfWidthWorld,
        ITestHarnessReporter reporter)
    {
        Vector3 target = StandaloneModelCapture.FitCamera(fit).Target;
        bool ok = true;
        var extents = new List<(float Left, float Right)>(subjects.Count);
        for (var i = 0; i < subjects.Count; i++)
        {
            var all = subjects[i].Points.Select(p => ProjectTo(p, camera, target, width, height)).ToArray();
            float centreY = subjects[i].World.M42;
            var kept = subjects[i].Points
                .Where(p => p.Z >= bottomWorld && MathF.Abs(p.Y - centreY) <= columnHalfWidthWorld)
                .Select(p => ProjectTo(p, camera, target, width, height))
                .ToArray();
            float top = all.Min(p => p.Y);
            float bottom = all.Max(p => p.Y);
            float left = all.Min(p => p.X);
            float right = all.Max(p => p.X);
            extents.Add((left, right));
            float pixels = bottom - top;
            reporter.Info($"{slug} figure {i + 1}: projected height {pixels:0.0} px; x {left:0} to {right:0}; y {top:0} to {bottom:0} in a {width}x{height} frame.");
            if (minimum > 0 && pixels < minimum)
            {
                reporter.Error($"{slug} figure {i + 1}: {pixels:0.0} px tall, below the {minimum} px minimum.");
                ok = false;
            }

            if (kept.Min(p => p.X) < 0f || kept.Min(p => p.Y) < 0f || kept.Max(p => p.X) > width || kept.Max(p => p.Y) > height)
            {
                reporter.Error($"{slug} figure {i + 1}: cut by the frame.");
                ok = false;
            }
        }

        if (requireGaps)
        {
            for (var i = 0; i + 1 < extents.Count; i++)
            {
                float gap = extents[i + 1].Left - extents[i].Right;
                reporter.Info($"{slug}: screen gap between figures {i + 1} and {i + 2}: {gap:0.0} px.");
                if (gap <= 0f)
                {
                    reporter.Error($"{slug}: figures {i + 1} and {i + 2} overlap on screen.");
                    ok = false;
                }
            }
        }

        return ok;
    }

    /// <summary>Screen position with the capture's look-at and the engine's vertical field (horizontal field / aspect).</summary>
    private static Vector2 ProjectTo(Vector3 point, StandaloneCaptureCamera camera, Vector3 target, int width, int height)
    {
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
        float verticalField = camera.FieldOfViewRadians * height / width;
        float focal = (height / 2f) / MathF.Tan(verticalField / 2f);
        return new Vector2(
            width / 2f + Vector3.Dot(delta, right) / depth * focal,
            height / 2f - Vector3.Dot(delta, up) / depth * focal);
    }

    /// <summary>Camera whose visible vertical extent is <paramref name="visibleHeight"/> world units at the fit centre.</summary>
    private static StandaloneCaptureCamera CameraForHeight(float visibleHeight, int width, int height)
    {
        float verticalField = CloseFov * height / width;
        float distance = (visibleHeight / 2f) / MathF.Tan(verticalField / 2f);
        return new StandaloneCaptureCamera(0f, 0f, distance, CloseFov);
    }

    // ---- helpers ----------------------------------------------------------------------------------------------------

    private static Vector3[] Transform(Vector3[] points, Matrix4x4 world)
    {
        return points.Select(p => Vector3.Transform(p, world)).ToArray();
    }

    private static string Signature(NapoleonComposedSoldier soldier)
    {
        return string.Join(";", soldier.Picks.Select(p => $"{p.Slot}={p.MeshPath}@{p.DiffusePath}"));
    }

    private static AxisAlignedBoundingBox Enclosing(IEnumerable<Vector3> points)
    {
        return AxisAlignedBoundingBox.CreateFromPoints(points);
    }

    private static IEnumerable<Vector3> Corners(AxisAlignedBoundingBox bounds)
    {
        for (int i = 0; i < 8; i++)
        {
            yield return new Vector3(
                (i & 1) == 0 ? bounds.Min.X : bounds.Max.X,
                (i & 2) == 0 ? bounds.Min.Y : bounds.Max.Y,
                (i & 4) == 0 ? bounds.Min.Z : bounds.Max.Z);
        }
    }

    private static string OutputPath(ProofRun run, string slug)
    {
        return Path.Combine(run.OutputDirectory, $"{Prefix}-{run.Stamp}-{slug}.png");
    }

    private static string Folder(string path)
    {
        int slash = path.LastIndexOf('/');
        return slash < 0 ? path : path[..slash];
    }

    private static string FileName(string path)
    {
        return path[(path.LastIndexOf('/') + 1)..];
    }

    private static string Fmt(Vector3 v) => $"({v.X.ToString("0.000", CultureInfo.InvariantCulture)}, {v.Y.ToString("0.000", CultureInfo.InvariantCulture)}, {v.Z.ToString("0.000", CultureInfo.InvariantCulture)})";

    /// <summary>Shared run settings for every topic.</summary>
    private sealed record ProofRun(
        GameInstallation Installation,
        TestHarnessConfig Config,
        ITestHarnessReporter Reporter,
        string DataDirectory,
        string OutputDirectory,
        string Stamp);

    /// <summary>A composed and materialized soldier in source metres, with its bounds and pick signature.</summary>
    private sealed record Figure(Model Model, Vector3[] Points, AxisAlignedBoundingBox Bounds, string Signature);

    /// <summary>One model placed in the world, with its world-space points for framing and the near plane.</summary>
    private sealed record Subject(Model Model, Matrix4x4 World, IReadOnlyList<Vector3> Points);

    /// <summary>One fresh Game with the NAPOLEON packs layered over the install.</summary>
    private sealed class ProofSession : IDisposable
    {
        private readonly PackFileSystem _packs;

        public ProofSession(ProofRun run)
        {
            Reporter = run.Reporter;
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
        }

        public ITestHarnessReporter Reporter { get; }

        public Game Game { get; }

        public AssetLoadContext Context { get; }

        public AssetImportContext ImportContext { get; }

        public PackFileSystem Packs => _packs;

        public void Dispose()
        {
            _packs.Dispose();
            Game.Dispose();
        }
    }
}

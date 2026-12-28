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
using Panopticon.Mathematics;
using static Panopticon.Tools.TestHarness.WarscapeAnimatedProof;

namespace Panopticon.Tools.TestHarness;

/// <summary>
/// Opt-in headless proof of the animated EMPIRE soldier (<c>euro_line_infantry</c>, seed 1): one part per slot and the
/// primary-weapon musket, playing the bound idle and march clips. Eight topics, each in a fresh <see cref="Game"/>.
/// Output: <c>artifacts/proofs/c13d/&lt;stamp&gt;-empire/</c>, with one <c>hashes.tsv</c> per run.
/// </summary>
/// <remarks>
/// Figures are drawn at <see cref="WarscapeStaticProofScenario.MetreCalibration"/> in the world matrix only, placed by model
/// origin (feet at z 0). Clip keys are never edited and no per-clip or per-frame offset is applied. Requires
/// <c>EMPIRE_TOTAL_WAR_PATH</c> and the Generals install (the scale ranger). <c>NAPOLEON_TOTAL_WAR_PATH</c> must be unset.
/// </remarks>
internal static class EmpireAnimatedProofScenario
{
    internal const string Unit = "euro_line_infantry";
    internal const string Title = "empire";

    private const int Seed = 1;
    private const int SquadSize = 6;
    private const int SquadFiles = 3;
    private const int MinimumSquadDistinctSignatures = 3;
    private const string DataVariable = "EMPIRE_TOTAL_WAR_PATH";
    private const string OtherVariable = "NAPOLEON_TOTAL_WAR_PATH";
    private const string IdlePath = "animations/men/musket/mus_stand_trained/mus_t_idle_1.anim";
    private const string MarchPath = "animations/men/musket/mus_trained_locomotion/mus_t_walk_100.anim";
    private const string LeftFoot = "LeftFoot";
    private const string RightFoot = "RightFoot";
    private const string Hips = "Hips";
    private const float FieldOfViewRadians = 0.45f;
    private const float LongLensFovRadians = 0.05f;
    private const float FrontOrbit = 0f;
    private const float SideOrbit = MathF.PI / 2f;
    private const float FrontLeftOrbit = MathF.PI / 4f;
    private const float SquadElevation = 0.2f;
    private const int SingleSize = 1024;
    private const int SquadWidth = 2048;
    private const int SquadHeight = 768;
    private const int MinimumSquadPixels = 250;
    private const float SingleFigureFraction = 0.6f;
    private const float RankSpacingMetres = 1.6f;
    private const float FileSpacingMetres = 1.2f;
    private const float PairGapFactor = 0.25f;
    private const float WeaponBandLowMetres = 0.7f;
    private const float WeaponBandHighMetres = 1.8f;
    private const float HipsTravelMetres = 1.3f;
    private const float HipsTravelToleranceMetres = 0.005f;
    private const float IdleMarchDifferenceMetres = 0.01f;
    private const float OriginFeetToleranceMetres = 0.05f;
    private const float MarchTime1 = 0.35f;
    private const float MarchTime2 = 0.65f;
    private const float MarchTime3 = 1.0f;

    private static readonly float Scale = WarscapeStaticProofScenario.MetreCalibration;

    /// <summary>Shared run settings for every topic.</summary>
    private sealed record ProofRun(
        GameInstallation Installation,
        TestHarnessConfig Config,
        string DataDirectory,
        string OutputDirectory,
        string Stamp,
        ITestHarnessReporter Reporter,
        List<string> Hashes);

    /// <summary>A composed soldier with its materialized runtime model and the imported model it came from.</summary>
    private sealed record Soldier(EmpireComposedSoldier Composed, Model Runtime, ImportedModel Imported);

    /// <summary>Runs every topic. Returns 0 when every check passes, 1 for a setup error, 5 when a check fails.</summary>
    public static int Run(GameInstallation installation, TestHarnessConfig config, ITestHarnessReporter reporter)
    {
        ArgumentNullException.ThrowIfNull(installation);
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(reporter);

        string? root = Environment.GetEnvironmentVariable(DataVariable);
        if (string.IsNullOrWhiteSpace(root))
        {
            reporter.Error($"Set {DataVariable} to the EMPIRE install root with a data directory.");
            return 1;
        }

        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(OtherVariable)))
        {
            reporter.Error($"Unset {OtherVariable}; this proof runs EMPIRE only.");
            return 1;
        }

        string dataDirectory = Path.Combine(root, "data");
        if (!Directory.Exists(dataDirectory))
        {
            reporter.Error($"{DataVariable}: no data directory at '{dataDirectory}'.");
            return 1;
        }

        string stamp = DateTime.Now.ToString("yyyyMMdd'T'HHmmss", CultureInfo.InvariantCulture);
        string outputDirectory = Path.Combine("artifacts", "proofs", "c13d", $"{stamp}-{Title}");
        if (Directory.Exists(outputDirectory))
        {
            reporter.Error($"Output directory '{outputDirectory}' already exists; refusing to overwrite.");
            return 1;
        }

        Directory.CreateDirectory(outputDirectory);
        var run = new ProofRun(installation, config, dataDirectory, outputDirectory, stamp, reporter, new List<string> { "topic\tfile\tsha256" });
        reporter.Info($"c13d EMPIRE run {stamp}: unit {Unit}, seed {Seed}, figure scale {Scale:0.000} (MetreCalibration).");

        int failures = 0;
        failures += Guard("bind-front", () => BindFront(run), reporter);
        failures += Guard("idle-front", () => IdleFront(run), reporter);
        failures += Guard("march-side", () => MarchView(run, "march-side", SideOrbit, FieldOfViewRadians), reporter);
        failures += Guard("march-front", () => MarchView(run, "march-front", FrontOrbit, LongLensFovRadians), reporter);
        failures += Guard("weapon-front", () => WeaponCloseUp(run, "weapon-front", FrontOrbit), reporter);
        failures += Guard("weapon-side", () => WeaponCloseUp(run, "weapon-side", SideOrbit), reporter);
        failures += Guard("squad-march", () => SquadMarch(run), reporter);
        failures += Guard("scale-ranger", () => ScaleRanger(run), reporter);
        failures += Guard("motion", () => MotionChecks(run), reporter);

        File.WriteAllLines(Path.Combine(outputDirectory, "hashes.tsv"), run.Hashes);
        reporter.Info($"c13d EMPIRE run {stamp}: {failures} failed check(s); outputs in '{outputDirectory}'.");
        return failures == 0 ? 0 : 5;
    }

    // ---- topics -----------------------------------------------------------------------------------------------------

    private static int BindFront(ProofRun run)
    {
        using var session = new Session(run.Installation, run.Config, run.DataDirectory);
        var diagnostics = new ExternalImportDiagnostics();
        var composer = new EmpireSoldierComposer(session.Packs, diagnostics);
        var failures = 0;
        Soldier? soldier = Compose(session, composer, diagnostics, 0, includeWeapon: false, run.Reporter, ref failures);
        if (soldier is null)
        {
            return failures + 1;
        }

        var subject = new Subject("soldier", soldier.Runtime, soldier.Imported, null, Matrix4x4.CreateScale(Scale));
        var topic = new Topic("bind-front", false, [subject], [0f], FrontOrbit, 0f, FieldOfViewRadians, SingleSize, SingleSize,
            MinimumFigure(SingleSize), GroundComparison: true);
        return failures + RunTopic(session, topic, run.OutputDirectory, Title, run.Stamp, Scale, run.Reporter, run.Hashes);
    }

    private static int IdleFront(ProofRun run)
    {
        using var session = new Session(run.Installation, run.Config, run.DataDirectory);
        var diagnostics = new ExternalImportDiagnostics();
        var composer = new EmpireSoldierComposer(session.Packs, diagnostics);
        var failures = 0;
        Soldier? soldier = Compose(session, composer, diagnostics, 0, includeWeapon: true, run.Reporter, ref failures);
        if (soldier is null)
        {
            return failures + 1;
        }

        Clip? idle = LoadBound(session, soldier, IdlePath, selectIdle: true, run.Reporter, ref failures);
        if (idle is null)
        {
            return failures + 1;
        }

        var subject = new Subject("soldier", soldier.Runtime, soldier.Imported, idle.Runtime, Matrix4x4.CreateScale(Scale));
        var topic = new Topic("idle-front", true, [subject], idle.Times, FrontOrbit, 0f, FieldOfViewRadians, SingleSize, SingleSize,
            MinimumFigure(SingleSize), GroundComparison: true);
        return failures + RunTopic(session, topic, run.OutputDirectory, Title, run.Stamp, Scale, run.Reporter, run.Hashes);
    }

    private static int MarchView(ProofRun run, string slug, float orbit, float fov)
    {
        using var session = new Session(run.Installation, run.Config, run.DataDirectory);
        var diagnostics = new ExternalImportDiagnostics();
        var composer = new EmpireSoldierComposer(session.Packs, diagnostics);
        var failures = 0;
        Soldier? soldier = Compose(session, composer, diagnostics, 0, includeWeapon: true, run.Reporter, ref failures);
        if (soldier is null)
        {
            return failures + 1;
        }

        Clip? march = LoadBound(session, soldier, MarchPath, selectIdle: false, run.Reporter, ref failures);
        if (march is null)
        {
            return failures + 1;
        }

        LogFeet(march, soldier, run.Reporter);
        var subject = new Subject("soldier", soldier.Runtime, soldier.Imported, march.Runtime, Matrix4x4.CreateScale(Scale));
        var topic = new Topic(slug, true, [subject], march.Times, orbit, 0f, fov, SingleSize, SingleSize, 0, GroundComparison: true);
        return failures + RunTopic(session, topic, run.OutputDirectory, Title, run.Stamp, Scale, run.Reporter, run.Hashes);
    }

    private static int WeaponCloseUp(ProofRun run, string slug, float orbit)
    {
        using var session = new Session(run.Installation, run.Config, run.DataDirectory);
        var diagnostics = new ExternalImportDiagnostics();
        var composer = new EmpireSoldierComposer(session.Packs, diagnostics);
        var failures = 0;
        Soldier? soldier = Compose(session, composer, diagnostics, 0, includeWeapon: true, run.Reporter, ref failures);
        if (soldier is null)
        {
            return failures + 1;
        }

        Clip? idle = LoadBound(session, soldier, IdlePath, selectIdle: true, run.Reporter, ref failures);
        string? weaponName = soldier.Composed.Weapon?.RecordName;
        if (idle is null || weaponName is null)
        {
            run.Reporter.Error($"{slug}: no idle clip or no primary weapon in the composed soldier.");
            return failures + 1;
        }

        // Close-up frame: idle frame-0 points at source z 0.7 to 1.8 m (hand on the butt, torso, lower musket). Only these
        // points set the fit. The muzzle and feet may leave the frame for these two topics.
        var subject = new Subject("soldier", soldier.Runtime, soldier.Imported, idle.Runtime, Matrix4x4.CreateScale(Scale));
        var band = SubObjectPoints(session, subject, 0f).SelectMany(part => part)
            .Where(p => p.Z >= WeaponBandLowMetres * Scale && p.Z <= WeaponBandHighMetres * Scale)
            .ToList();
        if (band.Count == 0)
        {
            run.Reporter.Error($"{slug}: no points in the close-up band.");
            return failures + 1;
        }

        var fitBox = AxisAlignedBoundingBox.CreateFromPoints(band);
        var topic = new Topic(slug, false, [subject], [0f], orbit, 0f, FieldOfViewRadians, SingleSize, SingleSize, 0,
            GroundComparison: true,
            CheckFilter: part => string.Equals(part.DisplayName, weaponName, StringComparison.Ordinal),
            FitBox: fitBox,
            CutAllowed: true);
        return failures + RunTopic(session, topic, run.OutputDirectory, Title, run.Stamp, Scale, run.Reporter, run.Hashes);
    }

    private static int SquadMarch(ProofRun run)
    {
        using var session = new Session(run.Installation, run.Config, run.DataDirectory);
        var diagnostics = new ExternalImportDiagnostics();
        var composer = new EmpireSoldierComposer(session.Packs, diagnostics);
        var failures = 0;
        var soldiers = new List<Soldier>(SquadSize);
        for (var index = 0; index < SquadSize; index++)
        {
            Soldier? soldier = Compose(session, composer, diagnostics, index, includeWeapon: true, run.Reporter, ref failures);
            if (soldier is null)
            {
                return failures + 1;
            }

            soldiers.Add(soldier);
        }

        var signatures = soldiers.Select(Signature).Distinct(StringComparer.Ordinal).Count();
        run.Reporter.Info($"squad: {signatures} distinct pick signature(s) across soldiers 0 to {SquadSize - 1}.");
        if (signatures < MinimumSquadDistinctSignatures)
        {
            run.Reporter.Error($"squad: fewer than {MinimumSquadDistinctSignatures} distinct pick signatures.");
            failures++;
        }

        Clip? march = LoadBound(session, soldiers[0], MarchPath, selectIdle: false, run.Reporter, ref failures);
        if (march is null)
        {
            return failures + 1;
        }

        // Two ranks of three: ranks step along +X (depth), files along Y, centred on zero. Front-left camera.
        var subjects = new List<Subject>(SquadSize);
        for (var index = 0; index < SquadSize; index++)
        {
            var rank = index / SquadFiles;
            var file = index % SquadFiles;
            var translation = new Vector3(
                rank * RankSpacingMetres * Scale,
                (file - (SquadFiles - 1) / 2f) * FileSpacingMetres * Scale,
                0f);
            Matrix4x4 world = Matrix4x4.CreateScale(Scale) * Matrix4x4.CreateTranslation(translation);
            subjects.Add(new Subject($"soldier {index}", soldiers[index].Runtime, soldiers[index].Imported, march.Runtime, world));
        }

        var topic = new Topic("squad-march", true, subjects, march.Times, FrontLeftOrbit, SquadElevation, FieldOfViewRadians,
            SquadWidth, SquadHeight, MinimumSquadPixels, GroundComparison: true);
        return failures + RunTopic(session, topic, run.OutputDirectory, Title, run.Stamp, Scale, run.Reporter, run.Hashes);
    }

    private static int ScaleRanger(ProofRun run)
    {
        using var session = new Session(run.Installation, run.Config, run.DataDirectory);
        var diagnostics = new ExternalImportDiagnostics();
        var composer = new EmpireSoldierComposer(session.Packs, diagnostics);
        var failures = 0;
        var reporter = run.Reporter;
        Soldier? soldier = Compose(session, composer, diagnostics, 0, includeWeapon: false, reporter, ref failures);
        if (soldier is null)
        {
            return failures + 1;
        }

        Clip? idle = LoadBound(session, soldier, IdlePath, selectIdle: true, reporter, ref failures);
        Model? ranger = session.Game.AssetStore.Models.GetByName(WarscapeUnitProofScenario.RangerModelName);
        if (idle is null || ranger is null)
        {
            reporter.Error($"scale-ranger: no idle clip or Generals Ranger '{WarscapeUnitProofScenario.RangerModelName}' model.");
            return failures + 1;
        }

        AxisAlignedBoundingBox rangerBounds = StandaloneModelCapture.ComputeGeometryBounds(session.Game, ranger, out _);
        var rangerHeight = rangerBounds.Max.Z - rangerBounds.Min.Z;
        if (MathF.Abs(rangerBounds.Min.Z) > OriginFeetToleranceMetres)
        {
            reporter.Error("scale-ranger: Generals Ranger origin is not at its feet.");
            failures++;
        }

        var bindBox = AxisAlignedBoundingBox.CreateFromPoints(BindPoints(soldier.Imported).ToList());
        var bindHeight = bindBox.Max.Z - bindBox.Min.Z;
        var idleHeight = Height(SubObjectPoints(
            session,
            new Subject("soldier", soldier.Runtime, soldier.Imported, idle.Runtime, Matrix4x4.Identity),
            0f));
        reporter.Info(
            $"scale-ranger: weapon-free soldier height bind {bindHeight:0.0000} source units = {bindHeight * Scale:0.0000} m; " +
            $"idle t=0 {idleHeight:0.0000} source units = {idleHeight * Scale:0.0000} m (metre calibration {Scale:0.0000}).");
        reporter.Info(
            $"scale-ranger: Generals Ranger height {rangerHeight:0.0000} engine units at scale 1; " +
            $"ratio soldier/Ranger bind {bindHeight * Scale / rangerHeight:0.0000}, idle t=0 {idleHeight * Scale / rangerHeight:0.0000}.");

        Matrix4x4 soldierWorld = Matrix4x4.CreateScale(Scale);
        var soldierBounds = AxisAlignedBoundingBox.Transform(bindBox, soldierWorld);
        var gap = rangerHeight * PairGapFactor;
        var rangerShift = soldierBounds.Min.Y - gap - rangerBounds.Max.Y;
        Matrix4x4 rangerWorld = Matrix4x4.CreateTranslation(0f, rangerShift, 0f);
        var rangerPoints = WarscapeUnitProofScenario.Corners(rangerBounds).Select(p => Vector3.Transform(p, rangerWorld)).ToList();

        var subjects = new List<Subject>
        {
            new("soldier", soldier.Runtime, soldier.Imported, idle.Runtime, soldierWorld),
            new("Generals Ranger", ranger, null, null, rangerWorld, rangerPoints),
        };
        var topic = new Topic("scale-ranger", false, subjects, [0f], FrontOrbit, 0f, LongLensFovRadians, SingleSize, SingleSize, 0,
            GroundComparison: true);
        return failures + RunTopic(session, topic, run.OutputDirectory, Title, run.Stamp, Scale, reporter, run.Hashes);
    }

    // ---- motion checks ----------------------------------------------------------------------------------------------

    /// <summary>
    /// Hips travel over the march, the forward-most foot at the logged times, and idle against march posed geometry.
    /// Each check that does not hold counts one failure. Distances are source metres (model units, no metre scale).
    /// </summary>
    private static int MotionChecks(ProofRun run)
    {
        using var session = new Session(run.Installation, run.Config, run.DataDirectory);
        var diagnostics = new ExternalImportDiagnostics();
        var composer = new EmpireSoldierComposer(session.Packs, diagnostics);
        var failures = 0;
        var reporter = run.Reporter;
        Soldier? soldier = Compose(session, composer, diagnostics, 0, includeWeapon: true, reporter, ref failures);
        if (soldier is null)
        {
            return failures + 1;
        }

        Clip? idle = LoadBound(session, soldier, IdlePath, selectIdle: true, reporter, ref failures);
        Clip? march = LoadBound(session, soldier, MarchPath, selectIdle: false, reporter, ref failures);
        if (idle is null || march is null)
        {
            return failures + 1;
        }

        var skeleton = soldier.Imported.Skeleton;
        var bones = skeleton.Bones.ToList();
        var hips = bones.FindIndex(bone => string.Equals(bone.Name, Hips, StringComparison.Ordinal));
        var leftFoot = bones.FindIndex(bone => string.Equals(bone.Name, LeftFoot, StringComparison.Ordinal));
        var rightFoot = bones.FindIndex(bone => string.Equals(bone.Name, RightFoot, StringComparison.Ordinal));
        if (hips < 0 || leftFoot < 0 || rightFoot < 0)
        {
            reporter.Error("motion: the skeleton has no Hips, LeftFoot or RightFoot bone.");
            return failures + 1;
        }

        Vector3 hipsFirst = BonePositions(march.Imported, skeleton, 0f)[hips];
        Vector3 hipsLast = BonePositions(march.Imported, skeleton, march.Times[^1])[hips];
        var travel = Vector3.Distance(hipsFirst, hipsLast);
        reporter.Info(
            $"motion: Hips travel first to last march frame {travel.ToString("0.0000", CultureInfo.InvariantCulture)} source m " +
            $"(x {(hipsLast.X - hipsFirst.X).ToString("0.0000", CultureInfo.InvariantCulture)}).");
        if (MathF.Abs(travel - HipsTravelMetres) > HipsTravelToleranceMetres)
        {
            reporter.Error($"motion: Hips travel {travel:0.0000} m outside {HipsTravelMetres:0.000} +/- {HipsTravelToleranceMetres:0.000}.");
            failures++;
        }

        var forwardFeet = new HashSet<string>(StringComparer.Ordinal);
        foreach (var seconds in new[] { 0f, MarchTime1, MarchTime2, MarchTime3 })
        {
            Vector3[] positions = BonePositions(march.Imported, skeleton, seconds);
            var forward = positions[leftFoot].X >= positions[rightFoot].X ? LeftFoot : RightFoot;
            forwardFeet.Add(forward);
            reporter.Info($"motion: t={seconds.ToString("0.00", CultureInfo.InvariantCulture)} s forward-most foot {forward}.");
        }

        if (forwardFeet.Count < 2)
        {
            reporter.Error($"motion: the forward-most foot is always {forwardFeet.Single()} at the logged times.");
            failures++;
        }

        Vector3[] idlePoints = SubObjectPoints(
            session,
            new Subject("soldier", soldier.Runtime, soldier.Imported, idle.Runtime, Matrix4x4.Identity),
            0f).SelectMany(part => part).ToArray();
        Vector3[] marchPoints = SubObjectPoints(
            session,
            new Subject("soldier", soldier.Runtime, soldier.Imported, march.Runtime, Matrix4x4.Identity),
            0f).SelectMany(part => part).ToArray();
        if (idlePoints.Length == 0 || idlePoints.Length != marchPoints.Length)
        {
            reporter.Error($"motion: idle has {idlePoints.Length} points and march {marchPoints.Length}; cannot compare.");
            return failures + 1;
        }

        var largest = 0f;
        for (var i = 0; i < idlePoints.Length; i++)
        {
            largest = MathF.Max(largest, Vector3.Distance(idlePoints[i], marchPoints[i]));
        }

        reporter.Info($"motion: largest idle to march vertex difference at t=0 {largest.ToString("0.0000", CultureInfo.InvariantCulture)} source m.");
        if (largest < IdleMarchDifferenceMetres)
        {
            reporter.Error($"motion: idle and march posed geometry differ by at most {largest:0.0000} m (need {IdleMarchDifferenceMetres:0.000}).");
            failures++;
        }

        return failures;
    }

    // ---- composition and checks -------------------------------------------------------------------------------------

    /// <summary>
    /// Composes one soldier, logs its picks and composer diagnostics, materializes it, and checks its textures and feet.
    /// Returns null after a failure has been counted.
    /// </summary>
    private static Soldier? Compose(
        Session session,
        EmpireSoldierComposer composer,
        ExternalImportDiagnostics diagnostics,
        int index,
        bool includeWeapon,
        ITestHarnessReporter reporter,
        ref int failures)
    {
        var diagnosticsBefore = diagnostics.Entries.Count;
        EmpireComposedSoldier composed;
        try
        {
            composed = composer.Compose(Unit, index, Seed, includeWeapon);
        }
        catch (Exception exception) when (exception is InvalidDataException or NotSupportedException)
        {
            reporter.Error($"soldier {index}: composition failed: {exception.Message}");
            failures++;
            return null;
        }

        foreach (EmpireSoldierPartPick part in composed.Parts)
        {
            reporter.Info($"soldier {index}: pick slot '{part.Slot}' part '{part.PartName}' of {part.ChoiceCount}.");
        }

        reporter.Info(composed.Weapon is null
            ? $"soldier {index}: weapon none."
            : $"soldier {index}: weapon item '{composed.Weapon.Item}' record '{composed.Weapon.RecordName}' bone {composed.Weapon.Bone}.");

        for (var i = diagnosticsBefore; i < diagnostics.Entries.Count; i++)
        {
            ExternalImportDiagnostic entry = diagnostics.Entries[i];
            reporter.Info($"soldier {index}: composer diagnostic {entry.Status} '{entry.Reason}' slot '{entry.Slot ?? "-"}'.");
            if (entry.Reason is "missing_texture" or "unsupported_dds" or "unsupported_dds_bgra")
            {
                reporter.Error($"soldier {index}: texture diagnostic '{entry.Reason}' at '{entry.Slot ?? "-"}'.");
                failures++;
            }
        }

        failures += CheckTextures(session, composed, index, reporter);

        var feet = composed.Model.SubObjects
            .Where(sub => composed.Weapon is null || !string.Equals(sub.DisplayName, composed.Weapon.RecordName, StringComparison.Ordinal))
            .Select(sub => sub.RenderObject)
            .OfType<ImportedMesh>()
            .SelectMany(mesh => mesh.Vertices.Select(vertex => vertex.Position))
            .ToList();
        var lowest = AxisAlignedBoundingBox.CreateFromPoints(feet).Min.Z;
        if (MathF.Abs(lowest) > OriginFeetToleranceMetres)
        {
            reporter.Error($"soldier {index}: lowest body vertex {lowest:0.000} from its origin (tolerance {OriginFeetToleranceMetres:0.00}).");
            failures++;
        }

        Model runtime = ImportedModelMaterializer.MaterializeModel(composed.Model, session.Context);
        return new Soldier(composed, runtime, composed.Model);
    }

    /// <summary>Counts a missing bound texture or a material with no bound diffuse texture.</summary>
    private static int CheckTextures(Session session, EmpireComposedSoldier composed, int index, ITestHarnessReporter reporter)
    {
        var failures = 0;
        foreach (ImportedTextureBinding binding in Shogun2ProofScenario.EnumerateBindings(composed.Model))
        {
            if (Shogun2ProofScenario.IsMissing(binding, session.ImportContext))
            {
                reporter.Error($"soldier {index}: missing texture {binding.ImageSource.VirtualPath}.");
                failures++;
            }
        }

        foreach (ImportedSubObject sub in composed.Model.SubObjects)
        {
            if (sub.RenderObject is not ImportedMesh mesh)
            {
                continue;
            }

            foreach (ImportedMaterial material in mesh.Materials)
            {
                if (material.PbrMetallicRoughness?.BaseColorTexture is null)
                {
                    reporter.Error($"soldier {index}: '{sub.DisplayName}' has no bound diffuse texture.");
                    failures++;
                }
            }
        }

        return failures;
    }

    /// <summary>Loads the bound idle or march clip after checking that the binding names the expected pack path.</summary>
    private static Clip? LoadBound(
        Session session,
        Soldier soldier,
        string expectedPath,
        bool selectIdle,
        ITestHarnessReporter reporter,
        ref int failures)
    {
        ClipSlotBinding slot = selectIdle ? soldier.Composed.Binding.Idle : soldier.Composed.Binding.March;
        if (slot.Variants.Count == 0 || !string.Equals(slot.Variants[0].File.Path, expectedPath, StringComparison.OrdinalIgnoreCase))
        {
            var bound = slot.Variants.Count == 0 ? "none" : slot.Variants[0].File.Path;
            reporter.Error($"bound clip is '{bound}', expected '{expectedPath}'.");
            failures++;
            return null;
        }

        return LoadClip(session, soldier.Imported.Skeleton, expectedPath, reporter, ref failures);
    }

    private static void LogFeet(Clip march, Soldier soldier, ITestHarnessReporter reporter)
    {
        var skeleton = soldier.Imported.Skeleton;
        foreach (var seconds in new[] { 0f, MarchTime1, MarchTime2, MarchTime3 })
        {
            Vector3[] positions = BonePositions(march.Imported, skeleton, seconds);
            var parts = new[] { LeftFoot, RightFoot, Hips }.Select(name =>
            {
                var index = skeleton.Bones.ToList().FindIndex(bone => string.Equals(bone.Name, name, StringComparison.Ordinal));
                return index < 0 ? $"{name} absent" : $"{name} {Fmt(positions[index])}";
            });
            reporter.Info($"march t={seconds.ToString("0.00", CultureInfo.InvariantCulture)} s, model units: {string.Join(", ", parts)}.");
        }
    }

    private static string Signature(Soldier soldier)
    {
        var parts = string.Join(";", soldier.Composed.Parts.Select(part => part.PartName));
        return parts + "#" + (soldier.Composed.Weapon?.RecordName ?? "none");
    }

    private static IEnumerable<Vector3> BindPoints(ImportedModel model)
    {
        return model.SubObjects.Select(sub => sub.RenderObject).OfType<ImportedMesh>()
            .SelectMany(mesh => mesh.Vertices.Select(vertex => vertex.Position));
    }

    private static float Height(Vector3[][] parts)
    {
        var box = AxisAlignedBoundingBox.CreateFromPoints(parts.SelectMany(part => part).ToList());
        return box.Max.Z - box.Min.Z;
    }

    private static int MinimumFigure(int size)
    {
        return (int)MathF.Ceiling(size * SingleFigureFraction);
    }

    private static string Fmt(Vector3 v)
    {
        return $"({v.X.ToString("0.000", CultureInfo.InvariantCulture)}, {v.Y.ToString("0.000", CultureInfo.InvariantCulture)}, {v.Z.ToString("0.000", CultureInfo.InvariantCulture)})";
    }

    private static int Guard(string name, Func<int> topic, ITestHarnessReporter reporter)
    {
        try
        {
            return topic();
        }
        catch (Exception exception) when (exception is InvalidDataException or NotSupportedException or InvalidOperationException or ArgumentException)
        {
            reporter.Error($"{name}: {exception.Message}");
            return 1;
        }
    }
}

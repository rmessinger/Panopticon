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
using Panopticon.Graphics.Animation;
using Panopticon.Mathematics;
using Panopticon.Settings;
using Clip = Panopticon.Tools.TestHarness.WarscapeAnimatedProof.Clip;
using Session = Panopticon.Tools.TestHarness.WarscapeAnimatedProof.Session;
using Subject = Panopticon.Tools.TestHarness.WarscapeAnimatedProof.Subject;
using Topic = Panopticon.Tools.TestHarness.WarscapeAnimatedProof.Topic;

namespace Panopticon.Tools.TestHarness;

/// <summary>
/// Headless proof of one artillery piece for EMPIRE and NAPOLEON: stills from three orbits and a close-up, the FIRE clip as
/// three fixed-camera stills, a FIRE then RETURN_TO_FIRING_POSITION GIF, the destruction clip as stills and a GIF, a scale
/// capture beside one Generals Ranger, and a text report. Shared core; the title adapters supply the unit and title.
/// Output: <c>artifacts/proofs/c13g/&lt;stamp&gt;-&lt;title&gt;/</c> with <c>c13g-&lt;stamp&gt;-&lt;title&gt;-&lt;subject&gt;</c> files.
/// </summary>
/// <remarks>
/// Importer output is in source metres. The proof applies <see cref="EngineUnitsPerMetre"/> to the world matrices it renders
/// with and to nothing else. Each topic runs in a fresh <see cref="Session"/>. The GIF sequence and the report are in
/// <see cref="WarscapeArtillerySequence"/> and <see cref="WarscapeArtilleryReport"/>.
/// </remarks>
internal static class WarscapeArtilleryProof
{
    internal const string FilePrefix = "c13g";
    internal const string OutputRoot = "c13g";

    /// <summary>Engine units per source metre. Inferred calibration, applied by the proof only.</summary>
    internal const float EngineUnitsPerMetre = 2.474f;

    internal const string PieceName = "artillery";
    internal const string StandSlot = "STAND";
    internal const string FireSlot = "FIRE";
    internal const string ReturnSlot = "RETURN_TO_FIRING_POSITION";
    internal const string LeftWheelBone = "bone_leftwheel";
    internal const string RightWheelBone = "bone_rightwheel";

    internal const float FieldOfViewRadians = 0.45f;
    internal const int SingleSize = 1024;

    private const float LongLensFovRadians = 0.05f;
    private const float FrontOrbit = 0f;
    private const float SideOrbit = MathF.PI / 2f;
    private const float ThreeQuarterOrbit = MathF.PI / 4f;
    private const float StillElevation = 0.1f;
    private const float CloseUpElevation = MathF.PI / 6f;
    private const string BarrelBone = "bone_barrel";
    private const float ScaleGapFactor = 0.25f;
    private const float OriginFeetToleranceUnits = 0.05f;

    private static readonly string[] WheelBones = { LeftWheelBone, RightWheelBone };

    /// <summary>One title's inputs: slug and label, the data and other-title variables, the unit, and the title.</summary>
    internal sealed record ArtilleryProofTitle(
        string Slug,
        string Label,
        string DataVariable,
        string OtherVariable,
        string Unit,
        WarscapeTitle Title);

    /// <summary>Run settings shared by every topic.</summary>
    internal sealed record ArtilleryRun(
        GameInstallation Installation,
        TestHarnessConfig Config,
        string DataDirectory,
        string OutputDirectory,
        string Stamp,
        ITestHarnessReporter Reporter,
        ArtilleryProofTitle Title,
        List<string> Hashes);

    /// <summary>The intact piece: its model, runtime model, binding, diagnostics, and the loaded STAND clip.</summary>
    internal sealed record Piece(
        ImportedModel Model,
        Model Runtime,
        WarscapeArtilleryBinding Binding,
        ExternalImportDiagnostics Diagnostics,
        WarscapeArtilleryComposer Composer,
        Clip Stand);

    /// <summary>The destroyed piece and its clip, materialized.</summary>
    internal sealed record DestructionPiece(ImportedModel Model, Model Runtime, ModelAnimation Animation, float[] Times);

    /// <summary>Runs every topic for one title. Returns 0 when every check passes, 1 for a setup error, 5 when a check fails.</summary>
    internal static int Run(GameInstallation installation, TestHarnessConfig config, ITestHarnessReporter reporter, ArtilleryProofTitle title)
    {
        ArgumentNullException.ThrowIfNull(installation);
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(reporter);
        ArgumentNullException.ThrowIfNull(title);

        string? root = Environment.GetEnvironmentVariable(title.DataVariable);
        if (string.IsNullOrWhiteSpace(root))
        {
            reporter.Error($"Set {title.DataVariable} to the {title.Label} install root with a data directory.");
            return 1;
        }

        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(title.OtherVariable)))
        {
            reporter.Error($"Unset {title.OtherVariable}; this proof runs {title.Label} only.");
            return 1;
        }

        string dataDirectory = Path.Combine(root, "data");
        if (!Directory.Exists(dataDirectory))
        {
            reporter.Error($"{title.DataVariable}: no data directory at '{dataDirectory}'.");
            return 1;
        }

        string stamp = DateTime.Now.ToString("yyyyMMdd'T'HHmmss", CultureInfo.InvariantCulture);
        string outputDirectory = Path.Combine("artifacts", "proofs", OutputRoot, $"{stamp}-{title.Slug}");
        if (Directory.Exists(outputDirectory))
        {
            reporter.Error($"Output directory '{outputDirectory}' already exists; refusing to overwrite.");
            return 1;
        }

        Directory.CreateDirectory(outputDirectory);
        var run = new ArtilleryRun(
            installation,
            config,
            dataDirectory,
            outputDirectory,
            stamp,
            reporter,
            title,
            new List<string> { "topic\tfile\tsha256" });
        reporter.Info(
            $"c13g {title.Label} run {stamp}: unit {title.Unit}, {EngineUnitsPerMetre.ToString("0.000", CultureInfo.InvariantCulture)} engine units per source metre (inferred).");

        var failures = 0;
        failures += Guard("front", () => Still(run, "front", FrontOrbit), reporter);
        failures += Guard("side", () => Still(run, "side", SideOrbit), reporter);
        failures += Guard("three-quarter", () => Still(run, "three-quarter", ThreeQuarterOrbit), reporter);
        failures += Guard("closeup", () => CloseUp(run), reporter);
        failures += Guard("fire-first", () => FireStill(run, "fire-first", 0), reporter);
        failures += Guard("fire-middle", () => FireStill(run, "fire-middle", 1), reporter);
        failures += Guard("fire-last", () => FireStill(run, "fire-last", 2), reporter);
        failures += Guard("fire-return", () => FireGif(run), reporter);
        failures += Guard("destruction-first", () => DestructionStill(run, "destruction-first", 0), reporter);
        failures += Guard("destruction-middle", () => DestructionStill(run, "destruction-middle", 1), reporter);
        failures += Guard("destruction-last", () => DestructionStill(run, "destruction-last", 2), reporter);
        failures += Guard("destruction", () => DestructionGif(run), reporter);
        failures += Guard("scale", () => ScaleBesideRanger(run), reporter);
        failures += Guard("report", () => WarscapeArtilleryReport.Write(run), reporter);

        File.WriteAllLines(Path.Combine(outputDirectory, "hashes.tsv"), run.Hashes);
        reporter.Info($"c13g {title.Label} run {stamp}: {failures} failed check(s); outputs in '{outputDirectory}'.");
        return failures == 0 ? 0 : 5;
    }

    // ---- topics -----------------------------------------------------------------------------------------------------

    /// <summary>A still of the STAND pose from one orbit.</summary>
    private static int Still(ArtilleryRun run, string slug, float orbit)
    {
        using var session = new Session(run.Installation, run.Config, run.DataDirectory);
        var failures = 0;
        Piece? piece = Compose(session, run, ref failures);
        if (piece is null)
        {
            return failures;
        }

        var topic = new Topic(
            slug,
            false,
            [Posed(piece.Model, piece.Runtime, piece.Stand.Runtime)],
            [0f],
            orbit,
            StillElevation,
            FieldOfViewRadians,
            SingleSize,
            SingleSize,
            0,
            GroundComparison: true);
        return failures + WarscapeAnimatedProof.RunTopic(session, topic, run.OutputDirectory, run.Title.Slug, run.Stamp, EngineUnitsPerMetre, run.Reporter, run.Hashes, FilePrefix);
    }

    /// <summary>
    /// A three-quarter still framed on the barrel and carriage: the box of every sub-object that is not a wheel, with the
    /// pixel checks limited to those sub-objects.
    /// </summary>
    private static int CloseUp(ArtilleryRun run)
    {
        using var session = new Session(run.Installation, run.Config, run.DataDirectory);
        var failures = 0;
        Piece? piece = Compose(session, run, ref failures);
        if (piece is null)
        {
            return failures;
        }

        Subject subject = Posed(piece.Model, piece.Runtime, piece.Stand.Runtime);
        Vector3[][] parts = WarscapeAnimatedProof.SubObjectPoints(session, subject, 0f);
        var barrel = Enumerable.Range(0, piece.Model.SubObjects.Count)
            .Where(k => BoneNameOf(piece.Model, piece.Model.SubObjects[k]) == BarrelBone)
            .ToList();
        if (barrel.Count == 0)
        {
            run.Reporter.Error($"closeup: no sub-object on bone '{BarrelBone}'.");
            return failures + 1;
        }

        var barrelPoints = barrel.SelectMany(k => parts[k]).ToList();
        AxisAlignedBoundingBox fit = AxisAlignedBoundingBox.CreateFromPoints(barrelPoints);
        run.Reporter.Info($"closeup: fit to {barrel.Count} sub-object(s) on '{BarrelBone}', {barrelPoints.Count} points.");
        var topic = new Topic(
            "closeup-barrel",
            false,
            [subject],
            [0f],
            ThreeQuarterOrbit,
            CloseUpElevation,
            FieldOfViewRadians,
            SingleSize,
            SingleSize,
            0,
            GroundComparison: true,
            CheckFilter: sub => BoneNameOf(piece.Model, sub) == BarrelBone,
            FitBox: fit);
        return failures + WarscapeAnimatedProof.RunTopic(session, topic, run.OutputDirectory, run.Title.Slug, run.Stamp, EngineUnitsPerMetre, run.Reporter, run.Hashes, FilePrefix);
    }

    /// <summary>One still of the FIRE clip from the side, on the camera fitted over the FIRE and RETURN travel.</summary>
    private static int FireStill(ArtilleryRun run, string slug, int which)
    {
        using var session = new Session(run.Installation, run.Config, run.DataDirectory);
        var failures = 0;
        Piece? piece = Compose(session, run, ref failures);
        if (piece is null)
        {
            return failures;
        }

        Clip? fire = Slot(run, piece, FireSlot, ref failures);
        Clip? ret = Slot(run, piece, ReturnSlot, ref failures);
        if (fire is null || ret is null)
        {
            return failures;
        }

        AxisAlignedBoundingBox fit = TravelBox(session, piece, fire, ret);
        var index = which switch
        {
            0 => 0,
            1 => fire.Times.Length / 2,
            _ => fire.Times.Length - 1,
        };
        var topic = new Topic(
            slug,
            false,
            [Posed(piece.Model, piece.Runtime, fire.Runtime)],
            [fire.Times[index]],
            SideOrbit,
            StillElevation,
            FieldOfViewRadians,
            SingleSize,
            SingleSize,
            0,
            GroundComparison: true,
            FitBox: fit);
        run.Reporter.Info($"{slug}: FIRE t={fire.Times[index]:0.00} s (frame {index} of {fire.Times.Length}).");
        return failures + WarscapeAnimatedProof.RunTopic(session, topic, run.OutputDirectory, run.Title.Slug, run.Stamp, EngineUnitsPerMetre, run.Reporter, run.Hashes, FilePrefix);
    }

    /// <summary>A side GIF of FIRE followed by RETURN_TO_FIRING_POSITION, on the fixed travel camera.</summary>
    private static int FireGif(ArtilleryRun run)
    {
        using var session = new Session(run.Installation, run.Config, run.DataDirectory);
        var failures = 0;
        Piece? piece = Compose(session, run, ref failures);
        if (piece is null)
        {
            return failures;
        }

        Clip? fire = Slot(run, piece, FireSlot, ref failures);
        Clip? ret = Slot(run, piece, ReturnSlot, ref failures);
        if (fire is null || ret is null)
        {
            return failures;
        }

        AxisAlignedBoundingBox fit = TravelBox(session, piece, fire, ret);
        var segments = new List<WarscapeArtillerySequence.Segment>
        {
            new(fire.Runtime, fire.Times),
            new(ret.Runtime, ret.Times),
        };
        return failures + WarscapeArtillerySequence.WriteGif(session, run, "fire-return", piece.Model, piece.Runtime, segments, fit, SideOrbit, StillElevation);
    }

    /// <summary>One still of the destruction clip from the three-quarter orbit, on the camera fitted over every frame.</summary>
    private static int DestructionStill(ArtilleryRun run, string slug, int which)
    {
        using var session = new Session(run.Installation, run.Config, run.DataDirectory);
        var failures = 0;
        DestructionPiece? destroyed = LoadDestruction(session, run, ref failures);
        if (destroyed is null)
        {
            return failures;
        }

        AxisAlignedBoundingBox fit = BoxOver(session, new[] { (Posed(destroyed.Model, destroyed.Runtime, destroyed.Animation), destroyed.Times) });
        var index = which switch
        {
            0 => 0,
            1 => destroyed.Times.Length / 2,
            _ => destroyed.Times.Length - 1,
        };
        var topic = new Topic(
            slug,
            false,
            [Posed(destroyed.Model, destroyed.Runtime, destroyed.Animation)],
            [destroyed.Times[index]],
            ThreeQuarterOrbit,
            StillElevation,
            FieldOfViewRadians,
            SingleSize,
            SingleSize,
            0,
            GroundComparison: true,
            FitBox: fit);
        run.Reporter.Info($"{slug}: destruction t={destroyed.Times[index]:0.00} s (frame {index} of {destroyed.Times.Length}).");
        return failures + WarscapeAnimatedProof.RunTopic(session, topic, run.OutputDirectory, run.Title.Slug, run.Stamp, EngineUnitsPerMetre, run.Reporter, run.Hashes, FilePrefix);
    }

    /// <summary>A three-quarter GIF of the destruction clip on the fixed camera.</summary>
    private static int DestructionGif(ArtilleryRun run)
    {
        using var session = new Session(run.Installation, run.Config, run.DataDirectory);
        var failures = 0;
        DestructionPiece? destroyed = LoadDestruction(session, run, ref failures);
        if (destroyed is null)
        {
            return failures;
        }

        AxisAlignedBoundingBox fit = BoxOver(session, new[] { (Posed(destroyed.Model, destroyed.Runtime, destroyed.Animation), destroyed.Times) });
        var segments = new List<WarscapeArtillerySequence.Segment> { new(destroyed.Animation, destroyed.Times) };
        return failures + WarscapeArtillerySequence.WriteGif(session, run, "destruction", destroyed.Model, destroyed.Runtime, segments, fit, ThreeQuarterOrbit, StillElevation);
    }

    /// <summary>The STAND pose beside one Generals Ranger on the ground, from the front, with the long-lens field of view.</summary>
    private static int ScaleBesideRanger(ArtilleryRun run)
    {
        using var session = new Session(run.Installation, run.Config, run.DataDirectory);
        var failures = 0;
        Piece? piece = Compose(session, run, ref failures);
        if (piece is null)
        {
            return failures;
        }

        Model? ranger = session.Game.AssetStore.Models.GetByName(WarscapeUnitProofScenario.RangerModelName);
        if (ranger is null)
        {
            run.Reporter.Error($"scale: no Generals Ranger '{WarscapeUnitProofScenario.RangerModelName}' model.");
            return failures + 1;
        }

        AxisAlignedBoundingBox rangerBounds = StandaloneModelCapture.ComputeGeometryBounds(session.Game, ranger, out _);
        if (MathF.Abs(rangerBounds.Min.Z) > OriginFeetToleranceUnits)
        {
            run.Reporter.Error("scale: Generals Ranger origin is not at its feet.");
            failures++;
        }

        Subject subject = Posed(piece.Model, piece.Runtime, piece.Stand.Runtime);
        var soldierPoints = WarscapeAnimatedProof.SubObjectPoints(session, subject, 0f).SelectMany(part => part).ToList();
        AxisAlignedBoundingBox artilleryBox = AxisAlignedBoundingBox.CreateFromPoints(soldierPoints);
        var rangerHeight = rangerBounds.Max.Z - rangerBounds.Min.Z;
        var gap = rangerHeight * ScaleGapFactor;
        var rangerShift = artilleryBox.Min.Y - gap - rangerBounds.Max.Y;
        Matrix4x4 rangerWorld = Matrix4x4.CreateTranslation(0f, rangerShift, 0f);
        var rangerPoints = WarscapeUnitProofScenario.Corners(rangerBounds).Select(p => Vector3.Transform(p, rangerWorld)).ToList();
        run.Reporter.Info(
            $"scale: Generals Ranger height {rangerHeight:0.0000} engine units; artillery length {artilleryBox.Max.X - artilleryBox.Min.X:0.0000} engine units; " +
            $"gap {gap:0.0000} engine units.");

        var subjects = new List<Subject>
        {
            subject,
            new("Generals Ranger", ranger, null, null, rangerWorld, rangerPoints),
        };
        var topic = new Topic(
            "scale-beside-generals-ranger",
            false,
            subjects,
            [0f],
            FrontOrbit,
            0f,
            LongLensFovRadians,
            SingleSize,
            SingleSize,
            0,
            GroundComparison: true);
        return failures + WarscapeAnimatedProof.RunTopic(session, topic, run.OutputDirectory, run.Title.Slug, run.Stamp, EngineUnitsPerMetre, run.Reporter, run.Hashes, FilePrefix);
    }

    // ---- composition ------------------------------------------------------------------------------------------------

    /// <summary>Resolves the unit, composes the intact piece on the STAND pose, and loads the STAND clip. Null after a counted failure.</summary>
    internal static Piece? Compose(Session session, ArtilleryRun run, ref int failures)
    {
        var diagnostics = new ExternalImportDiagnostics();
        var composer = new WarscapeArtilleryComposer(session.Packs, run.Title.Title, diagnostics);
        var resolved = composer.Resolve(run.Title.Unit);
        if (!resolved.IsBound)
        {
            run.Reporter.Error($"{run.Title.Label}: unit '{run.Title.Unit}' does not resolve: {resolved.Reason}");
            failures++;
            return null;
        }

        WarscapeArtilleryBinding binding = resolved.Value!;
        var composed = composer.Compose(run.Title.Unit);
        if (!composed.IsBound)
        {
            run.Reporter.Error($"{run.Title.Label}: unit '{run.Title.Unit}' does not compose: {composed.Reason}");
            failures++;
            return null;
        }

        ImportedModel model = composed.Value!;
        Model runtime = ImportedModelMaterializer.MaterializeModel(model, session.Context);
        Clip? stand = ComposerClip(run, composer, binding, model, StandSlot, ref failures);
        if (stand is null)
        {
            return null;
        }

        run.Reporter.Info(
            $"{run.Title.Label}: unit '{binding.UnitKey}' gun '{binding.GunType}' model '{binding.Model}' textures '{binding.TextureDirectory}' " +
            $"LOD 1 '{binding.Lods[0].Path}', {model.SubObjects.Count} sub-objects.");
        return new Piece(model, runtime, binding, diagnostics, composer, stand);
    }

    /// <summary>
    /// One bound animation slot, imported through the composer so that every engine clip binds to the STAND clip's frame 0.
    /// Null after a counted failure.
    /// </summary>
    internal static Clip? Slot(ArtilleryRun run, Piece piece, string slot, ref int failures)
    {
        return ComposerClip(run, piece.Composer, piece.Binding, piece.Model, slot, ref failures);
    }

    /// <summary>
    /// Imports one slot with <see cref="WarscapeArtilleryComposer.ImportSlot"/>, materializes it, and checks that every channel
    /// target is exactly one bone of the model. Null after a counted failure.
    /// </summary>
    private static Clip? ComposerClip(
        ArtilleryRun run,
        WarscapeArtilleryComposer composer,
        WarscapeArtilleryBinding binding,
        ImportedModel model,
        string slot,
        ref int failures)
    {
        var outcome = composer.ImportSlot(run.Title.Unit, slot);
        if (!outcome.IsBound)
        {
            run.Reporter.Error($"slot '{slot}' is not bound: {outcome.Reason}.");
            failures++;
            return null;
        }

        ImportedAnimation imported = outcome.Value!;
        var bones = model.Skeleton.Bones;
        var targets = imported.Channels.Select(channel => channel.Target.BoneName).Distinct(StringComparer.Ordinal).ToList();
        var missing = targets.Count(target => !bones.Any(bone => string.Equals(bone.Name, target, StringComparison.Ordinal)));
        var ambiguous = targets.Count(target => bones.Count(bone => string.Equals(bone.Name, target, StringComparison.Ordinal)) > 1);
        var path = binding.Slots.TryGetValue(slot, out var bound) ? bound.Variants[0].File.Path : slot;
        run.Reporter.Info(
            $"clip '{slot}' '{path}': duration {imported.Duration.TotalSeconds.ToString("F3", CultureInfo.InvariantCulture)} s, " +
            $"channels {imported.Channels.Count}, targets {targets.Count}, missing {missing}, ambiguous {ambiguous}; bound to the STAND frame 0.");
        if (missing > 0 || ambiguous > 0)
        {
            run.Reporter.Error($"clip '{path}' does not bind to the model skeleton: missing {missing}, ambiguous {ambiguous}.");
            failures++;
            return null;
        }

        return new Clip(path, imported, ImportedAnimationMaterializer.Materialize(imported), WarscapeAnimatedProof.FrameTimes(imported.Duration));
    }

    /// <summary>Composes the destroyed piece and materializes its model and clip. Null after a counted failure.</summary>
    private static DestructionPiece? LoadDestruction(Session session, ArtilleryRun run, ref int failures)
    {
        var composer = new WarscapeArtilleryComposer(session.Packs, run.Title.Title, new ExternalImportDiagnostics());
        var outcome = composer.ComposeDestruction(run.Title.Unit);
        if (!outcome.IsBound)
        {
            run.Reporter.Error($"{run.Title.Label}: destruction does not compose: {outcome.Reason}");
            failures++;
            return null;
        }

        WarscapeDestructionPiece destroyed = outcome.Value!;
        var missing = destroyed.Animation.Channels
            .Select(channel => channel.Target.BoneName)
            .Distinct(StringComparer.Ordinal)
            .Count(name => !destroyed.Model.Skeleton.Bones.Any(bone => string.Equals(bone.Name, name, StringComparison.Ordinal)));
        run.Reporter.Info(
            $"destruction: {destroyed.Animation.Channels.Count} clip channel(s), missing bone targets {missing}, duration {destroyed.Animation.Duration.TotalSeconds.ToString("F3", CultureInfo.InvariantCulture)} s.");
        if (missing > 0)
        {
            run.Reporter.Error($"destruction: {missing} clip bone target(s) are not bones of the destroyed model.");
            failures++;
            return null;
        }

        Model runtime = ImportedModelMaterializer.MaterializeModel(destroyed.Model, session.Context);
        ModelAnimation animation = ImportedAnimationMaterializer.Materialize(destroyed.Animation);
        return new DestructionPiece(destroyed.Model, runtime, animation, WarscapeAnimatedProof.FrameTimes(destroyed.Animation.Duration));
    }

    // ---- helpers ----------------------------------------------------------------------------------------------------

    /// <summary>The piece at the engine scale, playing an animation (null plays the bind).</summary>
    internal static Subject Posed(ImportedModel model, Model runtime, ModelAnimation? animation)
    {
        return new Subject(PieceName, runtime, model, animation, Matrix4x4.CreateScale(EngineUnitsPerMetre));
    }

    /// <summary>The box of the engine-posed points of each subject over its own times.</summary>
    private static AxisAlignedBoundingBox BoxOver(Session session, IEnumerable<(Subject Subject, float[] Times)> samples)
    {
        var points = new List<Vector3>();
        foreach (var (subject, times) in samples)
        {
            foreach (var seconds in times)
            {
                foreach (Vector3[] part in WarscapeAnimatedProof.SubObjectPoints(session, subject, seconds))
                {
                    points.AddRange(part);
                }
            }
        }

        return AxisAlignedBoundingBox.CreateFromPoints(points);
    }

    /// <summary>The fixed camera box over the FIRE and RETURN travel, so every FIRE and sequence frame stays in view.</summary>
    private static AxisAlignedBoundingBox TravelBox(Session session, Piece piece, Clip fire, Clip ret)
    {
        return BoxOver(session, new[]
        {
            (Posed(piece.Model, piece.Runtime, fire.Runtime), fire.Times),
            (Posed(piece.Model, piece.Runtime, ret.Runtime), ret.Times),
        });
    }

    /// <summary>True for the sub-objects posed on a wheel bone.</summary>
    internal static bool IsWheel(ImportedModel model, ImportedSubObject sub)
    {
        if (sub.ParentBoneIndex < 0 || sub.ParentBoneIndex >= model.Skeleton.Bones.Count)
        {
            return false;
        }

        return WheelBones.Contains(model.Skeleton.Bones[sub.ParentBoneIndex].Name, StringComparer.Ordinal);
    }

    /// <summary>The name of the bone a sub-object is posed on, or an empty string when the index is out of range.</summary>
    private static string BoneNameOf(ImportedModel model, ImportedSubObject sub)
    {
        if (sub.ParentBoneIndex < 0 || sub.ParentBoneIndex >= model.Skeleton.Bones.Count)
        {
            return string.Empty;
        }

        return model.Skeleton.Bones[sub.ParentBoneIndex].Name;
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

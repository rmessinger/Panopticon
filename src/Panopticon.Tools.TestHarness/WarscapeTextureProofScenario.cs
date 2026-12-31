using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Security.Cryptography;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.Warscape;
using Panopticon.Content.Loaders;
using Panopticon.Data;
using Panopticon.Data.Map;
using Panopticon.Graphics;
using Panopticon.Graphics.Shaders;
using Panopticon.Mathematics;
using Panopticon.Settings;
using Veldrid;

namespace Panopticon.Tools.TestHarness;

/// <summary>
/// Headless texture proof for the EMPIRE and NAPOLEON bindings (normal maps, BGRA diffuse, faction colour). Captures the
/// composed soldiers in bind pose and three legacy rigid models, one fresh <see cref="WarscapeAnimatedProof.Session"/> per
/// capture. The variant label (<c>C13E_VARIANT</c>, default <c>with</c>) names the output and selects whether the binding
/// checks fail the run. Output: <c>artifacts/proofs/c13e/c13e-&lt;stamp&gt;-&lt;title&gt;-&lt;slug&gt;-&lt;view&gt;-&lt;variant&gt;.png</c>.
/// </summary>
internal static class WarscapeTextureProofScenario
{
    private const string Prefix = "c13e";
    private const string VariantVariable = "C13E_VARIANT";
    private const string DefaultVariant = "with";
    private const string EmpireDataVariable = "EMPIRE_TOTAL_WAR_PATH";
    private const string NapoleonDataVariable = "NAPOLEON_TOTAL_WAR_PATH";
    private const string EmpireUnit = "euro_line_infantry";
    private const string NapoleonUnit = "Inf_Line_French_Fusiliers";
    private const string NapoleonFaction = "france";
    private const string EmpireTitle = "empire";
    private const string NapoleonTitle = "napoleon";
    private const string SoldierSlug = "soldier";
    private const string FrontView = "front";
    private const string HeadChestView = "head-chest";
    private const string ThreeQuarterView = "three-quarter";
    private const string BackView = "back";
    private const float BackOrbit = MathF.PI;

    // Same direction and colour as ThreeKingdomsStaticProofScenario.CreateProofLighting, with ambient lowered so that
    // surface relief reads. Kept local so the THREE KINGDOMS proof is unchanged.
    private const float ProofAmbient = 0.35f;
    private const int Seed = 1;
    private const int SoldierIndex = 0;
    private const int CaptureSide = 1024;
    private const float LongLensFov = 0.05f;
    private const float RigidFov = 0.45f;
    private const float RigidElevation = 0.25f;
    private const float ThreeQuarterOrbit = MathF.PI / 4f;
    private const float FrontOrbit = 0f;
    private const float HeadChestOrbit = 20f * MathF.PI / 180f;

    // Head and upper chest: source z from 1.2 m up, and within the torso half-width either side of the centre line, so the
    // outstretched arms fall outside the fit. Source metres, scaled at use.
    private const float HeadChestLowMetres = 1.2f;
    private const float TorsoHalfWidthMetres = 0.25f;

    private static readonly float Scale = WarscapeStaticProofScenario.MetreCalibration;

    /// <summary>Runs every capture. Returns 0 when every check passes, 1 for a setup error, 5 when a check fails.</summary>
    public static int Run(GameInstallation installation, TestHarnessConfig config, ITestHarnessReporter reporter)
    {
        ArgumentNullException.ThrowIfNull(installation);
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(reporter);

        string variant = (Environment.GetEnvironmentVariable(VariantVariable) ?? DefaultVariant).Trim();
        if (variant is not ("with" or "without"))
        {
            reporter.Error($"{VariantVariable} must be 'with' or 'without', not '{variant}'.");
            return 1;
        }

        string? empireRoot = Environment.GetEnvironmentVariable(EmpireDataVariable);
        string? napoleonRoot = Environment.GetEnvironmentVariable(NapoleonDataVariable);
        if (string.IsNullOrWhiteSpace(empireRoot) || string.IsNullOrWhiteSpace(napoleonRoot))
        {
            reporter.Error($"Set {EmpireDataVariable} and {NapoleonDataVariable} to title install roots with a data directory.");
            return 1;
        }

        string empireData = Path.Combine(empireRoot, "data");
        string napoleonData = Path.Combine(napoleonRoot, "data");
        if (!Directory.Exists(empireData) || !Directory.Exists(napoleonData))
        {
            reporter.Error($"No data directory at '{empireData}' or '{napoleonData}'.");
            return 1;
        }

        Directory.CreateDirectory(OutputDirectory);
        string stamp = DateTime.Now.ToString("yyyyMMdd'T'HHmmss", CultureInfo.InvariantCulture);
        reporter.Info($"variant '{variant}'; stamp {stamp}; metre calibration {Scale:0.000} units per metre.");

        var failures = 0;
        failures += CaptureSoldier(installation, config, reporter, EmpireTitle, empireData, stamp, variant, FrontView);
        failures += CaptureSoldier(installation, config, reporter, EmpireTitle, empireData, stamp, variant, HeadChestView);
        failures += CaptureSoldier(installation, config, reporter, NapoleonTitle, napoleonData, stamp, variant, FrontView);
        failures += CaptureSoldier(installation, config, reporter, NapoleonTitle, napoleonData, stamp, variant, HeadChestView);
        const string agentPath = "rigidmodels/campaignbuildings/campaignagenticons/agent_id_britain.rigid_model";
        failures += CaptureRigid(installation, config, reporter, EmpireTitle, empireData, agentPath, "bgra", stamp, variant,
            BackView, BackOrbit);
        failures += CaptureRigid(installation, config, reporter, NapoleonTitle, napoleonData,
            "rigidmodels/campaignbuildings/buildings/eu/eu_town_education_lvl3_religious.rigid_model", "bgra", stamp, variant,
            ThreeQuarterView, ThreeQuarterOrbit);
        failures += CaptureRigid(installation, config, reporter, EmpireTitle, empireData,
            "rigidmodels/buildings/american_church/american_church_piece01_destruct01_lod01.rigid_model", "church-a", stamp, variant,
            ThreeQuarterView, ThreeQuarterOrbit);
        failures += CaptureRigid(installation, config, reporter, EmpireTitle, empireData,
            "rigidmodels/buildings/east_euro_church/east_euro_church_piece01_destruct01_lod01.rigid_model", "church-b", stamp, variant,
            ThreeQuarterView, ThreeQuarterOrbit);

        reporter.Info($"{failures} failed check(s).");
        return failures == 0 ? 0 : 5;
    }

    private static string OutputDirectory => Path.Combine("artifacts", "proofs", Prefix);

    /// <summary>One composed soldier: the model, the weapon sub-object name, whether that weapon must carry a normal map, and log lines.</summary>
    private sealed record ComposedFigure(ImportedModel Model, string? WeaponSubObject, bool WeaponNeedsNormal, IReadOnlyList<string> Lines);

    private static int CaptureSoldier(
        GameInstallation installation,
        TestHarnessConfig config,
        ITestHarnessReporter reporter,
        string title,
        string dataDirectory,
        string stamp,
        string variant,
        string view)
    {
        string path = OutputPath(stamp, title, SoldierSlug, view, variant);
        if (File.Exists(path))
        {
            reporter.Error($"Refusing to overwrite existing capture '{path}'.");
            return 1;
        }

        using var session = new WarscapeAnimatedProof.Session(installation, config, dataDirectory);
        var diagnostics = new ExternalImportDiagnostics();
        ComposedFigure figure;
        try
        {
            figure = title == EmpireTitle ? ComposeEmpire(session, diagnostics) : ComposeNapoleon(session, diagnostics);
        }
        catch (Exception exception) when (exception is InvalidDataException or NotSupportedException or ArgumentException)
        {
            reporter.Error($"{title} soldier composition failed: {exception.Message}");
            return 1;
        }

        var failures = 0;
        reporter.Info($"{title} {SoldierSlug} {view}: variant '{variant}'.");
        foreach (string line in figure.Lines)
        {
            reporter.Info($"{title} {SoldierSlug}: {line}");
        }

        failures += LogDiagnostics($"{title} {SoldierSlug}", diagnostics, reporter, texturesAreFailures: true);
        failures += CheckBindings($"{title} {SoldierSlug}", figure.Model, figure.WeaponSubObject, figure.WeaponNeedsNormal, requireNormal: true,
            enforce: variant == "with", reporter);
        failures += CheckMissingTextures($"{title} {SoldierSlug}", session, figure.Model, reporter);

        ImportedModel model = figure.Model;
        Model runtime = ImportedModelMaterializer.MaterializeModel(model, session.Context);
        var subject = new WarscapeAnimatedProof.Subject(SoldierSlug, runtime, model, null, Matrix4x4.CreateScale(Scale));
        List<Vector3> all = Flatten(WarscapeAnimatedProof.SubObjectPoints(session, subject, 0f));
        if (all.Count == 0)
        {
            reporter.Error($"{title} {SoldierSlug}: no points.");
            return failures + 1;
        }

        IReadOnlyList<Vector3> fit = all;
        float orbit = FrontOrbit;
        if (view == HeadChestView)
        {
            orbit = HeadChestOrbit;
            fit = all.Where(p => p.Z >= HeadChestLowMetres * Scale && MathF.Abs(p.Y) <= TorsoHalfWidthMetres * Scale).ToList();
            if (fit.Count == 0)
            {
                reporter.Error($"{title} {SoldierSlug}: no points in the head and chest region.");
                return failures + 1;
            }

            reporter.Info(
                $"{title} {SoldierSlug} head-chest fit: {fit.Count} of {all.Count} points; " +
                $"z {Metres(fit.Min(p => p.Z)):0.000}..{Metres(fit.Max(p => p.Z)):0.000} m, " +
                $"y {Metres(fit.Min(p => p.Y)):0.000}..{Metres(fit.Max(p => p.Y)):0.000} m.");
        }

        return failures + (RenderShot(session, subject, all, fit, orbit, LongLensFov, path, reporter) ? 0 : 1);
    }

    private static int CaptureRigid(
        GameInstallation installation,
        TestHarnessConfig config,
        ITestHarnessReporter reporter,
        string title,
        string dataDirectory,
        string modelPath,
        string slug,
        string stamp,
        string variant,
        string view,
        float orbit)
    {
        string path = OutputPath(stamp, title, slug, view, variant);
        if (File.Exists(path))
        {
            reporter.Error($"Refusing to overwrite existing capture '{path}'.");
            return 1;
        }

        using var session = new WarscapeAnimatedProof.Session(installation, config, dataDirectory);
        var diagnostics = new ExternalImportDiagnostics();
        ImportedModel imported;
        try
        {
            imported = new WarscapeRigidModelImporter(diagnostics).ImportModel(modelPath, session.ImportContext)
                ?? throw new InvalidDataException($"Import returned no model for '{modelPath}'.");
        }
        catch (Exception exception) when (exception is InvalidDataException or NotSupportedException or ArgumentException)
        {
            reporter.Error($"{title} {slug} import failed for '{modelPath}': {exception.Message}");
            return 1;
        }

        var failures = 0;
        reporter.Info($"{title} {slug} {view}: '{modelPath}', variant '{variant}'.");
        failures += LogDiagnostics($"{title} {slug}", diagnostics, reporter, texturesAreFailures: false);
        failures += CheckBindings($"{title} {slug}", imported, null, false, requireNormal: false, enforce: variant == "with", reporter);
        failures += CheckMissingTextures($"{title} {slug}", session, imported, reporter);

        Model runtime = ImportedModelMaterializer.MaterializeModel(imported, session.Context);
        var subject = new WarscapeAnimatedProof.Subject(slug, runtime, imported, null, Matrix4x4.CreateScale(Scale));
        List<Vector3> all = Flatten(WarscapeAnimatedProof.SubObjectPoints(session, subject, 0f));
        if (all.Count == 0)
        {
            reporter.Error($"{title} {slug}: no points.");
            return failures + 1;
        }

        AxisAlignedBoundingBox bounds = AxisAlignedBoundingBox.CreateFromPoints(all);
        reporter.Info($"{title} {slug}: source bounds {Metres(bounds.Min.X):0.000},{Metres(bounds.Min.Y):0.000},{Metres(bounds.Min.Z):0.000} .. "
            + $"{Metres(bounds.Max.X):0.000},{Metres(bounds.Max.Y):0.000},{Metres(bounds.Max.Z):0.000} m.");
        return failures + (RenderShot(session, subject, all, all, orbit, RigidFov, path, reporter) ? 0 : 1);
    }

    /// <summary>
    /// Frames <paramref name="fit"/> at the given orbit and lens, places the near plane in front of <paramref name="all"/>,
    /// renders a discarded warm-up, then writes the PNG. Returns false when a check or the write fails.
    /// </summary>
    private static bool RenderShot(
        WarscapeAnimatedProof.Session session,
        WarscapeAnimatedProof.Subject subject,
        IReadOnlyList<Vector3> all,
        IReadOnlyList<Vector3> fit,
        float orbit,
        float fov,
        string path,
        ITestHarnessReporter reporter)
    {
        string name = Path.GetFileNameWithoutExtension(path);
        StandaloneCaptureCamera camera;
        try
        {
            camera = WarscapeAnimatedProof.FrameCamera(fit, orbit, 0f, fov, CaptureSide, CaptureSide);
        }
        catch (InvalidDataException exception)
        {
            reporter.Error($"{name}: {exception.Message}");
            return false;
        }

        var fitBox = AxisAlignedBoundingBox.CreateFromPoints(fit);
        ThreeKingdomsSquadProof.NearPlaneCheck near = ThreeKingdomsSquadProof.ComputeNearPlane(fitBox, camera, all, Scale);
        reporter.Info(ThreeKingdomsSquadProof.DescribeNearPlane(name, near));
        if (!near.InFront || !near.StepWithinLimit)
        {
            reporter.Error($"{name}: near plane check failed (in front: {near.InFront}; depth step within limit: {near.StepWithinLimit}).");
            return false;
        }

        var options = new StandaloneCaptureOptions(
            Camera: camera,
            Lighting: CreateLighting(camera.OrbitRadians),
            Background: ThreeKingdomsStaticProofScenario.Background,
            CameraFitBounds: fitBox,
            GroundComparison: false,
            NearPlaneDistance: near.Near);
        var size = new Size(CaptureSide, CaptureSide);
        var warmPath = Path.Combine(Path.GetTempPath(), name + "-warmup.png");
        WarscapeAnimatedProof.RenderFrame(session, [subject], 0f, warmPath, size, options);
        File.Delete(warmPath);

        WarscapeAnimatedProof.RenderFrame(session, [subject], 0f, path, size, options);
        if (!File.Exists(path) || new FileInfo(path).Length == 0)
        {
            reporter.Error($"Capture was not written: {path}");
            return false;
        }

        reporter.Info($"Captured {path}");
        reporter.Info($"sha256 {Path.GetFileName(path)} {Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant()}");
        return true;
    }

    private static ComposedFigure ComposeEmpire(WarscapeAnimatedProof.Session session, ExternalImportDiagnostics diagnostics)
    {
        var composer = new EmpireSoldierComposer(session.Packs, diagnostics);
        EmpireComposedSoldier composed = composer.Compose(EmpireUnit, SoldierIndex, Seed, includeWeapon: true, faction: "britain");
        var lines = composed.Parts
            .Select(part => $"pick slot '{part.Slot}' part '{part.PartName}' of {part.ChoiceCount}.")
            .ToList();
        lines.Add(composed.Weapon is null
            ? "weapon none."
            : $"weapon item '{composed.Weapon.Item}' record '{composed.Weapon.RecordName}' bone {composed.Weapon.Bone}.");
        return new ComposedFigure(composed.Model, composed.Weapon?.RecordName, WeaponNeedsNormal: true, lines);
    }

    private static ComposedFigure ComposeNapoleon(WarscapeAnimatedProof.Session session, ExternalImportDiagnostics diagnostics)
    {
        var composer = new NapoleonSoldierComposer(session.Packs, diagnostics);
        NapoleonComposedSoldier composed = composer.Compose(NapoleonUnit, NapoleonFaction, SoldierIndex, Seed, attachWeapon: true);
        var lines = composed.Picks
            .Select(pick => $"pick slot '{pick.Slot}' choice {pick.ChoiceIndex} mesh '{pick.MeshPath}' tinted {pick.Tinted}.")
            .Concat(composed.EmptySlots.Select(slot => $"slot '{slot}' has no part choices."))
            .ToList();
        lines.Add(composed.Weapon is null
            ? "weapon none."
            : $"weapon '{composed.Weapon.Name}' part '{composed.Weapon.PartName}' bone {composed.Weapon.Bone}.");
        return new ComposedFigure(composed.Model, composed.Weapon?.Name, WeaponNeedsNormal: false, lines);
    }

    /// <summary>
    /// Logs every import diagnostic. Returns the count of missing or unsupported textures when <paramref name="texturesAreFailures"/>
    /// is set, since those are defects in every variant.
    /// </summary>
    private static int LogDiagnostics(string label, ExternalImportDiagnostics diagnostics, ITestHarnessReporter reporter, bool texturesAreFailures)
    {
        var failures = 0;
        foreach (ExternalImportDiagnostic entry in diagnostics.Entries)
        {
            reporter.Info($"{label} diagnostic {entry.Status} '{entry.Reason}' slot '{entry.Slot ?? "-"}'.");
            if (texturesAreFailures && entry.Reason is "missing_texture" or "unsupported_dds")
            {
                reporter.Error($"{label}: texture diagnostic '{entry.Reason}' at '{entry.Slot ?? "-"}'.");
                failures++;
            }
        }

        return failures;
    }

    /// <summary>
    /// Logs the bound base colour and normal counts per mesh part. When <paramref name="enforce"/> is set, each part needs a
    /// base colour, and each part needs a normal unless it is the named weapon when <paramref name="weaponNeedsNormal"/> is false.
    /// </summary>
    private static int CheckBindings(
        string label,
        ImportedModel model,
        string? weaponSubObject,
        bool weaponNeedsNormal,
        bool requireNormal,
        bool enforce,
        ITestHarnessReporter reporter)
    {
        var failures = 0;
        var parts = 0;
        var baseBound = 0;
        var normalBound = 0;
        foreach (ImportedSubObject sub in model.SubObjects)
        {
            if (sub.RenderObject is not ImportedMesh mesh)
            {
                continue;
            }

            parts++;
            var hasBase = mesh.Materials.Count > 0 && mesh.Materials.All(m => m.PbrMetallicRoughness?.BaseColorTexture is not null);
            var hasNormal = mesh.Materials.Count > 0 && mesh.Materials.All(m => m.PbrMetallicRoughness?.NormalTexture is not null);
            baseBound += hasBase ? 1 : 0;
            normalBound += hasNormal ? 1 : 0;
            var exemptNormal = !weaponNeedsNormal && weaponSubObject is not null
                && string.Equals(sub.DisplayName, weaponSubObject, StringComparison.Ordinal);
            if (enforce && !hasBase)
            {
                reporter.Error($"{label}: '{sub.DisplayName}' has no bound base colour.");
                failures++;
            }

            if (enforce && requireNormal && !exemptNormal && !hasNormal)
            {
                reporter.Error($"{label}: '{sub.DisplayName}' has no bound normal map.");
                failures++;
            }
        }

        reporter.Info(
            $"{label}: {parts} parts, base colour bound {baseBound}, normal bound {normalBound}" +
            (weaponSubObject is null ? "." : $"; weapon '{weaponSubObject}' normal {(weaponNeedsNormal ? "required" : "not required")}."));
        return failures;
    }

    /// <summary>Counts each bound texture that is missing from the packs. Missing textures fail in every variant.</summary>
    private static int CheckMissingTextures(string label, WarscapeAnimatedProof.Session session, ImportedModel model, ITestHarnessReporter reporter)
    {
        var failures = 0;
        foreach (ImportedTextureBinding binding in Shogun2ProofScenario.EnumerateBindings(model))
        {
            string source = binding.ImageSource.Kind == ImportedImageSourceKind.VirtualPath
                ? binding.ImageSource.VirtualPath
                : $"embedded {binding.ImageSource.DiagnosticName}";
            reporter.Info($"{label} bound {binding.Role}: {source}");
            if (Shogun2ProofScenario.IsMissing(binding, session.ImportContext))
            {
                reporter.Error($"{label} missing texture: {source}");
                failures++;
            }
        }

        return failures;
    }

    private static WorldLighting CreateLighting(float orbitRadians)
    {
        float azimuth = orbitRadians + MathF.PI + MathF.PI / 6f;
        Vector3 direction = Vector3.Normalize(new Vector3(
            MathF.Cos(azimuth) * MathF.Cos(MathF.PI / 6f),
            MathF.Sin(azimuth) * MathF.Cos(MathF.PI / 6f),
            -MathF.Sin(MathF.PI / 6f)));
        var light = new GlobalShaderResources.Light
        {
            Ambient = new Vector3(ProofAmbient),
            Direction = direction,
            Color = new Vector3(1.5f)
        };
        var lights = new GlobalShaderResources.LightingConfiguration { Light0 = light };
        var settings = new LightSettings(lights, lights);
        return new WorldLighting(new Dictionary<TimeOfDay, LightSettings> { [TimeOfDay.Morning] = settings }, TimeOfDay.Morning);
    }

    private static string OutputPath(string stamp, string title, string slug, string view, string variant)
    {
        return Path.Combine(OutputDirectory, $"{Prefix}-{stamp}-{title}-{slug}-{view}-{variant}.png");
    }

    private static List<Vector3> Flatten(Vector3[][] parts)
    {
        return parts.SelectMany(part => part).ToList();
    }

    private static float Metres(float units)
    {
        return units / Scale;
    }
}

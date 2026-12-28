using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.W3d;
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
/// Headless proof of the legacy EMPIRE and NAPOLEON rigid-model importer. Each installed title runs in its own
/// <see cref="Game"/>: one textured model is imported, materialized, and captured from fixed views.
/// </summary>
public static class WarscapeStaticProofScenario
{
    private const string Prefix = "c13b";
    private const float ReferenceHumanHeightMeters = 1.8f;
    private const float CloseFov = 0.45f;
    private const int CaptureSide = 1024;
    private const float FramingDistanceFactor = 2.2f;
    private const float NearPlaneFraction = 0.1f;
    private const float MinimumNearPlane = 0.01f;

    /// <summary>
    /// Metre-to-unit calibration, same value and derivation as the THREE KINGDOMS proof. Inferred, not measured:
    /// it assumes the rigid models' source units are metres and that the 14.61-unit Ranger height applies to them.
    /// The importer applies no scale; this value goes on the world matrix.
    /// </summary>
    internal static readonly float MetreCalibration = W3dLengths.ToMeters(14.61f) / ReferenceHumanHeightMeters;

    public static int Run(GameInstallation installation, TestHarnessConfig config, ITestHarnessReporter reporter)
    {
        ArgumentNullException.ThrowIfNull(installation);
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(reporter);

        IReadOnlyList<WarscapeProofTopic> topics = Topics();
        if (topics.All(topic => string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(topic.EnvironmentVariable))))
        {
            reporter.Error("Set EMPIRE_TOTAL_WAR_PATH and/or NAPOLEON_TOTAL_WAR_PATH to a title install root with a data directory.");
            return 1;
        }

        Directory.CreateDirectory(OutputDirectory);
        string stamp = DateTime.Now.ToString("yyyyMMdd'T'HHmmss", CultureInfo.InvariantCulture);
        int ran = 0;
        int failures = 0;
        foreach (WarscapeProofTopic topic in topics)
        {
            string? root = Environment.GetEnvironmentVariable(topic.EnvironmentVariable);
            if (string.IsNullOrWhiteSpace(root))
            {
                reporter.Info($"{topic.Title}: {topic.EnvironmentVariable} is unset; skipped.");
                continue;
            }

            string dataDirectory = Path.Combine(root, "data");
            if (!Directory.Exists(dataDirectory))
            {
                reporter.Info($"{topic.Title}: no data directory at '{dataDirectory}'; skipped.");
                continue;
            }

            ran++;
            failures += RunTopic(topic, dataDirectory, installation, config, stamp, reporter);
            if (topic.Title == "empire")
            {
                failures += WarscapeUnitProofScenario.Run(installation, config, reporter, dataDirectory, OutputDirectory, stamp, MetreCalibration);
            }
        }

        if (ran == 0)
        {
            reporter.Error("No configured title has a usable data directory; nothing was captured.");
            return 1;
        }

        return failures == 0 ? 0 : 5;
    }

    private static string OutputDirectory => Path.Combine("artifacts", "proofs", Prefix);

    private static IReadOnlyList<WarscapeProofTopic> Topics()
    {
        return
        [
            new WarscapeProofTopic(
                "empire",
                "EMPIRE_TOTAL_WAR_PATH",
                "signpost",
                "rigidmodels/buildings/prop_town_signpost/prop_town_signpost_piece01_destruct01_lod01.rigid_model",
                [
                    new ProofView("front", 0f, 0f),
                    new ProofView("painting", 180f, 0f),
                    new ProofView("three-quarter", 45f, 0.25f),
                ]),
            new WarscapeProofTopic(
                "napoleon",
                "NAPOLEON_TOTAL_WAR_PATH",
                "musket-crate",
                "rigidmodels/buildings/nsc_crate_of_muskets/nsc_crate_of_muskets_piece01_destruct01_lod01.rigid_model",
                [
                    new ProofView("front", 0f, 0f),
                    new ProofView("three-quarter", 45f, 0.25f),
                ]),
        ];
    }

    /// <summary>Runs one title in a fresh Game. Returns the number of failed checks.</summary>
    private static int RunTopic(
        WarscapeProofTopic topic,
        string dataDirectory,
        GameInstallation installation,
        TestHarnessConfig config,
        string stamp,
        ITestHarnessReporter reporter)
    {
        using var game = new Game(installation, config.Renderer, new Configuration { NoAudio = true }, null);
        using var packs = new PackFileSystem(dataDirectory);
        AssetLoadContext current = game.AssetStore.LoadContext;
        var context = new AssetLoadContext(
            new CompositeFileSystem(current.FileSystem, packs), current.Language, current.GraphicsDevice,
            current.StandardGraphicsResources, current.ShaderResources, current.ShaderSetStore, current.AssetStore);
        var importContext = new AssetImportContext(packs, language: null);

        ImportedModel imported;
        var diagnostics = new ExternalImportDiagnostics();
        try
        {
            imported = new WarscapeRigidModelImporter(diagnostics).ImportModel(topic.ModelPath, importContext)
                ?? throw new InvalidDataException($"Import returned no model for '{topic.ModelPath}'.");
        }
        catch (Exception exception)
        {
            reporter.Error($"{topic.Title} import failed for '{topic.ModelPath}': {exception.Message}");
            return 1;
        }

        int failures = CheckTextures(topic, imported, importContext, diagnostics, reporter);

        Model model;
        AxisAlignedBoundingBox bounds;
        try
        {
            model = ImportedModelMaterializer.MaterializeModel(imported, context);
            bounds = StandaloneModelCapture.ComputeGeometryBounds(game, model, out _);
        }
        catch (Exception exception)
        {
            reporter.Error($"{topic.Title} materialization failed: {exception.Message}");
            return failures + 1;
        }

        float scale = MetreCalibration;
        reporter.Info($"{topic.Title} {topic.Slug}: scale {scale:0.000} (metre calibration), source bounds {bounds.Min}..{bounds.Max}.");
        foreach (ProofView view in topic.Views)
        {
            if (!CaptureView(game, model, bounds, context, topic, view, scale, stamp, reporter))
            {
                failures++;
            }
        }

        return failures;
    }

    /// <summary>Counts a failure for each mesh without a bound diffuse texture and each bound texture that is missing.</summary>
    private static int CheckTextures(
        WarscapeProofTopic topic,
        ImportedModel imported,
        AssetImportContext importContext,
        ExternalImportDiagnostics diagnostics,
        ITestHarnessReporter reporter)
    {
        int failures = 0;
        foreach (ImportedMesh mesh in imported.SubObjects.Select(subObject => subObject.RenderObject).OfType<ImportedMesh>())
        {
            foreach (ImportedMaterial material in mesh.Materials)
            {
                if (material.PbrMetallicRoughness?.BaseColorTexture is null)
                {
                    reporter.Error($"{topic.Title} {topic.Slug}: a mesh has no bound diffuse texture.");
                    failures++;
                }
            }
        }

        foreach (ImportedTextureBinding binding in Shogun2ProofScenario.EnumerateBindings(imported))
        {
            reporter.Info($"{topic.Title} bound {binding.Role}: {binding.ImageSource.VirtualPath}");
            if (Shogun2ProofScenario.IsMissing(binding, importContext))
            {
                reporter.Error($"{topic.Title} missing texture: {binding.ImageSource.VirtualPath}");
                failures++;
            }
        }

        foreach (ExternalImportDiagnostic entry in diagnostics.Entries)
        {
            reporter.Info($"{topic.Title} material diagnostic: {entry.Status} {entry.Reason} {entry.Slot}");
        }

        return failures;
    }

    private static bool CaptureView(
        Game game,
        Model model,
        AxisAlignedBoundingBox bounds,
        AssetLoadContext context,
        WarscapeProofTopic topic,
        ProofView view,
        float scale,
        string stamp,
        ITestHarnessReporter reporter)
    {
        string path = Path.Combine(OutputDirectory, $"{Prefix}-{stamp}-{topic.Title}-{topic.Slug}-{view.Name}.png");
        if (File.Exists(path))
        {
            reporter.Error($"Refusing to overwrite existing capture '{path}'.");
            return false;
        }

        AxisAlignedBoundingBox scaled = AxisAlignedBoundingBox.Transform(bounds, Matrix4x4.CreateScale(scale));
        float diagonal = Vector3.Distance(scaled.Min, scaled.Max);
        float distance = diagonal * FramingDistanceFactor;
        float nearPlane = MathF.Max(MinimumNearPlane, (distance - diagonal / 2f) * NearPlaneFraction);
        var camera = new StandaloneCaptureCamera(view.OrbitDegrees * MathF.PI / 180f, view.ElevationRadians, distance, CloseFov);
        var options = new StandaloneCaptureOptions(
            Camera: camera,
            Lighting: ThreeKingdomsStaticProofScenario.CreateProofLighting(camera.OrbitRadians),
            Background: ThreeKingdomsStaticProofScenario.Background,
            NearPlaneDistance: nearPlane);
        Matrix4x4 world = Matrix4x4.CreateScale(scale);
        var size = new Size(CaptureSide, CaptureSide);

        string warmUp = Path.Combine(Path.GetTempPath(), $"{Prefix}-{stamp}-{topic.Title}-{topic.Slug}-{view.Name}-warmup.png");
        StandaloneModelCapture.Capture(game, model, context, warmUp, size, worldMatrix: world, options: options);
        StandaloneModelCapture.Capture(game, model, context, path, size, worldMatrix: world, options: options);

        if (!File.Exists(path) || new FileInfo(path).Length == 0)
        {
            reporter.Error($"Capture was not written: {path}");
            return false;
        }

        reporter.Info($"Captured {path}");
        return true;
    }
}

/// <summary>One title and the one model it proves, with the views to capture.</summary>
internal sealed record WarscapeProofTopic(
    string Title,
    string EnvironmentVariable,
    string Slug,
    string ModelPath,
    IReadOnlyList<ProofView> Views);

/// <summary>A fixed camera: orbit in degrees around the vertical axis, elevation in radians.</summary>
internal sealed record ProofView(string Name, float OrbitDegrees, float ElevationRadians);

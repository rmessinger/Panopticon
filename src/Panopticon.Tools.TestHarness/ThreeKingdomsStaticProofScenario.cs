using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.ThreeKingdoms;
using Panopticon.Content.Importing.W3d;
using Panopticon.Content.Loaders;
using Panopticon.Data;
using Panopticon.Data.Map;
using Panopticon.Graphics;
using Panopticon.Graphics.Shaders;
using Panopticon.IO;
using Panopticon.Mathematics;
using Panopticon.Settings;
using Veldrid;

namespace Panopticon.Tools.TestHarness;

public static class ThreeKingdomsStaticProofScenario
{
    private const string OutputDirectoryName = "tw3k-static-proof";
    private const string RangerModelName = "AIRNGR_SKN";
    private const float RangerVisibleHeightUnits = 14.61f;
    private const float ReferenceHumanHeightMeters = 1.8f;
    private const float LevelFov = 0.15f;
    private const float CloseFov = 0.45f;
    internal static readonly ColorRgbaF Background = new(0.2f, 0.4f, 0.9f, 1f);

    public static int Run(GameInstallation installation, TestHarnessConfig config, ITestHarnessReporter reporter)
    {
        string? root = Environment.GetEnvironmentVariable("THREE_KINGDOMS_PATH");
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(Path.Combine(root, "data")))
        {
            reporter.Error("THREE_KINGDOMS_PATH is missing or has no data directory.");
            return 1;
        }

        string output = Path.Combine("artifacts", "proofs", OutputDirectoryName);
        Directory.CreateDirectory(output);
        string stamp = DateTime.Now.ToString("yyyyMMdd'T'HHmmss", CultureInfo.InvariantCulture);
        using var game = new Game(installation, config.Renderer, new Configuration { NoAudio = true }, null);
        using var packs = new PackFileSystem(Path.Combine(root, "data"));
        AssetLoadContext current = game.AssetStore.LoadContext;
        var context = new AssetLoadContext(
            new CompositeFileSystem(current.FileSystem, packs), current.Language, current.GraphicsDevice,
            current.StandardGraphicsResources, current.ShaderResources, current.ShaderSetStore, current.AssetStore);
        var importContext = new AssetImportContext(packs, language: null);
        Model? ranger = game.AssetStore.Models.GetByName(RangerModelName);
        if (ranger is null)
        {
            reporter.Error($"Generals Ranger model '{RangerModelName}' not found.");
            return 3;
        }

        float scale = W3dLengths.ToMeters(RangerVisibleHeightUnits) / ReferenceHumanHeightMeters;
        reporter.Info($"Ranger visible height {RangerVisibleHeightUnits:0.00} legacy units = {W3dLengths.ToMeters(RangerVisibleHeightUnits):0.000} m; reference human {ReferenceHumanHeightMeters:0.0} m; scale {scale:0.000}.");
        var models = new Dictionary<string, Model>(StringComparer.Ordinal);
        int failures = 0;
        foreach (var (key, label) in new[]
        {
            (@"variantmeshes/_variantmodels/character/human/male/chinese/components/helmets/hat_felt/hat_felt_02.wsmodel", "helmet"),
            (@"variantmeshes/_variantmodels/mount/horse/horse_body_bay_dark_socks_01.wsmodel", "horse")
        })
        {
            var diagnostics = new ExternalImportDiagnostics();
            var importer = new ThreeKingdomsModelImporter(diagnostics);
            ImportedModel? imported = importer.ImportModel(key, importContext);
            if (imported is null)
            {
                reporter.Error($"Import returned no model: {key}");
                failures++;
                continue;
            }

            var meshes = imported.SubObjects.Select(x => x.RenderObject).OfType<ImportedMesh>().ToArray();
            reporter.Info($"{label}: {meshes.Length} subobjects, {meshes.Sum(m => m.Vertices.Count)} vertices, {meshes.Sum(m => m.Indices.Count / 3)} triangles.");
            var missing = Shogun2ProofScenario.EnumerateBindings(imported)
                .Where(binding => Shogun2ProofScenario.IsMissing(binding, importContext)).ToArray();
            foreach (var binding in Shogun2ProofScenario.EnumerateBindings(imported))
            {
                reporter.Info($"{label} bound {binding.Role}: {binding.ImageSource.VirtualPath}");
            }

            foreach (var binding in missing)
            {
                reporter.Error($"{label} missing texture: {binding.ImageSource.VirtualPath}");
                failures++;
            }

            foreach (var diagnostic in diagnostics.Entries)
            {
                reporter.Info($"{label} material diagnostic: {diagnostic.Status} {diagnostic.Reason} {diagnostic.Path}");
                if (diagnostic.Reason.Contains("missing", StringComparison.OrdinalIgnoreCase) && missing.Length == 0)
                {
                    failures++;
                }
            }

            try
            {
                Model model = ImportedModelMaterializer.MaterializeModel(imported, context);
                models[label] = model;
                AxisAlignedBoundingBox bounds = StandaloneModelCapture.ComputeGeometryBounds(game, model, out _);
                reporter.Info($"{label} bounds engine {bounds.Min}..{bounds.Max}; metres {bounds.Min / scale}..{bounds.Max / scale}.");
            }
            catch (Exception exception)
            {
                reporter.Error($"Materialization failed for {label}: {exception.Message}");
                failures++;
            }
        }

        foreach (var (name, model, yaw, grounded) in new[]
        {
            ("helmet-vs-ranger-front", models.GetValueOrDefault("helmet"), 90f, false),
            ("horse-vs-ranger-side", models.GetValueOrDefault("horse"), 0f, true),
            ("horse-vs-ranger-front", models.GetValueOrDefault("horse"), 90f, true)
        })
        {
            if (model is null) { failures++; continue; }
            if (!CapturePair(name, model, ranger, yaw, scale, grounded, game, context, output, stamp, reporter)) failures++;
        }

        foreach (var (modelKey, views) in new[]
        {
            ("helmet", new[] { ("front", 0f, 0f), ("side", 90f, 0f), ("rear34", 145f, 0.25f), ("top34", 45f, 0.9f) }),
            ("horse", new[] { ("left", 90f, 0f), ("right", -90f, 0f), ("front34", 45f, 0.25f), ("rear34", 145f, 0.25f) })
        })
        {
            if (!models.TryGetValue(modelKey, out Model? model)) continue;
            foreach (var (view, orbit, elevation) in views)
            {
                if (!CaptureClose(modelKey, view, model, game, context, output, stamp, orbit, elevation, reporter)) failures++;
            }
        }

        int animatedExit = ThreeKingdomsAnimatedProof.Run(installation, config, Path.Combine(root, "data"), scale, stamp, reporter);
        WriteGuide(output, stamp);
        if (animatedExit != ThreeKingdomsAnimatedProof.ExitOk)
        {
            return animatedExit;
        }

        return failures == 0 ? 0 : 5;
    }

    private static bool CapturePair(string name, Model model, Model ranger, float yawDegrees, float scale, bool grounded,
        Game game, AssetLoadContext context, string output, string stamp, ITestHarnessReporter reporter)
    {
        AxisAlignedBoundingBox assetBounds = StandaloneModelCapture.ComputeGeometryBounds(game, model, out _);
        AxisAlignedBoundingBox rangerBounds = StandaloneModelCapture.ComputeGeometryBounds(game, ranger, out _);
        Matrix4x4 yaw = Matrix4x4.CreateRotationZ(yawDegrees * MathF.PI / 180f);
        AxisAlignedBoundingBox rotated = AxisAlignedBoundingBox.Transform(assetBounds, yaw);
        float rangerHeight = rangerBounds.Max.Z - rangerBounds.Min.Z;
        float assetWidth = (rotated.Max.X - rotated.Min.X) * scale;
        float rangerRotated = AxisAlignedBoundingBox.Transform(rangerBounds, yaw).Max.X
            - AxisAlignedBoundingBox.Transform(rangerBounds, yaw).Min.X;
        float gap = rangerHeight * 0.25f;
        float totalWidth = assetWidth + rangerRotated + gap;
        Matrix4x4 assetWorld;
        if (grounded)
        {
            assetWorld = yaw * StandaloneModelCapture.GroundTransform(rotated, scale, -totalWidth / 2f + assetWidth / 2f);
        }
        else
        {
            assetWorld = yaw * Matrix4x4.CreateScale(scale) * Matrix4x4.CreateTranslation(
                -totalWidth / 2f + assetWidth / 2f - rotated.GetCenter().X * scale,
                -rotated.GetCenter().Y * scale,
                0f);
        }

        AxisAlignedBoundingBox rotatedRanger = AxisAlignedBoundingBox.Transform(rangerBounds, yaw);
        Matrix4x4 rangerWorld = yaw * StandaloneModelCapture.GroundTransform(
            rotatedRanger, 1f, totalWidth / 2f - rangerRotated / 2f);
        AxisAlignedBoundingBox fit = AxisAlignedBoundingBox.CreateMerged(
            AxisAlignedBoundingBox.Transform(assetBounds, assetWorld), AxisAlignedBoundingBox.Transform(rangerBounds, rangerWorld));
        int width = 1600, height = 900;
        float aspect = width / (float)height;
        float tangent = MathF.Tan(LevelFov / 2f);
        float distance = 1.15f * MathF.Max((fit.Max.X - fit.Min.X) / 2f / tangent, (fit.Max.Z - fit.Min.Z) / 2f * aspect / tangent);
        string path = Path.Combine(output, $"tw3k-c9b-{stamp}-{name}.png");
        if (File.Exists(path)) return false;
        var camera = new StandaloneCaptureCamera(MathF.PI / 2f, 0f, distance, LevelFov);
        var options = new StandaloneCaptureOptions(camera, CreateProofLighting(camera.OrbitRadians), Background, fit, GroundComparison: true);
        StandaloneModelCapture.Capture(game, [(model, assetWorld, null), (ranger, rangerWorld, null)], context,
            Path.Combine(Path.GetTempPath(), name + "-warm.png"), new Size(width, height), options);
        StandaloneModelCapture.Capture(game, [(model, assetWorld, null), (ranger, rangerWorld, null)], context, path, new Size(width, height), options);
        reporter.Info($"Captured {path}; asset top Z {AxisAlignedBoundingBox.Transform(assetBounds, assetWorld).Max.Z:0.###}, Ranger top Z {AxisAlignedBoundingBox.Transform(rangerBounds, rangerWorld).Max.Z:0.###}.");
        return File.Exists(path) && new FileInfo(path).Length > 0;
    }

    private static bool CaptureClose(string modelKey, string view, Model model, Game game, AssetLoadContext context,
        string output, string stamp, float orbit, float elevation, ITestHarnessReporter reporter)
    {
        AxisAlignedBoundingBox bounds = StandaloneModelCapture.ComputeGeometryBounds(game, model, out _);
        string name = $"{modelKey}-closeup-{view}";
        string path = Path.Combine(output, $"tw3k-c9b-{stamp}-{name}.png");
        if (File.Exists(path)) return false;
        float distance = Vector3.Distance(bounds.Min, bounds.Max) * 2.2f;
        var camera = new StandaloneCaptureCamera(orbit * MathF.PI / 180f, elevation, distance, CloseFov);
        var options = new StandaloneCaptureOptions(camera, CreateProofLighting(camera.OrbitRadians), Background);
        var size = new Size(1024, 1024);
        StandaloneModelCapture.Capture(game, model, context, Path.Combine(Path.GetTempPath(), name + "-warm.png"), size, options: options);
        StandaloneModelCapture.Capture(game, model, context, path, size, options: options);
        reporter.Info($"Captured {path}");
        return File.Exists(path) && new FileInfo(path).Length > 0;
    }

    private static void WriteGuide(string output, string stamp)
    {
        string[] names = { "helmet-vs-ranger-front", "horse-vs-ranger-side", "horse-vs-ranger-front", "helmet-closeup-front", "helmet-closeup-side", "helmet-closeup-rear34", "helmet-closeup-top34", "horse-closeup-left", "horse-closeup-right", "horse-closeup-front34", "horse-closeup-rear34" };
        File.WriteAllLines(Path.Combine(output, "validation_guide.md"),
            new[] { "# THREE KINGDOMS static proof", "", "Scale assumption: Generals Ranger visible height is 14.61 legacy units, converted to metres and calibrated to a 1.8 m human. THREE KINGDOMS source units are metres and are multiplied by that ratio.", "Proof lighting: ambient intensity 0.9; directional key colour (1.5, 1.5, 1.5), aimed from the view side at 30 degrees below horizontal and offset 30 degrees in azimuth.", "" }
                .Concat(names.Select(name => $"- `tw3k-c9b-{stamp}-{name}.png`: {CaptureCheck(name)}")));
    }

    private static string CaptureCheck(string name)
    {
        if (name.Contains("vs-ranger", StringComparison.Ordinal))
        {
            return "check scale, front/side orientation, common ground line, uncropped framing, and no overlap between the two subjects.";
        }

        return name switch
        {
            "helmet-closeup-front" => "check felt texture, brow band, straps, front orientation, and uncropped edges.",
            "helmet-closeup-side" => "check felt texture, brim profile, strap construction, and uncropped edges.",
            "helmet-closeup-rear34" => "check rear shell seams, straps, texture, and uncropped edges.",
            "helmet-closeup-top34" => "check shell texture, seams, opening, and uncropped edges.",
            "horse-closeup-left" => "check left-side coat texture, legs, and uncropped silhouette.",
            "horse-closeup-right" => "check right-side coat texture, legs, and uncropped silhouette.",
            "horse-closeup-front34" => "check face, chest, coat texture, and uncropped silhouette.",
            "horse-closeup-rear34" => "check hindquarters, legs, coat texture, and uncropped silhouette.",
            _ => "check texture coverage, orientation, and uncropped framing."
        };
    }

    internal static WorldLighting CreateProofLighting(float orbitRadians)
    {
        float azimuth = orbitRadians + MathF.PI + MathF.PI / 6f;
        Vector3 direction = Vector3.Normalize(new Vector3(
            MathF.Cos(azimuth) * MathF.Cos(MathF.PI / 6f),
            MathF.Sin(azimuth) * MathF.Cos(MathF.PI / 6f),
            -MathF.Sin(MathF.PI / 6f)));
        var light = new GlobalShaderResources.Light
        {
            Ambient = new Vector3(0.9f),
            Direction = direction,
            Color = new Vector3(1.5f)
        };
        var lights = new GlobalShaderResources.LightingConfiguration { Light0 = light };
        var settings = new LightSettings(lights, lights);
        return new WorldLighting(new Dictionary<TimeOfDay, LightSettings> { [TimeOfDay.Morning] = settings }, TimeOfDay.Morning);
    }
}

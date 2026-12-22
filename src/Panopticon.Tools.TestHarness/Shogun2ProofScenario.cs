using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using Panopticon.Content;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.Shogun2;
using Panopticon.Content.Importing.W3d;
using Panopticon.Content.Loaders;
using Panopticon.Data;
using Panopticon.Graphics;
using Panopticon.IO;
using Panopticon.Mathematics;
using Panopticon.Settings;
using Veldrid;

namespace Panopticon.Tools.TestHarness;

/// <summary>
/// Headless WI-C12b-05 proof: mounts the operator-supplied SHOGUN 2 Complete Edition packs through
/// PackFileSystem, imports a castle gate piece, the Armstrong gun, an ashigaru head, and a horse body
/// through Rmv2ModelImporter, materializes them with their textures, and captures each beside a native
/// Generals Ranger (AIRNGR_SKN). No SHOGUN 2 asset is copied or committed.
/// </summary>
public static class Shogun2ProofScenario
{
    private const int CaptureSize = 512;

    private const string OutputDirectoryName = "shogun2-static-proof";

    private const string RangerModelName = "AIRNGR_SKN";

    internal const int ExitSetupError = 1;

    private const int ExitRangerMissing = 3;

    internal const int ExitCheckFailed = 5;

    // A Generals infantry model is assumed to depict a 1.8 m human.
    private const float ReferenceHumanHeightMeters = 1.8f;

    // The mesh header span is the visible body height in Generals legacy units (pixel-verified; the
    // AoE3 proof calibrates on it too). The engine imports Generals lengths as metres (W3dLengths, 1 legacy
    // unit = 1 foot), so the Ranger is 4.45 engine metres tall, not 14.61. Dividing the legacy value by
    // 1.8 directly overshoots by 3.28 times. The enclosing bounds are not used: they merge authored culling
    // bounds and came out at 5.67 m.
    private const float RangerVisibleHeightUnits = 14.61f;

    // A null texture stem imports a whole RMV2 or VMPF model; a stem imports a VMPF part with that texture set.
    private static readonly (string FileName, string Key, string? TextureStem, string Check)[] AssetPlan =
    [
        (
            "castle-gate-piece-beside-ranger.png",
            @"rigidmodels\buildings\castle_01_gate\castle_01_gate_piece09_destruct01_gate_closed.rigid_model_v2",
            null,
            "the castle gate piece stands beside the Ranger at human scale with its stone and wood materials textured"),
        (
            "armstrong-gun-beside-ranger.png",
            @"rigidmodels\artillery\armstrong_gun\armstrong_gun.rigid_model_v2",
            null,
            "the Armstrong gun stands beside the Ranger at human scale with its barrel, carriage, and wheels textured"),
        (
            "ashigaru-head-beside-ranger.png",
            @"variantmodels\unitparts\japan\heads\ashigaru\mesh.variant_part_mesh",
            null,
            "the ashigaru head sits at human head height beside the Ranger with its face and helmet textured"),
        (
            "horse-body-beside-ranger.png",
            @"variantmodels\unitparts\horse\_horseparts\body\horsebody\mesh.variant_part_mesh",
            "variantmodels/unitparts/horse/_horseparts/chestnut/texture",
            "the horse body is larger than the Ranger, with the chestnut texture set applied"),
    ];

    public static int Run(GameInstallation installation, TestHarnessConfig config, ITestHarnessReporter reporter)
    {
        var shogunRoot = Environment.GetEnvironmentVariable("SHOGUN2_PATH");
        if (string.IsNullOrEmpty(shogunRoot))
        {
            reporter.Error("Missing SHOGUN2_PATH pointing at a SHOGUN 2 Complete Edition install (source models).");
            return ExitSetupError;
        }

        var dataDirectory = Path.Combine(shogunRoot, "data");
        if (!Directory.Exists(dataDirectory))
        {
            reporter.Error($"Missing SHOGUN 2 data directory at '{dataDirectory}'.");
            return ExitSetupError;
        }

        var outputDirectory = Path.Combine("artifacts", "proofs", OutputDirectoryName);
        Directory.CreateDirectory(outputDirectory);

        using var game = new Game(
            installation,
            config.Renderer,
            new Configuration { NoAudio = true },
            null);

        using var packFileSystem = new PackFileSystem(dataDirectory);
        var importContext = new AssetImportContext(packFileSystem, language: null);
        var importer = new Rmv2ModelImporter();

        var gameLoadContext = game.AssetStore.LoadContext;
        var loadContext = new AssetLoadContext(
            new CompositeFileSystem(gameLoadContext.FileSystem, packFileSystem),
            gameLoadContext.Language,
            gameLoadContext.GraphicsDevice,
            gameLoadContext.StandardGraphicsResources,
            gameLoadContext.ShaderResources,
            gameLoadContext.ShaderSetStore,
            gameLoadContext.AssetStore);

        var ranger = game.AssetStore.Models.GetByName(RangerModelName);
        if (ranger is null)
        {
            reporter.Error($"Generals Ranger model '{RangerModelName}' not found in the asset store.");
            return ExitRangerMissing;
        }

        var rangerHeightMeters = W3dLengths.ToMeters(RangerVisibleHeightUnits);
        var unitsPerMeter = rangerHeightMeters / ReferenceHumanHeightMeters;
        reporter.Info(
            $"Ranger engine height {rangerHeightMeters.ToString("0.00##", CultureInfo.InvariantCulture)} m " +
            $"({RangerVisibleHeightUnits.ToString("0.0#", CultureInfo.InvariantCulture)} legacy units); " +
            $"{unitsPerMeter.ToString("0.00##", CultureInfo.InvariantCulture)} engine metres per metre " +
            $"(assumes a {ReferenceHumanHeightMeters.ToString("0.0", CultureInfo.InvariantCulture)} m human).");

        var captures = new List<(string FileName, string Check)>();
        var missingTextures = 0;
        var absentCaptures = 0;
        foreach (var (fileName, key, textureStem, check) in AssetPlan)
        {
            var result = CaptureAsset(
                game,
                ranger,
                unitsPerMeter,
                loadContext,
                importContext,
                importer,
                reporter,
                outputDirectory,
                fileName,
                key,
                textureStem);
            missingTextures += result.MissingTextures;
            if (result.Captured)
            {
                captures.Add((fileName, check));
            }
            else
            {
                absentCaptures++;
            }
        }

        var animated = Shogun2AnimatedProofStage.Run(game, ranger, unitsPerMeter, loadContext, importContext, reporter);

        WriteValidationGuide(outputDirectory, captures, animated.Captures, rangerHeightMeters, unitsPerMeter);
        reporter.Info($"Validation guide: {Path.GetFullPath(Path.Combine(outputDirectory, "validation_guide.md"))}");
        reporter.Info($"Missing textures: {missingTextures}; absent captures: {absentCaptures}.");

        if (animated.ExitCode == ExitSetupError)
        {
            return ExitSetupError;
        }

        return missingTextures > 0 || absentCaptures > 0 || animated.ExitCode != 0 ? ExitCheckFailed : 0;
    }

    private static (bool Captured, int MissingTextures) CaptureAsset(
        Game game,
        Model ranger,
        float unitsPerMeter,
        AssetLoadContext loadContext,
        AssetImportContext importContext,
        Rmv2ModelImporter importer,
        ITestHarnessReporter reporter,
        string outputDirectory,
        string fileName,
        string key,
        string? textureStem)
    {
        ImportedModel? imported;
        var importStart = Stopwatch.GetTimestamp();
        try
        {
            imported = textureStem is null
                ? importer.ImportModel(key, importContext)
                : importer.ImportPart(key, textureStem, importContext);
        }
        catch (Exception exception) when (exception is InvalidOperationException or NotSupportedException or ArgumentException or IOException)
        {
            reporter.Error($"Import of '{key}' failed for '{fileName}': {exception.Message}");
            return (false, 0);
        }

        var importMs = Stopwatch.GetElapsedTime(importStart).TotalMilliseconds;
        if (imported is null)
        {
            reporter.Error($"SHOGUN 2 import returned null for '{key}' ('{fileName}').");
            return (false, 0);
        }

        var meshes = imported.SubObjects.Select(subObject => subObject.RenderObject).OfType<ImportedMesh>().ToList();
        var vertexCount = meshes.Sum(mesh => mesh.Vertices.Count);
        var triangleCount = meshes.Sum(mesh => mesh.Indices.Count / 3);
        reporter.Info(
            $"Asset '{fileName}' ({key}): import {Ms(importMs)} ms; {meshes.Count} meshes, " +
            $"{vertexCount} vertices, {triangleCount} triangles.");

        foreach (var warning in importer.Diagnostics.Warnings)
        {
            reporter.Info($"Import warning for '{key}': {warning}");
        }

        var bindings = EnumerateBindings(imported).ToList();
        var roles = string.Join(
            ", ",
            bindings
                .GroupBy(binding => $"{binding.Role}/{binding.ChannelRemap}", StringComparer.Ordinal)
                .OrderBy(group => group.Key, StringComparer.Ordinal)
                .Select(group => $"{group.Key} x{group.Count()}"));
        var missing = bindings.Where(binding => IsMissing(binding, importContext)).ToList();
        foreach (var binding in missing)
        {
            reporter.Error($"Missing texture for '{fileName}': {binding.ImageSource.VirtualPath}");
        }

        foreach (var binding in bindings)
        {
            reporter.Info($"Bound {binding.Role}/{binding.ChannelRemap}: {DescribeSource(binding.ImageSource)}");
        }

        var materializeStart = Stopwatch.GetTimestamp();
        Model model;
        try
        {
            model = ImportedModelMaterializer.MaterializeModel(imported, loadContext);
        }
        catch (Exception exception)
        {
            reporter.Error($"Materialization of '{fileName}' failed: {exception.GetType().Name}: {exception.Message}");
            return (false, missing.Count);
        }

        var materializeMs = Stopwatch.GetElapsedTime(materializeStart).TotalMilliseconds;
        reporter.Info(
            $"Materialized '{fileName}' in {Ms(materializeMs)} ms; bound roles: {(roles.Length == 0 ? "none" : roles)}; " +
            $"missing textures: {missing.Count}.");

        var options = new StandaloneCaptureOptions(
            Background: new Mathematics.ColorRgbaF(0.2f, 0.4f, 0.9f, 1f));
        var outputPath = Path.Combine(outputDirectory, fileName);

        // First execution of a material pipeline variant after device creation is unstable
        // (see Aoe3GrannyProofScenario); warm the pair once before the real capture.
        StandaloneModelCapture.CaptureGroundedPair(
            game,
            model,
            unitsPerMeter,
            ranger,
            loadContext,
            Path.Combine(Path.GetTempPath(), $"shogun2-proof-warmup-{fileName}"),
            new Size(CaptureSize, CaptureSize),
            options);

        StandaloneModelCapture.CaptureGroundedPair(
            game,
            model,
            unitsPerMeter,
            ranger,
            loadContext,
            outputPath,
            new Size(CaptureSize, CaptureSize),
            options);

        var captured = File.Exists(outputPath) && new FileInfo(outputPath).Length > 0;
        reporter.Info(captured ? $"Captured {fileName}" : $"Capture '{fileName}' was not written.");
        return (captured, missing.Count);
    }

    internal static IEnumerable<ImportedTextureBinding> EnumerateBindings(ImportedModel model)
    {
        foreach (var subObject in model.SubObjects)
        {
            if (subObject.RenderObject is not ImportedMesh mesh)
            {
                continue;
            }

            foreach (var material in mesh.Materials)
            {
                if (material.PbrMetallicRoughness is not { } payload)
                {
                    continue;
                }

                var candidates = new[]
                {
                    payload.BaseColorTexture,
                    payload.MetallicRoughnessTexture,
                    payload.NormalTexture,
                    payload.OcclusionTexture,
                    payload.EmissiveTexture,
                };
                foreach (var binding in candidates)
                {
                    if (binding is not null)
                    {
                        yield return binding;
                    }
                }
            }
        }
    }

    internal static bool IsMissing(ImportedTextureBinding binding, AssetImportContext importContext)
    {
        return binding.ImageSource.Kind == ImportedImageSourceKind.VirtualPath
            && importContext.FileSystem.GetFile(binding.ImageSource.VirtualPath) is null;
    }

    private static string DescribeSource(ImportedImageSource source)
    {
        return source.Kind == ImportedImageSourceKind.VirtualPath
            ? source.VirtualPath
            : $"embedded {source.DiagnosticName}";
    }

    private static string Ms(double milliseconds)
    {
        return milliseconds.ToString("F1", CultureInfo.InvariantCulture);
    }

    private static void WriteValidationGuide(
        string outputDirectory,
        List<(string FileName, string Check)> captures,
        IReadOnlyList<(string FileName, string Check)> animatedCaptures,
        float rangerHeightMeters,
        float unitsPerMeter)
    {
        using var writer = new StreamWriter(Path.Combine(outputDirectory, "validation_guide.md"));
        writer.WriteLine("# SHOGUN 2 static proof - validation guide");
        writer.WriteLine();
        writer.WriteLine("Every capture comes from PackFileSystem(SHOGUN2_PATH/data) ->");
        writer.WriteLine("Rmv2ModelImporter (ImportModel for RMV2 and VMPF models, ImportPart with an explicit");
        writer.WriteLine("texture stem for the horse body) -> ImportedModelMaterializer -> runtime Model, rendered");
        writer.WriteLine("beside a native Generals Ranger (AIRNGR_SKN) through CaptureGroundedPair.");
        writer.WriteLine(
            $"Scale calibration: the Ranger's visible height {rangerHeightMeters.ToString("0.00##", CultureInfo.InvariantCulture)} m " +
            "(its 14.61 legacy-unit mesh span through W3dLengths) divided by an assumed " +
            $"{ReferenceHumanHeightMeters.ToString("0.0", CultureInfo.InvariantCulture)} m human gives " +
            $"{unitsPerMeter.ToString("0.00##", CultureInfo.InvariantCulture)} engine metres per metre.");
        writer.WriteLine("Missing textures must be 0 for every asset. No SHOGUN 2 asset is copied or committed.");
        writer.WriteLine();
        foreach (var (fileName, check) in captures)
        {
            writer.WriteLine($"- `{fileName}`: {check}");
        }

        writer.WriteLine();
        writer.WriteLine("## Animated squad and horse");
        writer.WriteLine();
        writer.WriteLine(
            $"Squad: {Shogun2AnimatedProofStage.SquadSize} Inf_Spear_Yari_Ashigaru soldiers composed from the " +
            $"unit's soldier variant with seed {Shogun2AnimatedProofStage.Seed}; each plays the CHARGE clip that its " +
            "seeded pick selects from the animation table. Horse: Cav_Spear_Yari_Cavalry plays STAND_IDLE_1 through " +
            "its mount table. Clips reach the proof only through the table, fragment, slot, and pick; the log lists each " +
            "soldier's resolution. Frames are in `shogun2-animated-proof/frames/`.");
        writer.WriteLine("Missing animation targets and missing textures must be 0; the squad needs at least two compositions.");
        writer.WriteLine();
        foreach (var (fileName, check) in animatedCaptures)
        {
            writer.WriteLine($"- `{fileName}`: {check}");
        }
    }
}

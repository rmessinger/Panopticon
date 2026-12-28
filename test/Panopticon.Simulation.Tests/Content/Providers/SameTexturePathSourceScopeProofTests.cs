using System;
using System.IO;
using System.Linq;
using System.Numerics;
using Panopticon.Content;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.Gltf;
using Panopticon.Content.Importing.Units;
using Panopticon.Content.Importing.Units.Materialization;
using Panopticon.Data;
using Panopticon.Graphics;
using Panopticon.IO;
using Panopticon.Logic.Object;
using Panopticon.Mathematics;
using Panopticon.Mods.BuiltIn;
using Panopticon.Tools.TestHarness;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Xunit;
using Xunit.Abstractions;
using Size = Panopticon.Mathematics.Size;

namespace Panopticon.Tests.Content.Providers;

/// <summary>
/// A6 group 3 proof (OP #1297): two sources that name the same relative external texture path
/// (the committed pbr-materials fixture) with different PNG content each render their own colour,
/// and each source's render is pixel-identical whether it published first or second. On the
/// engine-only panopticon host, with no installation at all.
/// </summary>
[Collection("SerialGameTests")]
public sealed class SameTexturePathSourceScopeProofTests(ITestOutputHelper output)
{
    private const string ModelKey = "pbr-materials.gltf";
    private const string UnitName = "Soldier";

    /// <summary>The state clips name a valid animation key; only the MODEL and its texture are under test.</summary>
    private const string ClipKey = "animated-skin.glb#animation=0";

    private const int CaptureSize = 256;

    private static readonly ContentSource SourceA = new("texa", caseSensitiveNames: true);
    private static readonly ContentSource SourceB = new("texb", caseSensitiveNames: true);

    private static string FixtureRoot => Path.Combine(AppContext.BaseDirectory, "Content", "Importing", "Gltf", "Fixtures");

    /// <summary>The fixture files a source directory must hold, at the same relative paths.</summary>
    private static readonly string[] FixtureFiles =
        [ModelKey, "pbr-materials.bin", "pbr-materials_0.png", "pbr-materials_1.jpg", "animated-skin.glb"];

    private static string NewSandboxRoot(string name)
    {
        var root = Path.Combine(Path.GetTempPath(), "opencode", name, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }

    /// <summary>Directory under the env var PANOPTICON_PROOF_DIR when set, else a temp directory.</summary>
    private static string ProofDirectory()
    {
        var root = Environment.GetEnvironmentVariable("PANOPTICON_PROOF_DIR");
        if (string.IsNullOrWhiteSpace(root))
        {
            root = Path.Combine(Path.GetTempPath(), "opencode", "proofs");
        }

        var directory = Path.Combine(root, "texture-source-scope", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }

    private static Game CreateEngineGame(string userRoot)
    {
        var installation = new GameInstallation(
            PanopticonEngineDefinition.Instance,
            () => PanopticonEngineContent.CreateFileSystem());

        return new Game(
            installation,
            null,
            new Configuration { NoAudio = true, UserDataRootPath = userRoot },
            null);
    }

    private static Matrix4x4 CaptureTransform()
    {
        return Matrix4x4.CreateRotationZ(GltfRuntimeProofScenario.CaptureYawRadians)
            * Matrix4x4.CreateScale(GltfRuntimeProofScenario.CaptureMagnification);
    }

    private static void CopyFixture(string sourceDirectory)
    {
        foreach (var file in FixtureFiles)
        {
            File.Copy(Path.Combine(FixtureRoot, file), Path.Combine(sourceDirectory, file));
        }
    }

    /// <summary>Swaps the red and blue channels of the source texture copy, keeping the path identical.</summary>
    private static void SwapRedBlueChannels(string path)
    {
        using var image = Image.Load<Rgba32>(path);
        for (var y = 0; y < image.Height; y++)
        {
            for (var x = 0; x < image.Width; x++)
            {
                var pixel = image[x, y];
                image[x, y] = new Rgba32(pixel.B, pixel.G, pixel.R, pixel.A);
            }
        }

        image.Save(path);
    }

    private static PublishedUnitContent Publish(Game game, ContentSource source, string sourceDirectory)
    {
        var store = game.AssetStore;
        var publisher = new UnitContentPublisher(store);
        var provenance = new Provenance(source.Id, "fixture.ini", 1);
        var visualId = new ContentId(source, ContentKind.VisualState, $"{UnitName}Art");
        var unitId = new ContentId(source, ContentKind.Unit, UnitName);
        var clips = VisualStateRecord.RequiredStates.ToDictionary(
            state => state,
            _ => Authored.Of(ClipKey));
        var visual = new VisualStateRecord(visualId, provenance)
        {
            ModelKey = Authored.Of(ModelKey),
            StateAnimations = clips,
        };
        var unit = new UnitRecord(unitId, provenance)
        {
            MaxHealth = Authored.Of(new Quantity(100, QuantityUnit.HitPoints)),
            Visual = Authored.Of(visualId),
        };
        var set = new UnitContentSet(source, [unit, visual], [unitId]);

        var installer = new ImportedVisualInstaller(
            new GltfModelImporter(GltfImportOptions.Default),
            new GltfAnimationImporter(GltfImportOptions.Default),
            new AssetImportContext(new DiskFileSystem(sourceDirectory), language: null),
            store.LoadContext);

        var resolution = UnitImportResolution.Resolve(set, UnitCapabilityRegistry.CreateDefault());
        Assert.True(resolution.Succeeded, string.Join("\n", resolution.Diagnostics.Where(d => d.IsError)));
        var content = UnitRuntimeMaterializer.Materialize(
            resolution,
            new UnitMaterializationContext(new UnitConversionPolicy(SageGame.CncGenerals), publisher.Lookup, visualStore: store));

        var result = publisher.Publish(content, installer);
        Assert.True(result.Succeeded, string.Join("\n", result.Diagnostics));
        return result.Published!;
    }

    private static string Render(Game game, ContentSource source, string directory, string fileName)
    {
        var model = game.AssetStore.Models.GetByName($"{source.Id}:{ModelKey}")
            ?? throw new InvalidOperationException($"Model '{source.Id}:{ModelKey}' did not resolve from the store.");
        var outputPath = Path.Combine(directory, fileName);
        StandaloneModelCapture.Capture(
            game,
            model,
            game.AssetStore.LoadContext,
            outputPath,
            new Size(CaptureSize, CaptureSize),
            null,
            CaptureTransform());
        return outputPath;
    }

    private static (double RedMean, double GreenMean, double BlueMean) MeanColourExcludingBackground(string path)
    {
        using var image = Image.Load<Rgba32>(path);
        var background = image[0, 0];
        double red = 0, green = 0, blue = 0;
        var count = 0;
        for (var y = 0; y < image.Height; y++)
        {
            for (var x = 0; x < image.Width; x++)
            {
                var pixel = image[x, y];
                if (Math.Abs(pixel.R - background.R) <= 3
                    && Math.Abs(pixel.G - background.G) <= 3
                    && Math.Abs(pixel.B - background.B) <= 3)
                {
                    continue;
                }

                red += pixel.R;
                green += pixel.G;
                blue += pixel.B;
                count++;
            }
        }

        Assert.True(count > 0, $"Capture '{path}' has no non-background pixels.");
        return (red / count, green / count, blue / count);
    }

    /// <summary>Count of pixels whose channels differ by more than the tolerance in either image.</summary>
    private static int DifferingPixels(string leftPath, string rightPath, byte tolerance = 8)
    {
        using var left = Image.Load<Rgba32>(leftPath);
        using var right = Image.Load<Rgba32>(rightPath);
        Assert.Equal(left.Width, right.Width);
        Assert.Equal(left.Height, right.Height);

        var differing = 0;
        for (var y = 0; y < left.Height; y++)
        {
            for (var x = 0; x < left.Width; x++)
            {
                var a = left[x, y];
                var b = right[x, y];
                if (Math.Abs(a.R - b.R) > tolerance
                    || Math.Abs(a.G - b.G) > tolerance
                    || Math.Abs(a.B - b.B) > tolerance)
                {
                    differing++;
                }
            }
        }

        return differing;
    }

    [GraphicsFact]
    public void SameRelativeTexturePath_RendersEachSourcesOwnPixels_RegardlessOfPublicationOrder()
    {
        var userRootA = NewSandboxRoot("texture-scope-user-a");
        var userRootB = NewSandboxRoot("texture-scope-user-b");
        var sourceDirectoryA = NewSandboxRoot("texture-scope-source-a");
        var sourceDirectoryB = NewSandboxRoot("texture-scope-source-b");
        var proofDirectory = ProofDirectory();
        try
        {
            CopyFixture(sourceDirectoryA);
            CopyFixture(sourceDirectoryB);
            SwapRedBlueChannels(Path.Combine(sourceDirectoryB, "pbr-materials_0.png"));

            string orderAFirstRed;
            string orderAFirstBlue;
            using (var game = CreateEngineGame(userRootA))
            {
                Publish(game, SourceA, sourceDirectoryA);
                Publish(game, SourceB, sourceDirectoryB);

                // Warm-up: the first textured pipeline execution after device creation is unstable.
                var warmUp = Render(game, SourceA, proofDirectory, "warmup.png");
                output.WriteLine($"warm-up (discarded): {warmUp}");

                orderAFirstRed = Render(game, SourceA, proofDirectory, "texa-published-first.png");
                orderAFirstBlue = Render(game, SourceB, proofDirectory, "texb-published-second.png");
                output.WriteLine($"source texa, published first: {orderAFirstRed}");
                output.WriteLine($"source texb, published second: {orderAFirstBlue}");
            }

            string orderBFirstRed;
            string orderBFirstBlue;
            using (var game = CreateEngineGame(userRootB))
            {
                Publish(game, SourceB, sourceDirectoryB);
                Publish(game, SourceA, sourceDirectoryA);

                var warmUp = Render(game, SourceB, proofDirectory, "warmup-reverse.png");
                output.WriteLine($"warm-up (discarded): {warmUp}");

                orderBFirstBlue = Render(game, SourceB, proofDirectory, "texb-published-first.png");
                orderBFirstRed = Render(game, SourceA, proofDirectory, "texa-published-second.png");
                output.WriteLine($"source texb, published first: {orderBFirstBlue}");
                output.WriteLine($"source texa, published second: {orderBFirstRed}");
            }

            // Each source renders its own colour: the channel swap moves the fixture's red to blue.
            var redMean = MeanColourExcludingBackground(orderAFirstRed);
            var blueMean = MeanColourExcludingBackground(orderAFirstBlue);
            Assert.True(
                redMean.RedMean > blueMean.RedMean + 20,
                $"Source texa should render redder than texb: {redMean} vs {blueMean}.");
            Assert.True(
                blueMean.BlueMean > redMean.BlueMean + 20,
                $"Source texb should render bluer than texa: {blueMean} vs {redMean}.");

            // Each source's render is pixel-identical across the two publication orders.
            Assert.Equal(0, DifferingPixels(orderAFirstRed, orderBFirstRed, tolerance: 0));
            Assert.Equal(0, DifferingPixels(orderAFirstBlue, orderBFirstBlue, tolerance: 0));
        }
        finally
        {
            Directory.Delete(userRootA, recursive: true);
            Directory.Delete(userRootB, recursive: true);
            Directory.Delete(sourceDirectoryA, recursive: true);
            Directory.Delete(sourceDirectoryB, recursive: true);
        }
    }
}

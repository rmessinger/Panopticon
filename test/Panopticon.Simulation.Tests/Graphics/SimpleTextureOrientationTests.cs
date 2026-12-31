using System;
using System.IO;
using System.Linq;
using System.Numerics;
using Panopticon.Content;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.Units.Packages;
using Panopticon.Content.Loaders;
using Panopticon.Data;
using Panopticon.Graphics;
using Panopticon.Mathematics;
using Panopticon.Mods.BuiltIn;
using Panopticon.Tools.TestHarness;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Xunit;
using Size = Panopticon.Mathematics.Size;

namespace Panopticon.Tests.Graphics;

/// <summary>
/// Renders one asymmetric texture on the same quad through FixedFunction, NormalMapped and Simple and
/// checks the rendered corners. Runs on the engine host, so it needs no game install.
/// </summary>
[Collection("SerialGameTests")]
public sealed class SimpleTextureOrientationTests
{
    private const string QuadrantTexture = "quadrants.tga";
    private const string FlatNormalTexture = "flatnormal.tga";
    private const string BandsTexture = "bands.tga";
    private const int ViewportSize = 256;

    // Camera at -Y looking toward +Y with +Z up: screen top-left is quad (x = 0, z = 1).
    private static readonly StandaloneCaptureOptions CaptureOptions = new(
        Camera: new StandaloneCaptureCamera(
            OrbitRadians: -MathF.PI / 2f,
            ElevationRadians: 0f,
            Distance: 4f,
            FieldOfViewRadians: MathF.PI / 4f));

    // Screen corners in order top-left, top-right, bottom-left, bottom-right.
    private static readonly string[] UprightCorners = ["red", "green", "blue", "yellow"];

    [GraphicsFact]
    public void FixedFunctionNormalMappedAndSimpleShowTheSameUprightOrientation()
    {
        WithEngineGame((game, directory) =>
        {
            using (var fixedFunction = Render(game, directory, "fixed-function", ShaderMaterialTestData.FixedFunction(QuadrantTexture)))
            {
                AssertCorners("FixedFunction", fixedFunction, UprightCorners);
            }

            using (var normalMapped = Render(game, directory, "normal-mapped", ShaderMaterialTestData.NormalMapped(QuadrantTexture, FlatNormalTexture)))
            {
                AssertCorners("NormalMapped", normalMapped, UprightCorners);
            }

            using (var simple = Render(game, directory, "simple", ShaderMaterialTestData.Simple(QuadrantTexture, new Vector4(1, 1, 0, 0))))
            {
                AssertCorners("Simple", simple, UprightCorners);
            }
        });
    }

    [GraphicsFact]
    public void SimpleWithNonIdentityTexCoordTransformShowsTheUprightTopHalf()
    {
        WithEngineGame((game, directory) =>
        {
            // Flip V before the transform: scale (1, 0.5) maps the quad onto the image's top half, so the
            // top row shows red and the bottom row green. Flipping after the transform samples the bottom
            // half (blue, yellow); no flip samples green on top and red below.
            using var simple = Render(
                game,
                directory,
                "simple-half",
                ShaderMaterialTestData.Simple(BandsTexture, new Vector4(1, 0.5f, 0, 0)));

            AssertCorners("Simple (scale 1, 0.5)", simple, ["red", "red", "green", "green"], low: 0.25, high: 0.75);
        });
    }

    private static void WithEngineGame(Action<Game, string> body)
    {
        var root = Path.Combine(Path.GetTempPath(), "panopticon-tests", "shader-orientation", Guid.NewGuid().ToString("N"));
        var directory = Path.Combine(root, "captures");
        Directory.CreateDirectory(directory);
        try
        {
            var files = (UnitPackageMemoryFileSystem)PanopticonEngineContent.CreateFileSystem();
            files.AddFile("art/textures/" + QuadrantTexture, ShaderMaterialTestData.QuadrantTga());
            files.AddFile("art/textures/" + FlatNormalTexture, ShaderMaterialTestData.FlatNormalTga());
            files.AddFile("art/textures/" + BandsTexture, ShaderMaterialTestData.BandsTga());

            var userRoot = Path.Combine(root, "user");
            Directory.CreateDirectory(userRoot);

            var installation = new GameInstallation(PanopticonEngineDefinition.Instance, () => files);
            using var game = new Game(
                installation,
                null,
                new Configuration { NoAudio = true, UserDataRootPath = userRoot },
                null);

            body(game, directory);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static Image<Rgba32> Render(Game game, string directory, string label, ImportedMaterial material)
    {
        var imported = ShaderMaterialTestData.QuadModel(material);
        var model = ImportedModelMaterializer.MaterializeModel(imported, game.AssetStore.LoadContext);
        var path = Path.Combine(directory, label + ".png");

        // No warm-up frame: in 10 fresh processes, each test's first frame after device creation matched
        // a second render of the same material with zero differing pixels, and all corners were correct.
        StandaloneModelCapture.Capture(
            game,
            model,
            game.AssetStore.LoadContext,
            path,
            new Size(ViewportSize, ViewportSize),
            null,
            Matrix4x4.Identity,
            CaptureOptions);

        return Image.Load<Rgba32>(path);
    }

    private static void AssertCorners(string label, Image<Rgba32> image, string[] expected, double low = 0.2, double high = 0.8)
    {
        var actual = SampleCorners(image, low, high);
        Assert.True(
            actual.SequenceEqual(expected),
            $"{label}: corners top-left, top-right, bottom-left, bottom-right were " +
            $"[{string.Join(", ", actual)}]; expected [{string.Join(", ", expected)}].");
    }

    /// <summary>Samples the quad's bounding box at the <paramref name="low"/> and <paramref name="high"/> fractions.</summary>
    private static string[] SampleCorners(Image<Rgba32> image, double low, double high)
    {
        var background = image[0, 0];
        var minX = int.MaxValue;
        var minY = int.MaxValue;
        var maxX = -1;
        var maxY = -1;
        for (var y = 0; y < image.Height; y++)
        {
            for (var x = 0; x < image.Width; x++)
            {
                if (!Differs(image[x, y], background))
                {
                    continue;
                }

                minX = Math.Min(minX, x);
                minY = Math.Min(minY, y);
                maxX = Math.Max(maxX, x);
                maxY = Math.Max(maxY, y);
            }
        }

        Assert.True(maxX > minX && maxY > minY, "The quad did not render: no pixels differ from the background.");

        string At(double fx, double fy)
        {
            var x = minX + (int)Math.Round(fx * (maxX - minX));
            var y = minY + (int)Math.Round(fy * (maxY - minY));
            return Classify(image[x, y]);
        }

        return [At(low, low), At(high, low), At(low, high), At(high, high)];
    }

    private static bool Differs(Rgba32 pixel, Rgba32 background)
    {
        return Math.Abs(pixel.R - background.R) > 30
            || Math.Abs(pixel.G - background.G) > 30
            || Math.Abs(pixel.B - background.B) > 30;
    }

    /// <summary>Nearest primary after normalising brightness, so lighting does not change the class.</summary>
    private static string Classify(Rgba32 pixel)
    {
        var max = Math.Max(pixel.R, Math.Max(pixel.G, pixel.B));
        Assert.True(max >= 60, $"Sampled pixel ({pixel.R}, {pixel.G}, {pixel.B}) is too dark to classify.");

        var r = pixel.R / (double)max;
        var g = pixel.G / (double)max;
        var b = pixel.B / (double)max;

        (string Name, double R, double G, double B)[] primaries =
        [
            ("red", 1, 0, 0),
            ("green", 0, 1, 0),
            ("blue", 0, 0, 1),
            ("yellow", 1, 1, 0),
        ];

        return primaries
            .OrderBy(p => Math.Pow(p.R - r, 2) + Math.Pow(p.G - g, 2) + Math.Pow(p.B - b, 2))
            .First()
            .Name;
    }
}

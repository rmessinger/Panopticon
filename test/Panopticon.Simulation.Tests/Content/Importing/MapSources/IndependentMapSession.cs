using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Panopticon.Data;
using Panopticon.Graphics;
using Panopticon.Input;
using Panopticon.Content.Importing.Units.Materialization;
using Panopticon.IO;
using Panopticon.Mathematics;
using Panopticon.Mods.BuiltIn;
using Panopticon.Tests.Data.IndependentMaps;
using Xunit;
using Rectangle = Panopticon.Mathematics.Rectangle;

namespace Panopticon.Tests.Content.Importing.MapSources;

/// <summary>Sessions over the independent map fixture, and frame capture helpers shared by map scene proofs.</summary>
internal static class IndependentMapSession
{
    // Metric cutover scale: runtime lattice coordinates and heights are in meters.
    private const float S = (float)UnitConversionPolicy.GeneralsFeetToMeters;

    /// <summary>Overview camera height in meters: the fixture road and lake both fit in the frame.</summary>
    internal const float ProofCameraHeight = 700f * S;

    /// <summary>Overview look-at point in meters, between the road and the lake.</summary>
    internal static readonly Vector3 OverviewLookAt = new(195f, 130f, 0f);

    /// <summary>Close-up camera height in meters above the ground for the glTF unit proof.</summary>
    internal const float UnitCameraHeight = 60f * S;

    // The catalog and discovery of a session that can reach the fixture provider through its environment variable.
    internal static ContentSelectionResolver SessionResolver(out ContentProviderDescriptor provider) =>
        SessionResolverFor(SyntheticFlatMapFixture.SourceDirectory, out provider);

    // Same as SessionResolver, but the map provider reads from <paramref name="sourceDirectory"/> (a scratch copy of the fixture source).
    // Other names come from the process environment, so a Generals rules host finds CNC_GENERALS_PATH.
    internal static ContentSelectionResolver SessionResolverFor(string sourceDirectory, out ContentProviderDescriptor provider)
    {
        provider = SyntheticFlatMapFixture.Provider;
        var catalog = ContentProviderCatalog.All.Append(provider).ToArray();
        var discovery = new InstallationDiscovery(
            catalog,
            [],
            name => name == SyntheticFlatMap.ProviderEnvironmentVariable ? sourceDirectory : Environment.GetEnvironmentVariable(name));
        return new ContentSelectionResolver(discovery, catalog);
    }

    internal static Game CreateSessionGame(ContentResolution resolution, string userRoot)
    {
        return new Game(
            resolution.RulesHostInstallation!,
            null,
            new Configuration { NoAudio = true, UserDataRootPath = userRoot },
            null);
    }

    internal static string NewSandboxRoot(string name)
    {
        var root = Path.Combine(Path.GetTempPath(), "opencode", name, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }

    /// <summary>An engine-host game whose file system records every requested path into <paramref name="requested"/>.</summary>
    internal static Game CreateRecordingSessionGame(ContentResolution resolution, string userRoot, List<string> requested)
    {
        var installation = new GameInstallation(
            PanopticonEngineDefinition.Instance,
            () => new RecordingFileSystem(PanopticonEngineContent.CreateFileSystem(), requested));

        return new Game(
            installation,
            null,
            new Configuration { NoAudio = true, UserDataRootPath = userRoot },
            null);
    }

    /// <summary>Directory under the env var PANOPTICON_PROOF_DIR when set (created if missing), else the shared temp proof directory.</summary>
    internal static string ProofDirectory()
    {
        var root = Environment.GetEnvironmentVariable("PANOPTICON_PROOF_DIR");
        if (string.IsNullOrWhiteSpace(root))
        {
            root = Path.Combine(Path.GetTempPath(), "opencode", "proofs");
        }

        Directory.CreateDirectory(root);
        return root;
    }

    /// <summary>Advances the logic by <paramref name="frames"/> fixed steps with no input and returns the frame delta.</summary>
    /// <remarks>The caller enables the fixed logic timestep first.</remarks>
    internal static int Tick(Game game, int frames)
    {
        var empty = Array.Empty<InputMessage>();
        var before = game.GameLogic.CurrentFrame.Value;
        for (var frame = 0; frame < frames; frame++)
        {
            game.Update(empty);
        }

        var delta = (int)(game.GameLogic.CurrentFrame.Value - before);
        Assert.Equal(frames, delta);
        return delta;
    }

    /// <summary>
    /// Renders the scene from the tactical camera looking at <paramref name="lookAt"/> (default <see cref="OverviewLookAt"/>)
    /// at <paramref name="heightAboveGround"/> (default <see cref="ProofCameraHeight"/>), writes
    /// <paramref name="fileName"/> under <see cref="ProofDirectory"/>, and returns the captured BGRA frame.
    /// </summary>
    internal static CapturedFrame CaptureFrame(Game game, string fileName, Vector3? lookAt = null, float? heightAboveGround = null)
    {
        // Pause so the warm-up renders do not advance the logic frame the capture shows.
        game.IsLogicRunning = false;

        var view = game.Scene3D!.TacticalView;
        view.LookAt(lookAt ?? OverviewLookAt);

        view.InitHeightForMap();
        view.SetAngleAndPitchToDefault();
        view.SnapHeightAboveGround(heightAboveGround ?? ProofCameraHeight);

        var empty = Array.Empty<InputMessage>();
        for (var warmup = 0; warmup < 3; warmup++)
        {
            game.Update(empty);
            game.Panel.EnsureFrame(new Rectangle(0, 0, 1280, 800));
            game.Render();
        }

        var target = game.Panel.Framebuffer.ColorTargets[0].Target;
        var frame = FrameCapturer.Capture(game.GraphicsDevice, target);
        FrameCapturer.CaptureToPng(game.GraphicsDevice, target, Path.Combine(ProofDirectory(), fileName));
        return frame;
    }

    /// <summary>
    /// Fractions of the 1280x800 frame in the road, ground and water classes of the lit colours this fixture renders
    /// (brown road, olive ground, dark lake). A pixel counts once, in the first class it matches in the order road, ground, water.
    /// </summary>
    internal sealed record ColourClasses(double Ground, double Road, double Water)
    {
        public static ColourClasses Compute(byte[] bgraPixelData)
        {
            double ground = 0;
            double road = 0;
            double water = 0;
            var count = bgraPixelData.Length / 4;

            for (var index = 0; index + 3 < bgraPixelData.Length; index += 4)
            {
                int b = bgraPixelData[index];
                int g = bgraPixelData[index + 1];
                int r = bgraPixelData[index + 2];

                if (IsRoad(r, g, b))
                {
                    road++;
                }
                else if (IsGround(r, g, b))
                {
                    ground++;
                }
                else if (IsWater(r, g, b))
                {
                    water++;
                }
            }

            return new ColourClasses(ground / count, road / count, water / count);
        }

        internal static bool IsRoad(int r, int g, int b) => r > g + 12 && r > b + 14;

        internal static bool IsGround(int r, int g, int b) => Math.Abs(r - g) <= 10 && g > b + 14 && r > 45;

        internal static bool IsWater(int r, int g, int b) => b >= r && Math.Max(r, Math.Max(g, b)) <= 70;
    }

    /// <summary>
    /// Fraction of the whole frame whose pixels are neither road, ground nor water (the same first-match rules as
    /// <see cref="ColourClasses"/>). Measures what a close-up unit adds to the frame.
    /// </summary>
    internal static double NonTerrainShare(CapturedFrame frame)
    {
        var other = 0;
        var pixels = frame.PixelData.Length / 4;
        for (var index = 0; index + 3 < frame.PixelData.Length; index += 4)
        {
            int b = frame.PixelData[index];
            int g = frame.PixelData[index + 1];
            int r = frame.PixelData[index + 2];

            if (!ColourClasses.IsRoad(r, g, b) && !ColourClasses.IsGround(r, g, b) && !ColourClasses.IsWater(r, g, b))
            {
                other++;
            }
        }

        return (double)other / pixels;
    }

    internal sealed record LuminanceStats(double BrightFraction, float Min, float Max, double Mean, int Distinct, double StandardDeviation)
    {
        public static LuminanceStats Compute(byte[] pixelData)
        {
            double bright = 0;
            double sum = 0;
            var minimum = float.MaxValue;
            var maximum = float.MinValue;
            var distinct = new HashSet<byte>();

            for (var index = 0; index + 3 < pixelData.Length; index += 4)
            {
                // BGRA order (FrameCapturer); luminance from the RGB channels.
                var value = (0.299f * pixelData[index + 2]) + (0.587f * pixelData[index + 1]) + (0.114f * pixelData[index]);
                bright += value > 8f ? 1 : 0;
                sum += value;
                minimum = MathF.Min(minimum, value);
                maximum = MathF.Max(maximum, value);
                distinct.Add((byte)(int)value);
            }

            var count = pixelData.Length / 4;
            var mean = sum / count;
            var variance = 0d;

            for (var index = 0; index + 3 < pixelData.Length; index += 4)
            {
                var value = (0.299f * pixelData[index + 2]) + (0.587f * pixelData[index + 1]) + (0.114f * pixelData[index]);
                variance += (value - mean) * (value - mean);
            }

            return new LuminanceStats(bright / count, minimum, maximum, mean, distinct.Count, Math.Sqrt(variance / count));
        }
    }

    internal sealed class RecordingFileSystem : FileSystem
    {
        private readonly FileSystem _inner;
        private readonly List<string> _requested;

        public RecordingFileSystem(FileSystem inner, List<string> requested)
        {
            _inner = inner;
            _requested = requested;
            AddDisposable(inner);
        }

        public override FileSystemEntry? GetFile(string filePath)
        {
            _requested.Add(filePath);
            return _inner.GetFile(filePath);
        }

        public override IEnumerable<FileSystemEntry> GetFilesInDirectory(
            string directoryPath,
            string searchPattern = "*",
            SearchOption searchOption = SearchOption.TopDirectoryOnly)
        {
            _requested.Add(directoryPath);
            return _inner.GetFilesInDirectory(directoryPath, searchPattern, searchOption);
        }
    }
}

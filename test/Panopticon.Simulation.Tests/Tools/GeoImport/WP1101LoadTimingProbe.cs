using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Panopticon.Logic;
using Panopticon.Tests.Data;
using Xunit;

namespace Panopticon.Tests.Tools.GeoImport;

// WP1101 load-time probe for base and head comparison: times LoadMap on fresh games only, using the public game API.
// Runs only when WP1101_LOAD_PACKAGE and WP1101_LOAD_OUT are set; each line of the output is one load in milliseconds.
[Collection("SerialGameTests")]
public sealed class WP1101LoadTimingProbe
{
    private const int Loads = 3;

    [Trait("Category", "Interactive")]
    [GameFact(SageGame.CncGenerals)]
    public void LoadTiming()
    {
        var package = Environment.GetEnvironmentVariable("WP1101_LOAD_PACKAGE")?.Trim();
        var output = Environment.GetEnvironmentVariable("WP1101_LOAD_OUT")?.Trim();
        if (string.IsNullOrWhiteSpace(package) || string.IsNullOrWhiteSpace(output))
        {
            return;
        }

        Assert.False(File.Exists(output), $"Refusing to overwrite {output}.");

        var lines = new string[Loads];
        for (var i = 0; i < Loads; i++)
        {
            var userRoot = Path.Combine(Path.GetTempPath(), "opencode", "wp1101-load", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(userRoot);
            using var game = new Panopticon.Game(
                InstalledFilesTestData.GetInstallation(SageGame.CncGenerals),
                preferredBackend: null,
                new Configuration { NoAudio = true, SkipStartingBuildings = true, UserDataRootPath = userRoot },
                window: null);

            var start = Stopwatch.GetTimestamp();
            game.LoadMap(package, [], GameType.SinglePlayer);
            lines[i] = $"load {i + 1}: {Stopwatch.GetElapsedTime(start).TotalMilliseconds:F1} ms, objects {game.Scene3D.GameObjects.Objects.Count()}";
        }

        File.WriteAllLines(output, lines);
    }
}

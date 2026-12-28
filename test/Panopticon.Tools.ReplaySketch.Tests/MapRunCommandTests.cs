using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Panopticon.Data;
using Panopticon.Mods.BuiltIn;
using Panopticon.Tools.ReplaySketch.Model;
using Panopticon.Tools.TestHarness;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Xunit;

namespace Panopticon.Tests.Tools.ReplaySketch;

// Game boots run serially with the other game-booting class in this project (the headless device
// and content parsing are process-wide state).
[Collection("SerialGameTests")]
public sealed class MapRunCommandTests : IDisposable
{
    private static readonly string FixtureRoot = Path.Combine(AppContext.BaseDirectory, "Data", "IndependentMaps", "PanopticonFlat");

    private readonly string _root = Path.Combine(Path.GetTempPath(), "MapRunCommandTests_" + Guid.NewGuid().ToString("N"));
    private readonly RecordingReporter _reporter = new();

    public MapRunCommandTests()
    {
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        Directory.Delete(_root, recursive: true);
    }

    private static string Package => Path.Combine(FixtureRoot, "Package");

    private static string PackageGltf => Path.Combine(FixtureRoot, "PackageGltf");

    private static string Source => Path.Combine(FixtureRoot, "Source");

    // R1: engine host with a fake environment and no locators runs the fixture package and reports
    // the engine provider, the map source, the requested frame count, and the placed objects.
    [GraphicsFact]
    public void EngineHost_FixtureRun_ExitsZero_WithExpectedResult()
    {
        var outputPath = Path.Combine(_root, "r1.json");

        var exit = MapRunCommand.Run(
            ["--run-map", Package, "--map-source", $"a6flat={Source}", "--frames", "30", "--output", outputPath],
            _reporter,
            Discovery());

        Assert.Equal(0, exit);
        using var document = JsonDocument.Parse(File.ReadAllText(outputPath));
        var root = document.RootElement;
        Assert.Equal("panopticon", root.GetProperty("rulesHost").GetString());
        Assert.Equal("a6flat", root.GetProperty("mapSource").GetString());
        Assert.Empty(root.GetProperty("modelSources").EnumerateArray());
        Assert.Equal(30, root.GetProperty("frames").GetInt32());
        Assert.Equal(30u, root.GetProperty("finalFrame").GetUInt32());
        Assert.True(root.GetProperty("objectCount").GetInt32() > 0, "The run placed no objects.");
        Assert.Equal(JsonValueKind.Null, root.GetProperty("capture").ValueKind);
    }

    // R2: --capture writes a PNG of the map camera that is not a uniform colour.
    [GraphicsFact]
    public void Capture_WritesNonUniformPng()
    {
        var capturePath = Path.Combine(_root, "frame.png");

        var exit = MapRunCommand.Run(
            ["--run-map", Package, "--map-source", $"a6flat={Source}", "--capture", capturePath],
            _reporter,
            Discovery());

        Assert.Equal(0, exit);
        Assert.True(File.Exists(capturePath), "The capture PNG was not written.");
        using var image = Image.Load<Rgba32>(capturePath);
        var distinct = new HashSet<byte>();
        double sum = 0;
        var pixels = image.Width * image.Height;
        for (var y = 0; y < image.Height; y++)
        {
            for (var x = 0; x < image.Width; x++)
            {
                var pixel = image[x, y];
                var luminance = (0.299f * pixel.R) + (0.587f * pixel.G) + (0.114f * pixel.B);
                distinct.Add((byte)Math.Clamp((int)luminance, 0, 255));
                sum += luminance;
            }
        }

        Assert.True(distinct.Count > 32, $"Capture is uniform: {distinct.Count} distinct luminance values, mean {sum / pixels:F1}.");
    }

    // R3: the glTF package places a unit no provider publishes; the run fails naming source and unit.
    [GraphicsFact]
    public void PackageGltf_Fails_NamingTheUnpublishedUnit()
    {
        var exit = MapRunCommand.Run(
            ["--run-map", PackageGltf, "--map-source", $"a6flat={Source}"],
            _reporter,
            Discovery());

        Assert.Equal(1, exit);
        var text = Errors();
        Assert.Contains("gltfproof", text, StringComparison.Ordinal);
        Assert.Contains("AnimatedSoldier", text, StringComparison.Ordinal);
    }

    // R4: usage, resolution, and load failures exit non-zero with actionable messages and no installation.
    [Fact]
    public void InvalidGamePath_FailsEvenWithValidEnvironment_NamingPathAndOption()
    {
        var valid = GeneralsRoot("r4-env");

        var exit = MapRunCommand.Run(
            ["--run-map", Package, "--map-source", $"a6flat={Source}", "--game", "CncGenerals", "--game-path", Path.Combine(_root, "absent-install")],
            _reporter,
            Discovery(("CNC_GENERALS_PATH", valid)));

        Assert.Equal(1, exit);
        var text = Errors();
        Assert.Contains(Path.Combine(_root, "absent-install"), text, StringComparison.Ordinal);
        Assert.Contains("--game-path", text, StringComparison.Ordinal);
    }

    [Fact]
    public void ZeroHour_WithoutBaseGame_Fails_NamingBaseAndOptions()
    {
        var zeroHour = ZeroHourRoot("r4-zh");

        var exit = MapRunCommand.Run(
            ["--run-map", Package, "--map-source", $"a6flat={Source}", "--game", "CncGeneralsZeroHour", "--game-path", zeroHour],
            _reporter,
            Discovery());

        Assert.Equal(1, exit);
        var text = Errors();
        Assert.Contains("CNC_GENERALS_PATH", text, StringComparison.Ordinal);
        Assert.Contains("--base-game-path", text, StringComparison.Ordinal);
    }

    [Fact]
    public void TwoAutoDiscoveredInstalls_Fail_AsAmbiguous()
    {
        var one = GeneralsRoot("r4-amb-one");
        var two = GeneralsRoot("r4-amb-two");
        var discovery = new InstallationDiscovery(
            ContentProviderCatalog.All,
            [new FixedGeneralsLocator(one, two)],
            _ => null);

        var exit = MapRunCommand.Run(
            ["--run-map", Package, "--map-source", $"a6flat={Source}", "--game", "CncGenerals"],
            _reporter,
            discovery);

        Assert.Equal(1, exit);
        var text = Errors();
        Assert.Contains(one, text, StringComparison.Ordinal);
        Assert.Contains(two, text, StringComparison.Ordinal);
    }

    [Fact]
    public void UnknownMapSourceId_Fails_NamingTheId()
    {
        var exit = MapRunCommand.Run(
            ["--run-map", Package, "--map-source", "nosuch"],
            _reporter,
            Discovery());

        Assert.Equal(1, exit);
        Assert.Contains("'nosuch'", Errors(), StringComparison.Ordinal);
    }

    [GraphicsFact]
    public void MissingMap_Fails_NamingMapAndSource()
    {
        var absent = Path.Combine(_root, "absent", "absent.map");

        var exit = MapRunCommand.Run(
            ["--run-map", absent, "--map-source", $"a6flat={Source}"],
            _reporter,
            Discovery());

        Assert.Equal(1, exit);
        var text = Errors();
        Assert.Contains(absent, text, StringComparison.Ordinal);
        Assert.Contains("a6flat", text, StringComparison.Ordinal);
    }

    [Fact]
    public void MissingMapSource_Fails_WithUsage()
    {
        var exit = MapRunCommand.Run(["--run-map", Package], _reporter, Discovery());

        Assert.Equal(1, exit);
        Assert.Contains(_reporter.Errors, text => text.Contains("--map-source", StringComparison.Ordinal));
        Assert.Contains(_reporter.Errors, text => text.StartsWith("Usage:", StringComparison.Ordinal));
    }

    [Fact]
    public void BadFrames_UnknownOption_AndBadGame_FailWithUsage()
    {
        var badFrames = MapRunCommand.Run(["--run-map", Package, "--map-source", $"a6flat={Source}", "--frames", "many"], _reporter, Discovery());
        var unknownOption = MapRunCommand.Run(["--run-map", Package, "--map-source", $"a6flat={Source}", "--frames-2", "5"], _reporter, Discovery());
        var missingValue = MapRunCommand.Run(["--run-map", Package, "--map-source"], _reporter, Discovery());
        var badGame = MapRunCommand.Run(["--run-map", Package, "--map-source", $"a6flat={Source}", "--game", "Nope"], _reporter, Discovery());

        foreach (var exit in new[] { badFrames, unknownOption, missingValue, badGame })
        {
            Assert.Equal(1, exit);
        }

        Assert.Contains(_reporter.Errors, text => text.Contains("--frames must be a non-negative integer", StringComparison.Ordinal));
        Assert.Contains(_reporter.Errors, text => text.Contains("Unknown option '--frames-2'", StringComparison.Ordinal));
        Assert.Contains(_reporter.Errors, text => text.Contains("Option '--map-source' needs a value", StringComparison.Ordinal));
        Assert.Contains(_reporter.Errors, text => text.Contains("--game must be a SageGame name", StringComparison.Ordinal));
        Assert.Equal(4, _reporter.Errors.Count(text => text.StartsWith("Usage:", StringComparison.Ordinal)));
    }

    // R5: a --config file supplies the map source; command-line values override config values.
    [GraphicsFact]
    public void ConfigFallback_RunsTheMap_AndCommandLineOverrides()
    {
        var configPath = Path.Combine(_root, "run-map-config.json");
        File.WriteAllText(configPath, $$"""{"MapSource": "a6flat={{Source}}"}""");
        var outputA = Path.Combine(_root, "r5a.json");

        var exitA = MapRunCommand.Run(
            ["--run-map", Package, "--config", configPath, "--output", outputA],
            _reporter,
            Discovery());

        Assert.Equal(0, exitA);
        using (var document = JsonDocument.Parse(File.ReadAllText(outputA)))
        {
            Assert.Equal("panopticon", document.RootElement.GetProperty("rulesHost").GetString());
            Assert.Equal("a6flat", document.RootElement.GetProperty("mapSource").GetString());
        }

        var validRoot = GeneralsRoot("r5-config-path");
        var invalidPath = Path.Combine(_root, "r5-cli-invalid");
        var overridingConfig = Path.Combine(_root, "run-map-config-b.json");
        File.WriteAllText(overridingConfig, JsonSerializer.Serialize(
            new TestHarnessConfig { Game = SageGame.CncGenerals, GamePath = validRoot, MapSource = $"a6flat={Source}" },
            Program.JsonOptions));

        var exitB = MapRunCommand.Run(
            ["--run-map", Package, "--config", overridingConfig, "--game-path", invalidPath],
            _reporter,
            Discovery());

        Assert.Equal(1, exitB);
        var text = Errors();
        Assert.Contains(invalidPath, text, StringComparison.Ordinal);
        Assert.DoesNotContain(validRoot, text, StringComparison.Ordinal);
    }

    // R6: title -> engine host -> title in one process, on the real installation. Runs only when
    // CNC_GENERALS_PATH is set; the acceptance environment sets it.
    [Fact]
    public void SwitchingTitleEngineHostTitle_InOneProcess_KeepsStockCountsAndEnvironment()
    {
        const string stockMap = "maps/alpine assault/alpine assault.map";
        var environmentBefore = Environment.GetEnvironmentVariable("CNC_GENERALS_PATH");
        if (string.IsNullOrWhiteSpace(environmentBefore))
        {
            return;
        }

        var directoryBefore = Directory.GetCurrentDirectory();
        var stockOutput1 = Path.Combine(_root, "r6-stock-1.json");
        var engineOutput = Path.Combine(_root, "r6-engine.json");
        var stockOutput2 = Path.Combine(_root, "r6-stock-2.json");

        var exit1 = MapRunCommand.Run(
            ["--run-map", stockMap, "--map-source", "generals", "--game", "CncGenerals", "--output", stockOutput1],
            _reporter);
        var exit2 = MapRunCommand.Run(
            ["--run-map", Package, "--map-source", $"a6flat={Source}", "--output", engineOutput],
            _reporter);
        var exit3 = MapRunCommand.Run(
            ["--run-map", stockMap, "--map-source", "generals", "--game", "CncGenerals", "--output", stockOutput2],
            _reporter);

        Assert.Equal(0, exit1);
        Assert.Equal(0, exit2);
        Assert.Equal(0, exit3);

        using var stock1 = JsonDocument.Parse(File.ReadAllText(stockOutput1));
        using var engine = JsonDocument.Parse(File.ReadAllText(engineOutput));
        using var stock2 = JsonDocument.Parse(File.ReadAllText(stockOutput2));
        Assert.Equal("generals", stock1.RootElement.GetProperty("rulesHost").GetString());
        Assert.Equal("panopticon", engine.RootElement.GetProperty("rulesHost").GetString());
        Assert.Equal("generals", stock2.RootElement.GetProperty("rulesHost").GetString());
        var objectCount1 = stock1.RootElement.GetProperty("objectCount").GetInt32();
        var objectCount2 = stock2.RootElement.GetProperty("objectCount").GetInt32();
        Assert.True(objectCount1 > 0, "The stock run placed no objects.");
        Assert.Equal(objectCount1, objectCount2);

        Assert.Equal(environmentBefore, Environment.GetEnvironmentVariable("CNC_GENERALS_PATH"));
        Assert.Equal(directoryBefore, Directory.GetCurrentDirectory());
    }

    // T6: a relative package path inside the source directory resolves through the source, not the
    // working directory.
    [GraphicsFact]
    public void RelativePackageInsideSource_RunMapExitsZero()
    {
        var sourceDirectory = Path.Combine(_root, "run-source");
        CopyDirectory(Source, sourceDirectory);
        var relativeMap = Path.Combine("RelPkg-" + Guid.NewGuid().ToString("N"), "pkg");
        CopyDirectory(Package, Path.Combine(sourceDirectory, relativeMap));
        var outputPath = Path.Combine(_root, "t6.json");

        var exit = MapRunCommand.Run(
            ["--run-map", relativeMap, "--map-source", $"a6flat={sourceDirectory}", "--output", outputPath],
            _reporter,
            Discovery());

        Assert.Equal(0, exit);
        using var document = JsonDocument.Parse(File.ReadAllText(outputPath));
        Assert.Equal("a6flat", document.RootElement.GetProperty("mapSource").GetString());
        Assert.Equal(relativeMap, document.RootElement.GetProperty("map").GetString());
    }

    private static void CopyDirectory(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (var file in Directory.EnumerateFiles(source))
        {
            File.Copy(file, Path.Combine(destination, Path.GetFileName(file)));
        }

        foreach (var directory in Directory.EnumerateDirectories(source))
        {
            CopyDirectory(directory, Path.Combine(destination, Path.GetFileName(directory)));
        }
    }

    private string Errors()
    {
        return string.Join("\n", _reporter.Errors);
    }

    private static InstallationDiscovery Discovery(params (string Name, string Value)[] values)
    {
        var environment = values.ToDictionary(entry => entry.Name, entry => entry.Value, StringComparer.Ordinal);
        return new InstallationDiscovery(
            ContentProviderCatalog.All,
            Array.Empty<IInstallationLocator>(),
            name => environment.TryGetValue(name, out var value) ? value : null);
    }

    private string GeneralsRoot(string name)
    {
        return CreateRoot(name, "generals.exe", "INI.big");
    }

    private string ZeroHourRoot(string name)
    {
        return CreateRoot(name, "generals.exe", "INI.big", "INIZH.big");
    }

    private string CreateRoot(string name, params string[] files)
    {
        var root = Path.Combine(_root, name);
        Directory.CreateDirectory(root);
        foreach (var file in files)
        {
            var full = Path.Combine(root, file);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.Create(full).Dispose();
        }

        return root;
    }

    private sealed class RecordingReporter : ITestHarnessReporter
    {
        public List<string> Infos { get; } = [];

        public List<string> Errors { get; } = [];

        public void Error(string message)
        {
            Errors.Add(message);
        }

        public void Info(string message)
        {
            Infos.Add(message);
        }

        public void ActionDispatched(ActionType actionType, string? playerName, uint frame)
        {
        }

        public void ActionCompleted(ActionType actionType, string? playerName, uint frame)
        {
        }

        public void MatchOutcomeDecided(Panopticon.Logic.OutcomeStatus status, Panopticon.Logic.OutcomeReason reason, string? winnerName, uint frame)
        {
        }
    }

    // Reports the given Generals roots as its candidate paths, so auto-discovery sees several installs.
    private sealed class FixedGeneralsLocator : IInstallationLocator
    {
        private readonly string[] _paths;

        public FixedGeneralsLocator(params string[] paths)
        {
            _paths = paths;
        }

        public IEnumerable<GameInstallation> FindInstallations(IGameDefinition game)
        {
            return Array.Empty<GameInstallation>();
        }

        public IEnumerable<string> FindInstallationPaths(IGameDefinition game)
        {
            return game.Game == SageGame.CncGenerals ? _paths : Array.Empty<string>();
        }
    }
}

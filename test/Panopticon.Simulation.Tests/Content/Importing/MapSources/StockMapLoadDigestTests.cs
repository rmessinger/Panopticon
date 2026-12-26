#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Panopticon.Data;
using Panopticon.IO;
using Panopticon.Logic;
using Panopticon.Mathematics;
using Panopticon.Network;
using Panopticon.Tests.Data;
using Xunit;

namespace Panopticon.Tests.Content.Importing.MapSources;

// Digests what a stock map load produces (terrain, roads, water, objects, sides, players and the
// script files the route reads) so the same test can be run on a base commit and on a branch and
// the two digests compared.
//
// PANOPTICON_WRITE_MAP_DIGEST=1 appends each test's baseline line to Data/Map/StockMapLoadDigests.baseline.txt
// and then fails, so a write is never mistaken for a pass.
// PANOPTICON_MAP_DIGEST_OUT=<dir> also writes the full digest lines to <dir>/<host>-<route>.txt.
[Collection("SerialGameTests")]
public sealed class StockMapLoadDigestTests
{
    private const string WriteVariable = "PANOPTICON_WRITE_MAP_DIGEST";
    private const string DigestOutVariable = "PANOPTICON_MAP_DIGEST_OUT";
    private const string AlpineAssaultMap = "maps/alpine assault/alpine assault.map";
    private const string DeathValleyMap = "maps/death valley/death valley.map";

    [GameFact(SageGame.CncGenerals)]
    public void GeneralsHost_AlpineAssault_Skirmish_MatchesBaseline()
    {
        RunDigest(SageGame.CncGenerals, singlePlayer: false, AlpineAssaultMap);
    }

    [GameFact(SageGame.CncGenerals)]
    public void GeneralsHost_AlpineAssault_SinglePlayer_MatchesBaseline()
    {
        RunDigest(SageGame.CncGenerals, singlePlayer: true, AlpineAssaultMap);
    }

    [GameFact(SageGame.CncGeneralsZeroHour)]
    public void ZeroHourHost_DeathValley_Skirmish_MatchesBaseline()
    {
        RunDigest(SageGame.CncGeneralsZeroHour, singlePlayer: false, DeathValleyMap);
    }

    [GameFact(SageGame.CncGeneralsZeroHour)]
    public void ZeroHourHost_DeathValley_SinglePlayer_MatchesBaseline()
    {
        RunDigest(SageGame.CncGeneralsZeroHour, singlePlayer: true, DeathValleyMap);
    }

    private static PlayerSetting[] CreateSkirmishSettings()
    {
        return
        [
            new PlayerSetting(1, "FactionAmerica", new ColorRgb(255, 0, 0), 0, PlayerOwner.Player, "USA"),
            new PlayerSetting(2, "FactionGLA", new ColorRgb(0, 255, 0), 0, PlayerOwner.EasyAi, "GLA"),
        ];
    }

    private static void RunDigest(SageGame sageGame, bool singlePlayer, string mapPath)
    {
        var userRoot = Path.Combine(Path.GetTempPath(), "panopticon-map-digest-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(userRoot);

        try
        {
            var installation = InstalledFilesTestData.GetInstallation(sageGame);
            var requested = new List<string>();
            var recording = new GameInstallation(
                installation.Game,
                () => new RecordingFileSystem(installation.CreateFileSystem(), requested));

            var game = new Game(
                recording,
                null,
                new Configuration { NoAudio = true, UserDataRootPath = userRoot },
                null);

            var started = false;
            try
            {
                if (singlePlayer)
                {
                    game.StartSinglePlayerGame(mapPath, 1);
                }
                else
                {
                    game.StartSkirmishOrMultiPlayerGame(
                        mapPath,
                        new EchoConnection(),
                        CreateSkirmishSettings(),
                        1,
                        isMultiPlayer: false);
                }

                started = true;
                var host = installation.Game.Identifier;
                var route = singlePlayer ? "singleplayer" : "skirmish";
                var scriptPaths = requested.ToList();
                var lines = BuildDigestLines(game, host, route, mapPath, scriptPaths);
                var digest = Sha256Hex(string.Join("\n", lines));
                var skirmishScripts = ReadsScript(scriptPaths, "SkirmishScripts.scb");
                var multiplayerScripts = ReadsScript(scriptPaths, "MultiplayerScripts.scb");
                var actualLine = $"{host}|{route}|{mapPath}|{digest}|skirmish={Bool(skirmishScripts)}|multiplayer={Bool(multiplayerScripts)}";

                var digestOut = Environment.GetEnvironmentVariable(DigestOutVariable);
                if (!string.IsNullOrWhiteSpace(digestOut))
                {
                    Directory.CreateDirectory(digestOut);
                    File.WriteAllText(
                        Path.Combine(digestOut, $"{host}-{route}.txt"),
                        string.Join("\n", lines),
                        new UTF8Encoding(false));
                }

                if (Environment.GetEnvironmentVariable(WriteVariable) == "1")
                {
                    var baselinePath = BaselinePath();
                    Directory.CreateDirectory(Path.GetDirectoryName(baselinePath)!);
                    File.AppendAllText(baselinePath, actualLine + "\n", new UTF8Encoding(false));
                    Assert.Fail("baseline written; rerun without PANOPTICON_WRITE_MAP_DIGEST");
                }

                CompareWithBaseline(actualLine, host, route, mapPath, lines);
            }
            finally
            {
                // EndGame assumes a completed start; after a failed start it would mask the original exception.
                if (started)
                {
                    game.EndGame();
                }

                game.Dispose();
            }
        }
        finally
        {
            Directory.Delete(userRoot, recursive: true);
        }
    }

    private static void CompareWithBaseline(string actualLine, string host, string route, string mapPath, IReadOnlyList<string> lines)
    {
        var baselinePath = BaselinePath();
        var prefix = $"{host}|{route}|{mapPath}|";
        var expectedLine = File.Exists(baselinePath)
            ? File.ReadAllLines(baselinePath).FirstOrDefault(line => line.StartsWith(prefix, StringComparison.Ordinal))
            : null;

        if (expectedLine == null)
        {
            Assert.Fail(
                $"No baseline line starting with '{prefix}' in {baselinePath}.\n" +
                $"actual: {actualLine}\n" +
                $"actual digest lines:\n{string.Join("\n", lines)}");
        }

        if (!string.Equals(expectedLine, actualLine, StringComparison.Ordinal))
        {
            Assert.Fail(
                $"Map load digest mismatch for {host} {route} {mapPath}.\n" +
                $"expected: {expectedLine}\n" +
                $"actual:   {actualLine}\n" +
                $"actual digest lines:\n{string.Join("\n", lines)}");
        }
    }

    private static string BaselinePath()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current != null && current.Name != "bin")
        {
            current = current.Parent;
        }

        current = current?.Parent ?? throw new InvalidOperationException("Could not locate test project root.");

        return Path.Combine(current.FullName, "Data", "Map", "StockMapLoadDigests.baseline.txt");
    }

    private static List<string> BuildDigestLines(Game game, string host, string route, string mapPath, IReadOnlyList<string> scriptPaths)
    {
        var scene = game.Scene3D;
        var lines = new List<string>
        {
            Line($"host={host} route={route} map={mapPath}"),
        };

        foreach (var texture in scene.MapFile.BlendTileData.Textures)
        {
            var file = game.AssetStore.TerrainTextures.GetByName(texture.Name)?.Texture;
            var hash = file == null ? null : TerrainTextureHash(game, file);
            lines.Add(Line($"terrain {texture.Name}|{texture.CellSize}|{file ?? string.Empty}|{hash ?? "missing"}"));
        }

        lines.Add(Line($"roads {scene.Roads.Count}"));
        lines.AddRange(scene.Roads
            .Select(road => Line($"road {road.Template.Name}"))
            .OrderBy(line => line, StringComparer.Ordinal));

        lines.AddRange(scene.WaterAreas.Bounds
            .Select(bounds => Line($"waterarea {bounds.X:F3},{bounds.Y:F3},{bounds.Width:F3},{bounds.Height:F3}"))
            .OrderBy(line => line, StringComparer.Ordinal));

        var waterSetLines = new List<string>();
        foreach (var waterSet in game.AssetStore.WaterSets)
        {
            var waterTexture = waterSet.WaterTexture.Value?.Texture;
            var dimensions = waterTexture == null ? "missing" : Line($"{waterTexture.Width}x{waterTexture.Height}");
            waterSetLines.Add(Line($"waterset {waterSet.TimeOfDay}|{waterSet.WaterTexture.Name}|{dimensions}"));
        }

        lines.AddRange(waterSetLines.OrderBy(line => line, StringComparer.Ordinal));
        lines.Add(Line($"watertransparency {game.AssetStore.WaterTransparency.Current.TransparentWaterDepth:F6}"));

        lines.Add(Line($"lighting {scene.MapFile.GlobalLighting.Time}"));

        var objects = scene.GameObjects.Objects.ToList();
        lines.Add(Line($"objects {objects.Count}"));
        lines.AddRange(objects
            .GroupBy(gameObject => gameObject.Definition.Name)
            .OrderBy(group => group.Key, StringComparer.Ordinal)
            .Select(group => Line($"object {group.Key}x{group.Count()}")));

        foreach (var side in scene.MapFile.SidesList.Players)
        {
            lines.Add(Line($"side {side.Name}|{side.Faction}|{Bool(side.IsHuman)}|{side.Allies}|{side.Enemies}"));
        }

        lines.AddRange(scene.MapFile.GetTeams()
            .Select(team => Line($"team {team.Name}"))
            .OrderBy(line => line, StringComparer.Ordinal));

        foreach (var player in scene.Players)
        {
            lines.Add(Line($"player {player.Name}|{player.Side}|{Bool(player.IsHuman)}|{player.Team}|{player.Rank.CurrentRank}|{player.BankAccount.Money}"));
        }

        lines.Add(Line($"local {scene.LocalPlayer?.Name}"));

        var skirmishScripts = ReadsScript(scriptPaths, "SkirmishScripts.scb");
        var multiplayerScripts = ReadsScript(scriptPaths, "MultiplayerScripts.scb");
        lines.Add(Line($"scripts skirmish={Bool(skirmishScripts)} multiplayer={Bool(multiplayerScripts)}"));

        return lines;
    }

    private static string? TerrainTextureHash(Game game, string file)
    {
        var entry = game.ContentManager.FileSystem.GetFile("Art/Terrain/" + file);
        if (entry == null)
        {
            return null;
        }

        using var stream = entry.Open();
        using var sha = SHA256.Create();
        return Convert.ToHexString(sha.ComputeHash(stream)).ToLowerInvariant();
    }

    private static bool ReadsScript(IEnumerable<string> paths, string fileName)
    {
        return paths.Any(path => path.EndsWith(fileName, StringComparison.OrdinalIgnoreCase));
    }

    private static string Sha256Hex(string text)
    {
        using var sha = SHA256.Create();
        return Convert.ToHexString(sha.ComputeHash(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
    }

    private static string Line(FormattableString text)
    {
        return FormattableString.Invariant(text);
    }

    private static string Bool(bool value)
    {
        return value ? "true" : "false";
    }

    private sealed class RecordingFileSystem : FileSystem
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

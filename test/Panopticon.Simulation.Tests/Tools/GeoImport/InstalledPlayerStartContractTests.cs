using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using Panopticon.Content.Importing.Units.Materialization;
using Panopticon.Data;
using Panopticon.Data.Map;
using Panopticon.Mods.BuiltIn;
using Panopticon.Scripting;
using Panopticon.Terrain;
using Panopticon.Tests.Data;
using Xunit;
using Xunit.Abstractions;

namespace Panopticon.Tests.Tools.GeoImport;

/// <summary>
/// Reads the installed Generals maps and records the Z of every <c>Player_N_Start</c> waypoint against the
/// terrain height at its position. Observational: the corpus classification is reported, not enforced.
/// Reads only; writes nothing into any map or package.
/// </summary>
public sealed class InstalledPlayerStartContractTests(ITestOutputHelper output)
{
    private const float ZeroTolerance = 0.001f;

    private const float OffsetTolerance = 0.5f;

    private const int MinimumStarts = 10;

    private const int SummaryRowLimit = 30;

    private const string ZeroClassification = "zero";

    private const string OffsetClassification = "offset";

    private const string TerrainLikeClassification = "terrain-like";

    private static readonly Regex PlayerStartName = new(@"^Player_\d+_Start$", RegexOptions.CultureInvariant);

    [GameFact(SageGame.CncGenerals)]
    public void InstalledGeneralsMaps_PlayerStartWaypointsAreTerrainRelative()
    {
        var rows = new List<PlayerStartRow>();
        var mapsScanned = 0;
        var mapsWithStarts = 0;
        var unreadable = 0;

        InstalledFilesTestData.ReadFiles(".map", output, new[] { GameDefinition.FromGame(SageGame.CncGenerals) }, entry =>
        {
            mapsScanned++;
            MapFile mapFile;

            try
            {
                using var entryStream = entry.Open();
                using var mapStream = MapFile.Decompress(entryStream);
                mapFile = MapFile.FromStream(mapStream);
            }
            catch (Exception exception)
            {
                unreadable++;
                output.WriteLine($"{entry.FilePath}: unreadable ({exception.GetType().Name}); skipped.");
                return;
            }

            var starts = mapFile.ObjectsList.Objects
                .Where(mapObject => mapObject.TypeName == Waypoint.ObjectTypeName && PlayerStartName.IsMatch(WaypointName(mapObject)))
                .ToList();

            if (starts.Count == 0)
            {
                return;
            }

            mapsWithStarts++;
            var mapName = Path.GetFileNameWithoutExtension(entry.FilePath);
            var heightMap = new HeightMap(mapFile.HeightMapData);

            foreach (var start in starts)
            {
                var position = start.Position;
                var terrain = heightMap.GetHeight(position.X, position.Y);
                // The runtime reads meters; the contract rows and classification stay in game units, so unscale once here.
                var gameX = (float)UnitConversionPolicy.UnscaleLength(position.X);
                var gameY = (float)UnitConversionPolicy.UnscaleLength(position.Y);
                var gameZ = (float)UnitConversionPolicy.UnscaleLength(position.Z);
                var gameTerrain = (float)UnitConversionPolicy.UnscaleLength(terrain);
                var delta = gameZ - gameTerrain;
                rows.Add(new PlayerStartRow(
                    mapName,
                    WaypointName(start),
                    gameX,
                    gameY,
                    gameZ,
                    gameTerrain,
                    delta,
                    Classify(gameZ, delta)));
            }
        });

        var nonzeroRows = rows.Where(row => row.Classification != ZeroClassification).ToList();
        var zeroCount = rows.Count(row => row.Classification == ZeroClassification);
        var offsetCount = rows.Count(row => row.Classification == OffsetClassification);
        var terrainLikeCount = rows.Count(row => row.Classification == TerrainLikeClassification);
        var nonzeroTerrain = rows.Any(row => Math.Abs(row.Terrain) > ZeroTolerance);
        var minZ = rows.Count == 0 ? 0f : rows.Min(row => row.Z);
        var maxZ = rows.Count == 0 ? 0f : rows.Max(row => row.Z);
        var maxDelta = rows.Count == 0 ? 0f : rows.Max(row => Math.Abs(row.ZMinusTerrain));

        output.WriteLine("Installed Generals player-start contract probe");
        output.WriteLine($"maps scanned: {mapsScanned}");
        output.WriteLine($"maps unreadable: {unreadable}");
        output.WriteLine($"maps with player starts: {mapsWithStarts}");
        output.WriteLine($"starts found: {rows.Count}");
        output.WriteLine($"starts with |Z| <= {ZeroTolerance}: {zeroCount}");
        output.WriteLine($"every start carried Z zero: {(nonzeroRows.Count == 0 ? "yes" : "no")}");
        output.WriteLine($"starts classified offset (|Z - terrain| > {OffsetTolerance}): {offsetCount}");
        output.WriteLine($"starts classified terrain-like (nonzero Z, |Z - terrain| <= {OffsetTolerance}): {terrainLikeCount}");
        output.WriteLine($"min Z: {minZ}; max Z: {maxZ}; max |Z - terrain|: {maxDelta}");

        output.WriteLine($"nonzero rows: {nonzeroRows.Count}");

        foreach (var row in nonzeroRows)
        {
            output.WriteLine($"  {row.Map} | {row.Waypoint} | X {row.X} | Y {row.Y} | Z {row.Z} | terrain {row.Terrain} | Z-terrain {row.ZMinusTerrain} | {row.Classification}");
        }

        output.WriteLine($"first {Math.Min(SummaryRowLimit, rows.Count)} rows:");

        foreach (var row in rows.Take(SummaryRowLimit))
        {
            output.WriteLine($"  {row.Map} | {row.Waypoint} | X {row.X} | Y {row.Y} | Z {row.Z} | terrain {row.Terrain} | Z-terrain {row.ZMinusTerrain} | {row.Classification}");
        }

        var path = Path.Combine(Path.GetTempPath(), "opencode", "installed-player-start-contract.json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, JsonSerializer.Serialize(rows, new JsonSerializerOptions { WriteIndented = true }));
        output.WriteLine($"JSON table: {path}");

        Assert.True(rows.Count >= MinimumStarts, $"Expected at least {MinimumStarts} player starts, found {rows.Count}.");
        Assert.True(nonzeroTerrain, "No player start sits on a nonzero terrain height.");
    }

    private static string WaypointName(MapObject mapObject)
    {
        return mapObject.Properties.TryGetValue("waypointName", out var property) && property.Value is string name
            ? name
            : string.Empty;
    }

    private static string Classify(float z, float delta)
    {
        if (Math.Abs(z) <= ZeroTolerance)
        {
            return ZeroClassification;
        }

        return Math.Abs(delta) > OffsetTolerance ? OffsetClassification : TerrainLikeClassification;
    }

    private sealed record PlayerStartRow(
        string Map,
        string Waypoint,
        float X,
        float Y,
        float Z,
        float Terrain,
        float ZMinusTerrain,
        string Classification);
}

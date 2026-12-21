using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Panopticon.Data;
using Panopticon.Data.Map;
using Panopticon.IO;
using Panopticon.Terrain.Roads;
using Panopticon.Tests.Data;
using Xunit;
using Xunit.Abstractions;

namespace Panopticon.Tests.Terrain.Roads;

/// <summary>
/// Env-gated dump of the final road template order and network order for every
/// available map. Set PANOPTICON_ROAD_ORDER_DUMP to an output file path to run it.
/// Maps come from the installed Generals install (CNC_GENERALS_PATH, falling back to
/// the installation locator) and from the RoadAlignmentTests and RoadTemplateListTests fixtures.
/// Without the variable the test returns immediately.
/// </summary>
public class RoadTemplateListOrderDumpTests
{
    private const string DumpPathVariable = "PANOPTICON_ROAD_ORDER_DUMP";

    private readonly ITestOutputHelper _output;

    public RoadTemplateListOrderDumpTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Fact]
    public void DumpRoadTemplateOrderForAllMaps()
    {
        var dumpPath = Environment.GetEnvironmentVariable(DumpPathVariable);
        if (string.IsNullOrWhiteSpace(dumpPath))
        {
            return;
        }

        var lines = new List<string>();
        var mapCount = 0;
        var mapsWithRoads = 0;
        var mapsWithException = 0;

        foreach (var (label, entry) in EnumerateMaps())
        {
            mapCount++;
            try
            {
                var mapFile = MapFile.FromFileSystemEntry(entry);
                var line = DumpMap(label, mapFile.ObjectsList.Objects, out var hasRoads);
                if (hasRoads)
                {
                    mapsWithRoads++;
                }

                lines.Add(line);
            }
            catch (Exception ex)
            {
                mapsWithException++;
                lines.Add($"{label}: EXCEPTION {ex.GetType().FullName}: {ex.Message}");
            }

            _output.WriteLine($"processed {label}");
        }

        lines.Add($"# maps={mapCount} withRoads={mapsWithRoads} exceptions={mapsWithException}");

        var directory = Path.GetDirectoryName(Path.GetFullPath(dumpPath));
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllLines(dumpPath, lines);
    }

    private static string DumpMap(string label, MapObject[] mapObjects, out bool hasRoads)
    {
        var topology = RoadTopologyLoader.FromMapObjects(mapObjects);
        hasRoads = topology.Edges.Count > 0;

        // Templates in first-appearance order from the edges, followed by derived width-scaled templates.
        var templates = topology.Edges
            .Select(e => e.Template)
            .Concat(topology.DerivedTemplates)
            .Distinct()
            .ToList();

        var indices = new Dictionary<RoadTemplate, int>();
        for (var i = 0; i < templates.Count; i++)
        {
            indices[templates[i]] = i;
        }

        var roadTemplateList = new RoadTemplateList(templates);
        var networks = RoadNetwork.BuildNetworks(topology, roadTemplateList).ToList();

        var names = string.Join(",", templates.Select((t, i) => $"{i}={t.Name}"));
        var order = string.Join(",", roadTemplateList.Select(t => indices[t]));
        var networkOrder = string.Join(",", networks.Select(n => $"{indices[n.Template]}/{n.Segments.Count}"));

        return $"{label}: edges={topology.Edges.Count} templates=[{names}] order=[{order}] networks=[{networkOrder}]";
    }

    private static IEnumerable<(string Label, FileSystemEntry Entry)> EnumerateMaps()
    {
        foreach (var fixtureDirectory in new[] { "RoadAlignmentTests", "RoadTemplateListTests" })
        {
            var root = Path.Combine(FindTestProjectDirectory(), "Terrain", "Roads", fixtureDirectory);
            using var fileSystem = new DiskFileSystem(root);

            foreach (var entry in fileSystem.GetFilesInDirectory("", "*.map", SearchOption.TopDirectoryOnly))
            {
                yield return ($"fixture/{fixtureDirectory}/{entry.FilePath}", entry);
            }
        }

        var installRoot = Environment.GetEnvironmentVariable("CNC_GENERALS_PATH");
        if (string.IsNullOrWhiteSpace(installRoot))
        {
            installRoot = InstalledFilesTestData.GetInstallationDirectory(SageGame.CncGenerals);
        }

        if (!Directory.Exists(installRoot))
        {
            yield break;
        }

        using var generals = new CompositeFileSystem(
            new DiskFileSystem(installRoot),
            new BigFileSystem(installRoot));

        foreach (var entry in generals.GetFilesInDirectory("", "*.map", SearchOption.AllDirectories).ToList())
        {
            yield return ($"generals/{entry.FilePath}", entry);
        }
    }

    private static string FindTestProjectDirectory()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Panopticon.Simulation.Tests.csproj")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate the test project directory from " + AppContext.BaseDirectory);
    }
}

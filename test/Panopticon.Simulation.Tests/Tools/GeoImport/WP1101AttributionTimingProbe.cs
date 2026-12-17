using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Panopticon.Content.Importing.MapSources.Package;
using Panopticon.Simulation.GeneratedBuildings;
using Xunit;

namespace Panopticon.Tests.Tools.GeoImport;

// WP1101 attribution cost: reads a package model and times building the footprint state from it (no game needed).
// Runs only when WP1101_ATTRIBUTION_PACKAGE and WP1101_ATTRIBUTION_OUT are set.
public sealed class WP1101AttributionTimingProbe
{
    private const int Runs = 5;

    [Fact]
    public void AttributionTiming()
    {
        var package = Environment.GetEnvironmentVariable("WP1101_ATTRIBUTION_PACKAGE")?.Trim();
        var output = Environment.GetEnvironmentVariable("WP1101_ATTRIBUTION_OUT")?.Trim();
        if (string.IsNullOrWhiteSpace(package) || string.IsNullOrWhiteSpace(output))
        {
            return;
        }

        Assert.False(File.Exists(output), $"Refusing to overwrite {output}.");

        var lines = new string[Runs];
        for (var i = 0; i < Runs; i++)
        {
            var start = Stopwatch.GetTimestamp();
            var model = new PackageReader(package).Read();
            var readMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;

            var attributeStart = Stopwatch.GetTimestamp();
            var footprints = GeneratedBuildingFootprints.TryCreate(model, model.Buildings!.Buildings);
            var attributeMs = Stopwatch.GetElapsedTime(attributeStart).TotalMilliseconds;

            Assert.NotNull(footprints);
            lines[i] = $"run {i + 1}: read {readMs:F1} ms, attribute {attributeMs:F2} ms, claimed cells {model.Buildings!.Buildings.Sum(b => b.ClaimedCells!.Count)}";
        }

        File.WriteAllLines(output, lines);
    }
}

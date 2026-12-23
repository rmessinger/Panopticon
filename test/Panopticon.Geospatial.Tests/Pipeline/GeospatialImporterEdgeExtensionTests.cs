#nullable enable

using System;
using System.IO;
using System.Linq;
using System.Threading;
using Panopticon.Geospatial;
using Panopticon.Geospatial.Pipeline;
using Panopticon.Geospatial.Pipeline.GenerationPlanning;
using Xunit;

namespace Panopticon.Geospatial.Tests.Pipeline;

/// <summary>
/// The edge-extension opt-in through the real importer. The fixture has no building candidates,
/// so opting in keeps every edge in place and emits only the four GEO-EXT-001 lines.
/// </summary>
public class GeospatialImporterEdgeExtensionTests
{
    [Fact]
    public void OptIn_EmitsTheFourEdgeDiagnosticsInTheResult()
    {
        using var project = ImportProjectFixture.Create();

        var result = GeospatialImporter.Run(
            project.ManifestPath,
            project.OutputPath("opt-in"),
            new GeoImportOptions(edgeExtension: new EdgeExtensionOptions()),
            CancellationToken.None);

        Assert.True(result.Success);
        var edges = result.Diagnostics.Where(static diagnostic => diagnostic.Code.StartsWith("GEO-EXT-", StringComparison.Ordinal)).ToArray();
        Assert.Equal(4, edges.Length);
        Assert.All(edges, static diagnostic => Assert.Equal(GeoSeverity.Info, diagnostic.Severity));
        Assert.Equal(
            [
                "Edge extension W: steps=0; meters=0; capped=false.",
                "Edge extension E: steps=0; meters=0; capped=false.",
                "Edge extension S: steps=0; meters=0; capped=false.",
                "Edge extension N: steps=0; meters=0; capped=false.",
            ],
            edges.Select(static diagnostic => diagnostic.Message));
    }

    [Fact]
    public void Default_EmitsNoEdgeDiagnosticsAndPublishesStableBytes()
    {
        using var project = ImportProjectFixture.Create();

        var first = GeospatialImporter.Run(project.ManifestPath, project.OutputPath("first"), new GeoImportOptions(), CancellationToken.None);
        var second = GeospatialImporter.Run(project.ManifestPath, project.OutputPath("second"), new GeoImportOptions(), CancellationToken.None);

        Assert.True(first.Success);
        Assert.True(second.Success);
        Assert.DoesNotContain(first.Diagnostics, static diagnostic => diagnostic.Code.StartsWith("GEO-EXT-", StringComparison.Ordinal));
        Assert.DoesNotContain(second.Diagnostics, static diagnostic => diagnostic.Code.StartsWith("GEO-EXT-", StringComparison.Ordinal));
        Assert.Equal(
            File.ReadAllBytes(Path.Combine(project.OutputPath("first"), "payload.json")),
            File.ReadAllBytes(Path.Combine(project.OutputPath("second"), "payload.json")));
    }
}

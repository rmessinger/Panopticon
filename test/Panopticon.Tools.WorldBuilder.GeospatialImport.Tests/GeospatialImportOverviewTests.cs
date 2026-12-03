using Panopticon.Tools.WorldBuilder.Core;
using Panopticon.Tools.WorldBuilder.GeospatialImport;

namespace Panopticon.Tests.Tools.WorldBuilder.GeospatialImport;

/// <summary>
/// Headless overview tests for the imported candidate: lattice sizing, terrain content,
/// retained-imagery mosaic, determinism, and the ordinary-open retained path.
/// No Avalonia; the dialog only wraps the pixels in bitmaps.
/// </summary>
[Collection(WorldBuilderGeospatialImportSerialCollection.Name)]
public sealed class GeospatialImportOverviewTests : IDisposable
{
    private readonly GeneratedImportProjectFixture _fixture = GeneratedImportProjectFixture.Create();

    private readonly string _scratchRoot = Path.Combine(
        Path.GetTempPath(),
        "wb-geospatial-import-tests",
        "GeospatialImportOverviewTests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try
        {
            Directory.Delete(_scratchRoot, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }

        _fixture.Dispose();
    }

    [Fact]
    public void FromDocument_ImportedDocument_MatchesLatticeAndCarriesImagery()
    {
        var document = ImportDocument();

        var overview = GeospatialImportOverview.FromDocument(document);

        Assert.Equal(257, overview.Width);
        Assert.Equal(257, overview.Height);
        Assert.Equal(overview.Width * overview.Height * 4, overview.TerrainRgba.Length);
        Assert.Contains(overview.TerrainRgba, channel => channel != overview.TerrainRgba[0]);
        Assert.NotNull(overview.ImageryRgba);
        Assert.Equal(overview.Width, overview.ImageryWidth);
        Assert.Equal(overview.Height, overview.ImageryHeight);
        Assert.Equal(overview.ImageryWidth * overview.ImageryHeight * 4, overview.ImageryRgba!.Length);
        Assert.Contains(overview.ImageryRgba, channel => channel != overview.ImageryRgba[0]);

        // The fixture plane rises toward the north-east; with row 0 = north the first row
        // must read brighter than the last.
        Assert.True(
            RowBrightness(overview.TerrainRgba, overview.Width, 0)
            > RowBrightness(overview.TerrainRgba, overview.Width, overview.Height - 1),
            "row 0 must be the north edge, where the fixture plane is highest");
    }

    private static double RowBrightness(byte[] rgba, int width, int row)
    {
        double sum = 0;
        for (var x = 0; x < width; x++)
        {
            var offset = ((row * width) + x) * 4;
            sum += rgba[offset] + rgba[offset + 1] + rgba[offset + 2];
        }

        return sum / width;
    }

    [Fact]
    public void FromDocument_MaxWidth128_SamplesToSquareOverview()
    {
        var document = ImportDocument();

        var overview = GeospatialImportOverview.FromDocument(document, 128);

        Assert.Equal(128, overview.Width);
        Assert.Equal(128, overview.Height);
        Assert.Equal(128 * 128 * 4, overview.TerrainRgba.Length);
        Assert.NotNull(overview.ImageryRgba);
        Assert.Equal(128, overview.ImageryWidth);
        Assert.Equal(128, overview.ImageryHeight);
    }

    [Fact]
    public void FromDocument_RepeatedCalls_ProduceIdenticalBuffers()
    {
        var document = ImportDocument();

        var first = GeospatialImportOverview.FromDocument(document);
        var second = GeospatialImportOverview.FromDocument(document);

        Assert.Equal(first.Width, second.Width);
        Assert.Equal(first.Height, second.Height);
        Assert.Equal(first.TerrainRgba, second.TerrainRgba);
        Assert.Equal(first.ImageryRgba, second.ImageryRgba);
    }

    [Fact]
    public void FromDocument_OrdinaryPackageOpen_YieldsTerrainAndImagery()
    {
        var imported = ImportDocument();
        var saved = Path.Combine(_scratchRoot, "saved-package");
        imported.SaveAsPackage(saved);

        var ordinary = EditorMap.OpenPackage(saved);
        Assert.True(ordinary.PackageContext?.Generated is not null);

        var overview = GeospatialImportOverview.FromDocument(ordinary);

        Assert.Equal(257, overview.Width);
        Assert.Equal(257, overview.Height);
        Assert.Contains(overview.TerrainRgba, channel => channel != overview.TerrainRgba[0]);
        Assert.NotNull(overview.ImageryRgba);
        Assert.Equal(overview.Width, overview.ImageryWidth);
        Assert.Equal(overview.Height, overview.ImageryHeight);
        Assert.Equal(overview.ImageryWidth * overview.ImageryHeight * 4, overview.ImageryRgba!.Length);
        Assert.Contains(overview.ImageryRgba, channel => channel != overview.ImageryRgba[0]);
    }

    [Fact]
    public void FromDocument_InvalidArguments_Throw()
    {
        var document = ImportDocument();

        Assert.Throws<ArgumentNullException>(() => GeospatialImportOverview.FromDocument(null!));
        Assert.Throws<ArgumentOutOfRangeException>(() => GeospatialImportOverview.FromDocument(document, 15));
    }

    private EditorMap ImportDocument()
    {
        var result = WorldBuilderGeospatialImporter.Run(new(_fixture.ManifestPath, "WbImport", TestTextureMap.Default));
        Assert.True(
            result.Success,
            string.Join(Environment.NewLine, result.Diagnostics.Select(diagnostic => diagnostic.ToString())));

        return result.Document!;
    }
}

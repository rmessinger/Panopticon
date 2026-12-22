#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using Panopticon.Content.Importing.Maps;
using Panopticon.Content.Importing.MapSources;
using Panopticon.Data.Map;
using Xunit;

namespace Panopticon.Tests.Content.Importing.MapSources;

/// <summary>
/// WP1267: loading a generated map runs MapInterchangeValidator over the model once at the runtime
/// boundary; the package reader contributes the second of the two allowed passes. The observation
/// rides on the model itself: TerrainLayout.Chunks.Count is read exactly once per validation pass
/// (ValidateChunkInventory) and never by runtime materialization, so a counting list swapped into
/// the model counts validation passes only, not materialization reads.
/// </summary>
public sealed class RuntimeBoundaryValidationTests
{
    [Fact]
    public void GeneratedMapLoadBoundaryValidatesTheInterchangeOnce()
    {
        var baseModel = BuildSingleChunkModel();
        var counted = new CountedChunkList(baseModel.Layout.Chunks);
        var model = baseModel with { Layout = baseModel.Layout with { Chunks = counted } };

        // Exactly the calls Game.LoadMap's package branch makes after reader.Read().
        var validated = ValidatedMapInterchange.Create(model);
        var mapFile = MapFile.FromInterchange(validated);
        var objects = RuntimeBridge.MaterializeMapObjects(validated);
        var hasFeed = RuntimeBridge.TryGetMaskFeed(validated, out _);

        Assert.NotNull(mapFile);
        Assert.True(objects.Length == 0, $"Expected no placed objects; got {objects.Length}.");
        Assert.False(hasFeed);

        Assert.True(counted.CountReads == 1, $"Expected 1 validation pass at the runtime boundary; saw {counted.CountReads}.");
        Assert.True(counted.Enumerations >= 3, $"Expected the heights, mask feed, and validator chunk reads; saw {counted.Enumerations} enumerations.");
    }

    [Fact]
    public void InvalidModelsAreRejectedWithIdenticalDiagnosticsThroughEveryEntryPoint()
    {
        var invalid = WithCoreSample(BuildSingleChunkModel(), 10, 10, float.NaN);

        var reference = MapInterchangeValidator.Validate(invalid);
        Assert.Equal([MapInterchangeDiagnostic.HeightFinite], reference.Select(d => d.Code).Distinct().ToArray());

        bool[,]? feed = null;

        AssertRejects("ValidatedMapInterchange.Create", reference, () => ValidatedMapInterchange.Create(invalid));
        AssertRejects("MapFile.FromInterchange", reference, () => MapFile.FromInterchange(invalid));
        AssertRejects("MaterializeHeightMapData", reference, () => RuntimeBridge.MaterializeHeightMapData(invalid));
        AssertRejects("MaterializeMapObjects", reference, () => RuntimeBridge.MaterializeMapObjects(invalid));
        AssertRejects("MaterializeBlendTileData", reference, () => RuntimeBridge.MaterializeBlendTileData(invalid));
        AssertRejects("MaterializeGlobalLighting", reference, () => RuntimeBridge.MaterializeGlobalLighting(invalid));
        AssertRejects("MaterializeNamedCameras", reference, () => RuntimeBridge.MaterializeNamedCameras(invalid));
        AssertRejects("MaterializeStandingWaterAreas", reference, () => RuntimeBridge.MaterializeStandingWaterAreas(invalid));
        AssertRejects("MaterializeStandingWaveAreas", reference, () => RuntimeBridge.MaterializeStandingWaveAreas(invalid));
        AssertRejects("MaterializeRiverAreas", reference, () => RuntimeBridge.MaterializeRiverAreas(invalid));
        AssertRejects("MaterializeGlobalWaterSettings", reference, () => RuntimeBridge.MaterializeGlobalWaterSettings(invalid));
        AssertRejects("MaterializePolygonTriggers", reference, () => RuntimeBridge.MaterializePolygonTriggers(invalid));
        AssertRejects("MaterializeWaypointsList", reference, () => RuntimeBridge.MaterializeWaypointsList(invalid));

        // The out value stays unwritten when the rejection happens first.
        AssertRejects("TryGetMaskFeed", reference, () => RuntimeBridge.TryGetMaskFeed(invalid, out feed));
        Assert.Null(feed);
    }

    private static void AssertRejects(string entryPoint, IReadOnlyList<MapInterchangeDiagnostic> expected, Action call)
    {
        var exception = Assert.Throws<MapImportException>(call);

        Assert.True(
            expected.SequenceEqual(exception.Diagnostics),
            $"{entryPoint} rejected with different diagnostics: [{string.Join("; ", exception.Diagnostics.Select(d => d.Code))}] " +
            $"instead of [{string.Join("; ", expected.Select(d => d.Code))}].");
    }

    private static MapInterchange BuildSingleChunkModel()
    {
        const int latticeSize = 129;
        const int storedWidth = MapChunkGeometry.StoredPointsPerAxis;
        const float legacyVerticalScale = 0.625f;

        var heights = new float[storedWidth * storedWidth];

        for (var row = 0; row < storedWidth; row++)
        {
            for (var column = 0; column < storedWidth; column++)
            {
                heights[(row * storedWidth) + column] = LatticeElevation(column - 1, row - 1) * legacyVerticalScale;
            }
        }

        var chunk = new Chunk(
            new ChunkKey(0, 0),
            new HeightLayer(heights),
            null,
            null,
            null);

        var layout = new TerrainLayout(
            new MapQuantity(10, MapQuantityUnit.GameUnit, MapQuantityFrame.MapLocalXy),
            latticeSize,
            latticeSize,
            1,
            1,
            0,
            null!, // Legacy sources carry no geospatial transform; absence is recorded as null.
            MapNodataPolicy.Fail,
            3,
            (uint)(latticeSize * latticeSize),
            [new MapTerrainBorder(0, 0, (uint)(latticeSize - 1), (uint)(latticeSize - 1))],
            [chunk]);

        return new MapInterchange(
            MapInterchange.CurrentSchemaVersion,
            new MapIdentity("synthetic", MapSourceKind.Generated, null),
            layout,
            new BlendModel([]),
            null,
            null,
            new Provenance(null, [], []),
            new ImportReport([], [], 0, 0, []),
            []); // No retained sections: FromInterchange synthesizes the skirmish defaults.
    }

    private static int LatticeElevation(int x, int y) => (((x + 2) * 7) + ((y + 2) * 13)) % 100;

    private static MapInterchange WithCoreSample(MapInterchange model, int storedRow, int storedColumn, float value)
    {
        var chunk = model.Layout.Chunks.Single();
        var samples = chunk.Heights.Samples.ToArray();
        samples[(storedRow * MapChunkGeometry.StoredPointsPerAxis) + storedColumn] = value;

        return model with { Layout = model.Layout with { Chunks = [chunk with { Heights = new HeightLayer(samples) }] } };
    }

    private sealed class CountedChunkList(IReadOnlyList<Chunk> inner) : IReadOnlyList<Chunk>
    {
        public int CountReads { get; private set; }

        public int Enumerations { get; private set; }

        public int Count
        {
            get
            {
                CountReads++;
                return inner.Count;
            }
        }

        public Chunk this[int index] => inner[index];

        public IEnumerator<Chunk> GetEnumerator()
        {
            Enumerations++;
            return inner.GetEnumerator();
        }

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }
}

using Panopticon.Geospatial.Payload.Models;

namespace Panopticon.Tools.WorldBuilder.GeospatialImport;

/// <summary>Display-shaped sampling counters of one payload raster sampling stage.</summary>
public sealed record GeospatialImportSamplingSummary
{
    internal static GeospatialImportSamplingSummary Empty { get; } = new(0, 0, 0, 0, 0);

    private GeospatialImportSamplingSummary(
        long sampleCount,
        long failedSampleCount,
        long noDataFillCount,
        long outsideFillCount,
        long chunkCount)
    {
        SampleCount = sampleCount;
        FailedSampleCount = failedSampleCount;
        NoDataFillCount = noDataFillCount;
        OutsideFillCount = outsideFillCount;
        ChunkCount = chunkCount;
    }

    public long SampleCount { get; }

    public long FailedSampleCount { get; }

    public long NoDataFillCount { get; }

    public long OutsideFillCount { get; }

    public long ChunkCount { get; }

    public static GeospatialImportSamplingSummary FromPayload(PayloadSamplingSummary sampling, long chunkCount)
    {
        ArgumentNullException.ThrowIfNull(sampling);

        return new GeospatialImportSamplingSummary(
            sampling.SampleCount,
            sampling.FailedSampleCount,
            sampling.NoDataFillCount,
            sampling.OutsideFillCount,
            chunkCount);
    }
}

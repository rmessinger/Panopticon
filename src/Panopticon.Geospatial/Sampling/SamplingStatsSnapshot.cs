using Panopticon.Geospatial.Interchange;

namespace Panopticon.Geospatial.Sampling;

public sealed record SamplingStatsSnapshot(
    long SampleCount,
    long FailedSampleCount,
    long NoDataFillCount,
    long OutsideFillCount,
    long[] KernelCounts,
    ProjectedBounds? AffectedBounds,
    SamplingObservedRange? SourceGsdX,
    SamplingObservedRange? SourceGsdY,
    SamplingObservedRange? OutputSpacingX,
    SamplingObservedRange? OutputSpacingY,
    SamplingObservedRange? GsdRatioX,
    SamplingObservedRange? GsdRatioY);

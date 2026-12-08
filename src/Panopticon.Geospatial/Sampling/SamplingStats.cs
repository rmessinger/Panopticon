using System;

namespace Panopticon.Geospatial.Sampling;

/// <summary>
/// Report accumulator for sampling. The sampler records each result; fills and failures
/// are counted, and every result carrying a <see cref="KernelSelection"/> contributes a
/// bounded kernel count plus the finite min and max of each observed GSD, spacing, and
/// ratio value, failed samples included; non-finite observations are skipped.
/// </summary>
public sealed class SamplingStats
{
    private readonly long[] _kernelCounts = new long[Enum.GetValues<SampleKernel>().Length];

    private double _minSourceGsdX = double.PositiveInfinity;
    private double _maxSourceGsdX = double.NegativeInfinity;
    private double _minSourceGsdY = double.PositiveInfinity;
    private double _maxSourceGsdY = double.NegativeInfinity;
    private double _minOutputSpacingX = double.PositiveInfinity;
    private double _maxOutputSpacingX = double.NegativeInfinity;
    private double _minOutputSpacingY = double.PositiveInfinity;
    private double _maxOutputSpacingY = double.NegativeInfinity;
    private double _minGsdRatioX = double.PositiveInfinity;
    private double _maxGsdRatioX = double.NegativeInfinity;
    private double _minGsdRatioY = double.PositiveInfinity;
    private double _maxGsdRatioY = double.NegativeInfinity;

    public long SampleCount { get; private set; }

    public long FailedSampleCount { get; private set; }

    /// <summary>Total in-raster no-data fill events.</summary>
    public long NoDataFillCount { get; private set; }

    /// <summary>Total outside-coverage fill events.</summary>
    public long OutsideFillCount { get; private set; }

    public ProjectedBounds? AffectedBounds { get; private set; }

    public void Record(RasterSampleResult result, SampleFootprint footprint)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(footprint);

        SampleCount++;
        NoDataFillCount += result.NoDataFills;
        OutsideFillCount += result.OutsideFills;

        if (result.Status == SampleStatus.Failed)
        {
            FailedSampleCount++;
        }

        if (result.NoDataFills > 0 || result.OutsideFills > 0)
        {
            AffectedBounds = AffectedBounds?.Union(footprint.Bounds) ?? footprint.Bounds;
        }

        if (result.Selection is { } selection)
        {
            RecordSelection(selection);
        }
    }

    public void Merge(SamplingStats other)
    {
        ArgumentNullException.ThrowIfNull(other);
        SampleCount += other.SampleCount;
        FailedSampleCount += other.FailedSampleCount;
        NoDataFillCount += other.NoDataFillCount;
        OutsideFillCount += other.OutsideFillCount;
        AffectedBounds = AffectedBounds is { } bounds
            ? other.AffectedBounds is { } otherBounds ? bounds.Union(otherBounds) : bounds
            : other.AffectedBounds;

        for (var i = 0; i < _kernelCounts.Length; i++)
        {
            _kernelCounts[i] += other._kernelCounts[i];
        }

        MergeRange(other._minSourceGsdX, other._maxSourceGsdX, ref _minSourceGsdX, ref _maxSourceGsdX);
        MergeRange(other._minSourceGsdY, other._maxSourceGsdY, ref _minSourceGsdY, ref _maxSourceGsdY);
        MergeRange(other._minOutputSpacingX, other._maxOutputSpacingX, ref _minOutputSpacingX, ref _maxOutputSpacingX);
        MergeRange(other._minOutputSpacingY, other._maxOutputSpacingY, ref _minOutputSpacingY, ref _maxOutputSpacingY);
        MergeRange(other._minGsdRatioX, other._maxGsdRatioX, ref _minGsdRatioX, ref _maxGsdRatioX);
        MergeRange(other._minGsdRatioY, other._maxGsdRatioY, ref _minGsdRatioY, ref _maxGsdRatioY);
    }

    public SamplingStatsSnapshot Snapshot()
    {
        return new SamplingStatsSnapshot(
            SampleCount,
            FailedSampleCount,
            NoDataFillCount,
            OutsideFillCount,
            (long[])_kernelCounts.Clone(),
            AffectedBounds,
            Range(_minSourceGsdX, _maxSourceGsdX),
            Range(_minSourceGsdY, _maxSourceGsdY),
            Range(_minOutputSpacingX, _maxOutputSpacingX),
            Range(_minOutputSpacingY, _maxOutputSpacingY),
            Range(_minGsdRatioX, _maxGsdRatioX),
            Range(_minGsdRatioY, _maxGsdRatioY));
    }

    public void Merge(SamplingStatsSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        SampleCount += snapshot.SampleCount;
        FailedSampleCount += snapshot.FailedSampleCount;
        NoDataFillCount += snapshot.NoDataFillCount;
        OutsideFillCount += snapshot.OutsideFillCount;
        AffectedBounds = AffectedBounds is { } bounds
            ? snapshot.AffectedBounds is { } otherBounds ? bounds.Union(otherBounds) : bounds
            : snapshot.AffectedBounds;

        for (var i = 0; i < _kernelCounts.Length; i++)
        {
            _kernelCounts[i] += snapshot.KernelCounts[i];
        }

        MergeRange(snapshot.SourceGsdX, ref _minSourceGsdX, ref _maxSourceGsdX);
        MergeRange(snapshot.SourceGsdY, ref _minSourceGsdY, ref _maxSourceGsdY);
        MergeRange(snapshot.OutputSpacingX, ref _minOutputSpacingX, ref _maxOutputSpacingX);
        MergeRange(snapshot.OutputSpacingY, ref _minOutputSpacingY, ref _maxOutputSpacingY);
        MergeRange(snapshot.GsdRatioX, ref _minGsdRatioX, ref _maxGsdRatioX);
        MergeRange(snapshot.GsdRatioY, ref _minGsdRatioY, ref _maxGsdRatioY);
    }

    /// <summary>Samples recorded so far that selected the given kernel.</summary>
    public long GetKernelSampleCount(SampleKernel kernel)
    {
        if (!Enum.IsDefined(kernel))
        {
            throw new ArgumentOutOfRangeException(nameof(kernel), kernel, "Undefined kernel.");
        }

        return _kernelCounts[(int)kernel];
    }

    /// <summary>Observed source GSD range on the X axis; false before the first finite observation.</summary>
    public bool TryGetObservedSourceGsdXMeters(out double min, out double max) =>
        TryGetRange(_minSourceGsdX, _maxSourceGsdX, out min, out max);

    /// <summary>Observed source GSD range on the Y axis; false before the first finite observation.</summary>
    public bool TryGetObservedSourceGsdYMeters(out double min, out double max) =>
        TryGetRange(_minSourceGsdY, _maxSourceGsdY, out min, out max);

    /// <summary>Observed output-spacing range on the X axis; false before the first finite observation.</summary>
    public bool TryGetObservedOutputSpacingXMeters(out double min, out double max) =>
        TryGetRange(_minOutputSpacingX, _maxOutputSpacingX, out min, out max);

    /// <summary>Observed output-spacing range on the Y axis; false before the first finite observation.</summary>
    public bool TryGetObservedOutputSpacingYMeters(out double min, out double max) =>
        TryGetRange(_minOutputSpacingY, _maxOutputSpacingY, out min, out max);

    /// <summary>Observed GSD-ratio range on the X axis; false before the first finite observation.</summary>
    public bool TryGetObservedGsdRatioX(out double min, out double max) =>
        TryGetRange(_minGsdRatioX, _maxGsdRatioX, out min, out max);

    /// <summary>Observed GSD-ratio range on the Y axis; false before the first finite observation.</summary>
    public bool TryGetObservedGsdRatioY(out double min, out double max) =>
        TryGetRange(_minGsdRatioY, _maxGsdRatioY, out min, out max);

    private void RecordSelection(KernelSelection selection)
    {
        if (!Enum.IsDefined(selection.Kernel))
        {
            throw new ArgumentOutOfRangeException(nameof(selection), selection.Kernel, "Undefined kernel.");
        }

        _kernelCounts[(int)selection.Kernel]++;
        Observe(selection.SourceGsdXMeters, ref _minSourceGsdX, ref _maxSourceGsdX);
        Observe(selection.SourceGsdYMeters, ref _minSourceGsdY, ref _maxSourceGsdY);
        Observe(selection.OutputSpacingXMeters, ref _minOutputSpacingX, ref _maxOutputSpacingX);
        Observe(selection.OutputSpacingYMeters, ref _minOutputSpacingY, ref _maxOutputSpacingY);
        Observe(selection.GsdRatioX, ref _minGsdRatioX, ref _maxGsdRatioX);
        Observe(selection.GsdRatioY, ref _minGsdRatioY, ref _maxGsdRatioY);
    }

    private static void Observe(double value, ref double min, ref double max)
    {
        if (!double.IsFinite(value))
        {
            return;
        }

        if (value < min)
        {
            min = value;
        }

        if (value > max)
        {
            max = value;
        }
    }

    private static bool TryGetRange(double min, double max, out double minResult, out double maxResult)
    {
        if (!double.IsFinite(min) || !double.IsFinite(max))
        {
            minResult = 0d;
            maxResult = 0d;
            return false;
        }

        minResult = min;
        maxResult = max;
        return true;
    }

    private static void MergeRange(double otherMin, double otherMax, ref double min, ref double max)
    {
        min = Math.Min(min, otherMin);
        max = Math.Max(max, otherMax);
    }

    private static SamplingObservedRange? Range(double min, double max)
    {
        return double.IsFinite(min) && double.IsFinite(max) ? new SamplingObservedRange(min, max) : null;
    }

    private static void MergeRange(SamplingObservedRange? range, ref double min, ref double max)
    {
        if (range is { } observed)
        {
            MergeRange(observed.Min, observed.Max, ref min, ref max);
        }
    }
}

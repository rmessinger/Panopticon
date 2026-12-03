using System;
using System.Threading;
using Panopticon.Tools.WorldBuilder.GeospatialImport;

namespace Panopticon.Benchmarks.Simulation;

/// <summary>
/// Import seam for the B4b consumer benchmark: runs one synchronous end-to-end import per
/// repeat, delivering stage starts and the single terminal notification inline through
/// <see cref="IProgress{T}.Report"/> on the calling thread.
/// </summary>
public interface IB4bImportRuntime
{
    /// <summary>
    /// Runs one import synchronously and returns its result unchanged.
    /// </summary>
    WorldBuilderGeospatialImportResult Run(
        WorldBuilderGeospatialImportOptions options,
        CancellationToken cancellationToken,
        IProgress<GeospatialImportProgress> progress);
}

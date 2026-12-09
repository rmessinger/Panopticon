using System;
using System.Threading;
using Panopticon.Tools.WorldBuilder.GeospatialImport;

namespace Panopticon.Benchmarks.Simulation;

/// <summary>
/// Install-free <see cref="IB4bImportRuntime"/> over the static WorldBuilder geospatial importer.
/// </summary>
public sealed class B4bWorldBuilderImportRuntime : IB4bImportRuntime
{
    /// <summary>
    /// Calls <see cref="WorldBuilderGeospatialImporter"/> synchronously and returns its result unchanged.
    /// </summary>
    public WorldBuilderGeospatialImportResult Run(
        WorldBuilderGeospatialImportOptions options,
        CancellationToken cancellationToken,
        IProgress<GeospatialImportProgress> progress)
    {
        return WorldBuilderGeospatialImporter.Run(options, cancellationToken, progress);
    }
}

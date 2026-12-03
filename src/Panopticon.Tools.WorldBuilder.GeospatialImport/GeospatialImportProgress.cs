namespace Panopticon.Tools.WorldBuilder.GeospatialImport;

/// <summary>
/// One import progress notification. <see cref="GeospatialImportProgressKind.StageStarted"/>
/// carries the starting stage; <see cref="GeospatialImportProgressKind.Completed"/> carries
/// null; <see cref="GeospatialImportProgressKind.Cancelled"/> carries the stage where
/// cancellation was observed (null when observed before the first stage). Notifications are
/// posted synchronously through <see cref="System.IProgress{T}.Report"/> in this order, but
/// delivery to the consumer depends on the <see cref="System.IProgress{T}"/> implementation
/// (<see cref="System.Progress{T}"/> posts to its captured context and may lag); cancellation
/// is cooperative and takes effect at the documented checks, not instantly.
/// </summary>
public sealed record GeospatialImportProgress(GeospatialImportProgressStage? Stage, GeospatialImportProgressKind Kind);

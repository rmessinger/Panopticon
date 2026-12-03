namespace Panopticon.Geospatial.Pipeline;

/// <summary>
/// Importer stage-start notifications, posted synchronously through
/// <see cref="System.IProgress{T}.Report"/> before the stage's work begins. Delivery to
/// the consumer depends on the <see cref="System.IProgress{T}"/> implementation: a
/// <see cref="System.Progress{T}"/> posts to its captured context, so consumption can
/// lag or reorder relative to the caller. Cancellation is cooperative and takes effect
/// at the token checks that follow a notification or inside the chunk loop.
/// </summary>
public enum GeoImportProgress
{
    ReadSources,

    GenerateChunks,

    WritePayload,
}

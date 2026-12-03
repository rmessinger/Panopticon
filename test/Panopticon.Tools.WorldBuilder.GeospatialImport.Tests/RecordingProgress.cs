using Panopticon.Tools.WorldBuilder.GeospatialImport;

namespace Panopticon.Tests.Tools.WorldBuilder.GeospatialImport;

/// <summary>
/// Records every import notification in order. The optional hook runs synchronously
/// inside Report after recording, so tests cancel the token or probe the file system
/// at an exact notification without timing.
/// </summary>
internal sealed class RecordingProgress(Action<GeospatialImportProgress>? onReport = null) : IProgress<GeospatialImportProgress>
{
    public List<GeospatialImportProgress> Notifications { get; } = [];

    public void Report(GeospatialImportProgress value)
    {
        Notifications.Add(value);
        onReport?.Invoke(value);
    }
}

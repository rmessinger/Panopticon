namespace Panopticon.Tools.WorldBuilder.GeospatialImport;

/// <summary>
/// Lifecycle of one staged WorldBuilder geospatial import. <see cref="Previewing"/> means a
/// candidate document exists and nothing has touched any active document: the session never
/// takes an active document, and the candidate is only handed over by
/// <see cref="WorldBuilderGeospatialImportSession.Accept"/>.
/// </summary>
public enum GeospatialImportSessionState
{
    Idle,

    Running,

    Previewing,

    Accepted,

    Discarded,

    Cancelled,

    Failed,

    Closed,
}

using Panopticon.Geospatial;
using Panopticon.Geospatial.Generation;
using Panopticon.Geospatial.Payload;
using Panopticon.Geospatial.Payload.Models;

namespace Panopticon.Tests.Tools.WorldBuilder.GeospatialImport;

/// <summary>
/// Wraps a payload reader and cancels the source before forwarding the Nth ReadTerrain
/// call, so a test cancels inside the converter's chunk loop at a deterministic seam.
/// </summary>
internal sealed class CancellingPayloadReader(
    IGeneratedMapPayloadReader inner,
    CancellationTokenSource cancellationSource,
    int cancelOnReadTerrainCall) : IGeneratedMapPayloadReader
{
    private int _readTerrainCalls;

    public GeneratedMapPayloadMetadata Metadata => inner.Metadata;

    public GeneratedMapPayloadReport Report => inner.Report;

    public TerrainChunk? ReadTerrain(int chunkX, int chunkY, GeoDiagnosticBag diagnostics, CancellationToken cancellationToken = default)
    {
        CountAndCancel();
        return inner.ReadTerrain(chunkX, chunkY, diagnostics, cancellationToken);
    }

    public MaterialChunk? ReadMaterial(int chunkX, int chunkY, GeoDiagnosticBag diagnostics, CancellationToken cancellationToken = default) =>
        inner.ReadMaterial(chunkX, chunkY, diagnostics, cancellationToken);

    public TerrainMaskChunk? ReadMask(int chunkX, int chunkY, GeoDiagnosticBag diagnostics, CancellationToken cancellationToken = default) =>
        inner.ReadMask(chunkX, chunkY, diagnostics, cancellationToken);

    public ImageryChunk? ReadImagery(int chunkX, int chunkY, GeoDiagnosticBag diagnostics, CancellationToken cancellationToken = default) =>
        inner.ReadImagery(chunkX, chunkY, diagnostics, cancellationToken);

    public bool TrySampleHeight(double gameX, double gameY, out double gameZ, GeoDiagnosticBag diagnostics, CancellationToken cancellationToken = default) =>
        inner.TrySampleHeight(gameX, gameY, out gameZ, diagnostics, cancellationToken);

    public bool TrySampleImagery(double gameX, double gameY, out RgbaValue value, GeoDiagnosticBag diagnostics, CancellationToken cancellationToken = default) =>
        inner.TrySampleImagery(gameX, gameY, out value, diagnostics, cancellationToken);

    public void Dispose()
    {
        inner.Dispose();
    }

    private void CountAndCancel()
    {
        _readTerrainCalls++;

        if (_readTerrainCalls == cancelOnReadTerrainCall)
        {
            cancellationSource.Cancel();
        }
    }
}

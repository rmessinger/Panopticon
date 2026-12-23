using Xunit;

namespace Panopticon.Tests.Tools.GeoImport;

/// <summary>
/// WP1249 installed proof of the overlay fill gates (per-lot fill and local 16 by 16 block fill) on the
/// paved-off and paved-on packages. Opt-in: <see cref="SedanOverlayFillProofFactAttribute"/>.
/// </summary>
[Collection("SerialGameTests")]
public sealed class SedanOverlayFillProofTests
{
    [SedanOverlayFillProofFact(SageGame.CncGenerals)]
    [Trait("Category", "Interactive")]
    public void InstalledOverlayFillProof_EveryLotAndLocalBlockIsFilled()
    {
        SedanPavedAreasProofFlow.RunOverlayFillProof();
    }
}

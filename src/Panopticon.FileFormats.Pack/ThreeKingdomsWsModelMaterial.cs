#nullable enable
namespace Panopticon.FileFormats.Pack;

/// <summary>Material reference from a THREE KINGDOMS wsmodel.</summary>
public sealed record ThreeKingdomsWsModelMaterial(
    int PartIndex,
    int LodIndex,
    string Path);

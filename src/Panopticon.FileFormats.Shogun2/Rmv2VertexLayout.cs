#nullable enable

namespace Panopticon.FileFormats.Shogun2;

/// <summary>
/// Vertex layouts recognised by <see cref="Rmv2Mesh.ResolveLayout"/>. Offsets per layout: deep dive
/// section 3, "Vertex stride". <see cref="Unknown"/> covers strides and ids the census did not measure.
/// </summary>
public enum Rmv2VertexLayout
{
    Unknown,
    Half12,
    Half16,
    Half28Flags,
    Half32,
    Half40,
    Float44,
    Half52Vegetation,
}
